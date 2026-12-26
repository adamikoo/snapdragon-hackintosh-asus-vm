#!/usr/bin/env python3
"""Static tests for the ASUS port and the VM configuration.

Run: python3 tools/asus/test_profiles.py
No hardware, no macOS files and no network are needed. These tests prove configuration
coherence and that the upstream Lenovo ADT is byte-identical; they do NOT prove that
macOS boots on ASUS hardware or in QEMU.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "stage1-kernel"))
from board_profiles import load_board  # noqa: E402

FAKE_ENV = {
    "X1E_SERIAL": "FVFHQ9X1EASUSBASE",
    "X1E_MLB": "FVFHQ9X1EASUSBASE1234",
    "X1E_ECID": "0123456789ABCDEF",
    "X1E_MAC_PREFIX": "02:aa:bb:cc",
    "X1E_ROOT_UUID": "11111111-2222-3333-4444-555555555555",
    "X1E_BOOT_UUID": "66666666-7777-8888-9999-AAAAAAAAAAAA",
}
# sha256 of the deterministic ADT (os.urandom patched) captured from the upstream generator
# before the board-profile refactor. Any change means Lenovo output changed.
LENOVO_DEFAULT_SHA = "5322c278ce5daa2e572ca9bc9746230d543d116254ac7aff138f3a04635f9591"
LENOVO_KC_SHA = "009e90021ca5086ef609f008b74890c795de38578318a4551f7f99f33c0dc5e8"


def load_module(name: str, rel: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / rel)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def adt_strings(raw: bytes) -> list[str]:
    return [m.decode() for m in re.findall(rb"[ -~]{4,}", raw)]


def find_bash() -> str | None:
    if os.name == "nt":
        git_bash = Path(r"C:\Program Files\Git\bin\bash.exe")
        if git_bash.is_file():
            return str(git_bash)
    return shutil.which("bash")


def find_powershell() -> str | None:
    return shutil.which("pwsh") or shutil.which("powershell")


class AdtTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls._env = dict(os.environ)
        os.environ.update(FAKE_ENV)
        cls.adt = load_module("adt_mod", "tools/stage1-kernel/build_x1e_adt.py")

    @classmethod
    def tearDownClass(cls):
        os.environ.clear()
        os.environ.update(cls._env)

    def _build(self, board_id, soc, **overrides):
        board = load_board(board_id)
        prof = self.adt.SOC_PROFILES[soc]
        kwargs = dict(
            window_gib=4, for_kc=False, lp_sip0=0, include_ramdisk=True, include_addon=False,
            display_gamut="", ecore_count=prof["ecore_count"], identity="Mac17,9", root_model="",
            dram_base=prof["dram_base"], dram_size=prof["dram_size"], mpidrs=prof["mpidrs"],
            board=board, soc_mpidrs=prof["mpidrs"],
        )
        kwargs.update(overrides)
        return self.adt.build_adt(**kwargs)

    def test_lenovo_adt_byte_identical(self):
        orig = self.adt.os.urandom
        self.adt.os.urandom = lambda n: bytes((i * 7 + 3) & 0xFF for i in range(n))
        try:
            default = self._build("lenovo-yoga-slim-7x-83ed", "x1e80100-83ed")
            kc = self._build(
                "lenovo-yoga-slim-7x-83ed", "x1e80100-83ed",
                window_gib=8, for_kc=True, lp_sip0=0x802, include_ramdisk=False,
                include_addon=True, identity="Mac17,11",
            )
        finally:
            self.adt.os.urandom = orig
        self.assertEqual(hashlib.sha256(default).hexdigest(), LENOVO_DEFAULT_SHA,
                         "Lenovo default ADT changed; upstream behavior must stay byte-identical")
        self.assertEqual(hashlib.sha256(kc).hexdigest(), LENOVO_KC_SHA,
                         "Lenovo KC ADT changed; upstream behavior must stay byte-identical")

    def test_asus_adt_reflects_asus_hardware(self):
        raw = self._build("asus-vivobook-s15-s5507qa", "x1e-78-100-16g",
                          for_kc=True, include_ramdisk=False, lp_sip0=0x802, identity="Mac17,11")
        strings = adt_strings(raw)
        self.assertIn("asus,vivobook-s15", strings)
        self.assertIn("qcom,x1e80100", strings)
        self.assertIn("ASUS Vivobook S 15 Keyboard", strings)
        self.assertIn("ASUS Vivobook S 15 Touchpad", strings)
        self.assertNotIn("Yoga Slim 7x Keyboard", strings)
        self.assertNotIn("i2c-hid-ts", strings, "ASUS S5507QA has no touchscreen")
        self.assertFalse(any("yoga" in s.lower() or "lenovo" in s.lower() for s in strings))
        # 12 CPU nodes, 3 clusters
        self.assertEqual(sum(1 for s in strings if s.startswith("cpu") and s[3:].isdigit()), 12)
        self.assertIn("qcom,oryon", strings)
        # I2C topology: keyboard on i2c5 @ 0xb94000, touchpad on i2c0 @ 0xb80000
        self.assertIn(b"\x00\x40\xb9\x00\x00\x00\x00\x00", raw)  # little-endian u64 0x00B94000
        self.assertIn(b"\x00\x00\xb8\x00\x00\x00\x00\x00", raw)  # little-endian u64 0x00B80000
        # 16 GB: 14 GiB high DRAM at 0x880000000, window 4 GiB
        self.assertIn((0x880000000).to_bytes(8, "little"), raw)
        self.assertIn((0x380000000).to_bytes(8, "little"), raw)
        self.assertIn((4 << 30).to_bytes(8, "little"), raw)

    def test_vm_adt_describes_virt_not_snapdragon(self):
        raw = self._build("vm-aarch64-virt", "vm-aarch64-virt", include_ramdisk=False)
        strings = adt_strings(raw)
        self.assertIn("vm,aarch64-virt", strings)
        self.assertIn("arm,armv8", strings)
        self.assertIn(b"hvc\x00", raw)
        for bad in ("qcom,oryon", "snapintosh", "qcom,wcn7850-bt", "paravirtualizedgraphics,gpu"):
            self.assertNotIn(bad, strings)
        self.assertIn((0x08000000).to_bytes(8, "little"), raw)
        # vmm-present = 1 is set in /defaults for the VM board
        idx = raw.find(b"vmm-present")
        self.assertGreater(idx, 0)
        # ADT property: 32-byte key, u32 length, then data.
        prop_len = int.from_bytes(raw[idx + 32: idx + 36], "little")
        self.assertEqual(prop_len, 4)
        self.assertEqual(int.from_bytes(raw[idx + 36: idx + 40], "little"), 1)

    def test_asus_rejects_wrong_soc_or_board(self):
        with self.assertRaises(ValueError):
            self._build("asus-vivobook-s15-s5507qa", "x1e-78-100-16g", dram_base=0x80000000)
        with self.assertRaises(ValueError):
            self._build("vm-aarch64-virt", "vm-aarch64-virt", mpidrs=(0x00000, 0x00100), ecore_count=4)


class ConfigTests(unittest.TestCase):
    def _validate(self, profile: str):
        return subprocess.run(
            [sys.executable, str(ROOT / "tools" / "asus" / "validate-profile.py"), "--profile", profile],
            capture_output=True, text=True, cwd=ROOT,
        )

    def test_all_profiles_validate(self):
        for profile in ("lenovo-yoga-slim-7x-83ed-32g", "asus-vivobook-s15-s5507qa-x1e78-16g", "vm-aarch64-virt-8g"):
            res = self._validate(profile)
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            self.assertRegex(res.stdout, r"Profile validation passed")

    def test_asus_profile_is_16g_and_warns_about_inferred_values(self):
        res = self._validate("asus-vivobook-s15-s5507qa-x1e78-16g")
        self.assertIn("soc=x1e-78-100-16g", res.stdout)
        self.assertIn("cpus=12", res.stdout)
        self.assertIn("inferred/unverified", res.stdout)
        env = (ROOT / "config" / "profiles" / "asus-vivobook-s15-s5507qa-x1e78-16g.env").read_text()
        self.assertIn("X1E_GPU_VA_GIB=4", env)
        self.assertNotIn("X1E_GPU_VA_GIB=7", env)

    def test_board_profiles_load_and_keep_lenovo_defaults(self):
        lenovo = load_board("lenovo-yoga-slim-7x-83ed")
        self.assertEqual(lenovo["i2c_hid"]["keyboard"]["geni_phys"], "0x00B80000")
        self.assertEqual(lenovo["i2c_hid"]["touchpad"]["hid_address"], 0x2C)
        asus = load_board("asus-vivobook-s15-s5507qa")
        self.assertEqual(asus["i2c_hid"]["keyboard"]["geni_phys"], "0x00B94000")
        self.assertEqual(asus["i2c_hid"]["touchpad"]["geni_phys"], "0x00B80000")
        self.assertIsNone(asus["i2c_hid"]["touchscreen"])
        self.assertEqual(asus["display"]["width"], 2880)
        self.assertEqual(asus["display"]["height"], 1620)
        self.assertEqual(asus["firmware"]["board_subdir"], "ASUSTeK/vivobook-s15")

    def test_boot_menus_fit_limit(self):
        ba = load_module("bootargs_mod", "tools/check-bootargs-len.py")
        for rel in ("config/unixnu.toml", "config/unixnu.asus.toml", "config/unixnu.vm.toml"):
            count, max_seen, errors = ba.check_file(ROOT / rel)
            self.assertEqual(errors, [], rel)
            self.assertGreaterEqual(count, 2)
            self.assertLessEqual(max_seen, 1023)
        self.assertIn("x1e-gpu-va-gib=4", (ROOT / "config" / "unixnu.asus.toml").read_text())

    def test_vm_menu_has_no_snapdragon_flags(self):
        gv = load_module("genvm_mod", "tools/vm/gen-vm-config.py")
        ba = load_module("bootargs_mod2", "tools/check-bootargs-len.py")
        for _eid, argv in ba.parse_entries((ROOT / "config/unixnu.vm.toml").read_text()):
            self.assertIsNone(gv.BANNED_VM_FLAGS.search(argv), argv)

    def test_vm_config_generation(self):
        with tempfile.TemporaryDirectory() as td:
            res = subprocess.run([sys.executable, str(ROOT / "tools/vm/gen-vm-config.py"), "--out", td],
                                 capture_output=True, text=True, cwd=ROOT)
            self.assertEqual(res.returncode, 0, res.stderr)
            cfg = json.loads((Path(td) / "vm-config.json").read_text())
            self.assertEqual(cfg["qemu"]["smp"], 8)
            self.assertEqual(cfg["qemu"]["memory_mib"], 8192)
            self.assertEqual(cfg["qemu"]["disk"]["size_gib"], 64)
            self.assertEqual(cfg["qemu"]["accel_preference"], ["whpx", "tcg"])
            self.assertIn("virt", cfg["qemu"]["machine"])
            self.assertTrue((Path(td) / "qemu-args.txt").is_file())
            self.assertTrue((Path(td) / "disk").is_dir())

    def test_vm_default_config_matches_generator(self):
        default = json.loads((ROOT / "config" / "vm-config.default.json").read_text())
        self.assertEqual(default["host"]["vm_dir"], "build/vm",
                         "default config must stay portable (no absolute machine path)")
        self.assertEqual(default["qemu"]["smp"], 8)
        self.assertEqual(default["qemu"]["memory_mib"], 8192)
        with tempfile.TemporaryDirectory() as td:
            res = subprocess.run([sys.executable, str(ROOT / "tools/vm/gen-vm-config.py"), "--out", td],
                                 capture_output=True, text=True, cwd=ROOT)
            self.assertEqual(res.returncode, 0, res.stderr)
            generated = json.loads((Path(td) / "vm-config.json").read_text())
        self.assertEqual(generated, default,
                         "config/vm-config.default.json is stale; regenerate it with tools/vm/gen-vm-config.py")

    def test_windows_vm_app_is_wired_to_existing_scripts(self):
        win = ROOT / "tools" / "vm" / "windows"
        setup = (win / "setup-vm.ps1").read_text()
        gui = (win / "macos-vm.ps1").read_text()
        for name in ("install-deps.ps1", "check-host.ps1", "create-vm-disk.ps1", "macos-vm.ps1"):
            self.assertTrue((win / name).is_file(), name)
            self.assertIn(name, setup)
        for name in ("launch-vm.ps1", "collect-diagnostics.ps1", "check-host.ps1", "create-vm-disk.ps1"):
            self.assertIn(name, gui)
        self.assertIn("vm-config.default.json", setup)
        self.assertIn("CreateShortcut", setup)
        self.assertIn("macOS VM.lnk", setup)
        # The app must not ask for admin rights or change Windows features.
        for text in (setup, gui):
            self.assertNotRegex(text, r"-Verb\s+RunAs")
            self.assertNotIn("Enable-WindowsOptionalFeature", text)
            self.assertNotIn("DISM", text)

    @unittest.skipUnless(find_powershell(), "PowerShell not installed")
    def test_windows_powershell_scripts_parse(self):
        ps = find_powershell()
        win = ROOT / "tools" / "vm" / "windows"
        for ps1 in sorted(win.glob("*.ps1")):
            quoted = str(ps1).replace("'", "''")
            command = (
                "$t=$null;$e=$null;[void][System.Management.Automation.Language.Parser]::ParseFile('" + quoted + "',[ref]$t,[ref]$e);"
                "if($e.Count){$e|ForEach-Object{Write-Output $_.Message};exit 1}"
            )
            res = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-Command", command],
                                 capture_output=True, text=True)
            self.assertEqual(res.returncode, 0, ps1.name + ": " + res.stdout + res.stderr)

    def test_vm_memory_budget_and_cpu_guard(self):
        with tempfile.TemporaryDirectory() as td:
            res = subprocess.run([sys.executable, str(ROOT / "tools/vm/gen-vm-config.py"), "--out", td, "--memory-gib", "12"],
                                 capture_output=True, text=True, cwd=ROOT)
            self.assertNotEqual(res.returncode, 0)
            self.assertIn("host", res.stderr.lower())
            res = subprocess.run([sys.executable, str(ROOT / "tools/vm/gen-vm-config.py"), "--out", td, "--cpus", "4"],
                                 capture_output=True, text=True, cwd=ROOT)
            self.assertNotEqual(res.returncode, 0)
            self.assertIn("ADT", res.stderr)

    def test_vm_config_rejects_banned_boot_flag(self):
        gv = load_module("genvm_mod2", "tools/vm/gen-vm-config.py")
        with tempfile.NamedTemporaryFile("w", suffix=".toml", delete=False) as f:
            f.write('[[entry]]\nid = "bad"\nargs = "cpus=8 x1e-gpu-irq=1"\n')
            bad = f.name
        try:
            with self.assertRaises(SystemExit):
                gv.check_toml(Path(bad))
        finally:
            os.unlink(bad)

    @unittest.skipUnless(find_bash(), "bash not installed")
    def test_board_shell_defines_reach_the_compiler_quoting(self):
        bash = find_bash()
        out = subprocess.run([sys.executable, str(ROOT / "tools/stage1-kernel/board_profiles.py"), "--shell", "asus-vivobook-s15-s5507qa"],
                             capture_output=True, text=True, check=True).stdout.replace("\r\n", "\n")
        script = out + '\nprintf "%s\\n" "$X1E_KEXT_DEFINES_BOARD"\n'
        val = subprocess.run([bash], input=script, capture_output=True, text=True, encoding="utf-8", check=True).stdout.rstrip("\r\n")
        tokens = shlex.split(val)
        self.assertIn('-DX1E_FW_BOARD_REL="ASUSTeK/vivobook-s15"', tokens)
        self.assertIn("-DX1E_ASUS_PANEL=1", tokens)
        self.assertIn("-DX1E_PANEL_WIDTH=2880", tokens)

    @unittest.skipUnless(shutil.which("gcc") and shutil.which("g++"), "no C compiler")
    def test_board_header_compiles_with_lenovo_and_asus_values(self):
        with tempfile.TemporaryDirectory() as td:
            c = Path(td) / "fw.c"
            c.write_text('#include "X1EBoardConfig.h"\n#include <stdio.h>\nint main(void){puts(X1E_FW_MACOS_ROOT);return 0;}\n')
            inc = str(ROOT / "tools/stage1-kc/native-board")
            exe = Path(td) / "fw"
            subprocess.run(["gcc", "-I", inc, '-DX1E_FW_BOARD_REL="ASUSTeK/vivobook-s15"', "-o", str(exe), str(c)], check=True)
            self.assertEqual(subprocess.run([str(exe)], capture_output=True, text=True, check=True).stdout.strip(),
                             "/private/var/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15")
            cpp = Path(td) / "t.cpp"
            cpp.write_text('#include "native-board/X1EBoardConfig.h"\n#include "native-display/X1EDpuTiming.h"\n'
                           'int main(){return (int)x1e_dpu::x1eBuildPanelTimings(60,2,false,0,nullptr,0);}\n')
            for define in ("0", "1"):
                subprocess.run(["g++", "-std=c++17", "-I", str(ROOT / "tools/stage1-kc"), "-I", inc,
                                f"-DX1E_ASUS_PANEL={define}", "-fsyntax-only", str(cpp)], check=True)

    @unittest.skipUnless(find_bash(), "bash not installed")
    def test_vm_bundle_assembly_checks(self):
        bash = find_bash()
        with tempfile.TemporaryDirectory() as td:
            t = Path(td)
            kc = t / "kc.macho"; kc.write_bytes(b"\xcf\xfa\xed\xfe" + b"\x00" * 120)
            efi = t / "x.efi"; efi.write_bytes(b"MZ" + b"\x00" * 120)
            non_vm = t / "bad.adt"; non_vm.write_bytes(b"qcom,oryon snapintosh\x00")
            vm_adt = t / "vm.adt"
            subprocess.run([sys.executable, str(ROOT / "tools/stage1-kernel/build_x1e_adt.py"),
                            "--board", "vm-aarch64-virt", "--for-kc", "--no-ramdisk", "--output", str(vm_adt)],
                           env=dict(os.environ, **FAKE_ENV), capture_output=True, text=True, check=True)
            base = [bash, (ROOT / "tools/vm/assemble-vm-bundle.sh").as_posix(),
                    "--kc", kc.as_posix(), "--trustcache", kc.as_posix(), "--unixnu", efi.as_posix(), "--darwinboot", efi.as_posix(),
                    "--boot-config", (ROOT / "config/unixnu.vm.toml").as_posix()]
            res = subprocess.run(base + ["--adt", non_vm.as_posix(), "--out", (t / "out1").as_posix()], capture_output=True, text=True)
            self.assertNotEqual(res.returncode, 0)
            self.assertIn("not a VM ADT", res.stderr)
            res = subprocess.run(base + ["--adt", vm_adt.as_posix(), "--out", (t / "out2").as_posix()], capture_output=True, text=True)
            self.assertEqual(res.returncode, 0, res.stderr)
            dst = t / "out2" / "EFI/UniXNU"
            for rel in ("UniXNU.efi", "Drivers/DarwinBoot.efi", "unixnu.toml", "Payloads/kc-x1e.macho",
                        "Payloads/kc-x1e.macho.adt", "Payloads/kc-x1e.macho.trustcache", "SHA256SUMS"):
                self.assertTrue((dst / rel).is_file(), rel)
            self.assertFalse((dst / "Payloads/kc-x1e.macho.gpuaddon").exists())


if __name__ == "__main__":
    unittest.main(verbosity=2)
