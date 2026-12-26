#!/usr/bin/env python3
"""Generate the QEMU VM configuration and launcher inputs for the ASUS/Snapdragon Hackintosh VM.

Outputs into --out (default build/vm):
  vm-config.json   complete machine description read by tools/vm/windows/launch-vm.ps1
  qemu-args.txt    one QEMU argument per line (reference; paths relative to the out dir)
  README.txt       short reminder of the launch command

The VM is a plain QEMU aarch64 "virt" machine. It never touches the host UEFI, the host
boot order or Windows system files. Disk is one normal file under disk/.

Validation performed here:
  - guest memory fits the 16 GB host budget (default 8 GiB guest, 5 GiB host reserve)
  - vCPU count matches the VM ADT profile (8)
  - boot-args in the VM menu fit 1023 bytes and contain no Snapdragon hardware flags
"""
from __future__ import annotations

import argparse
import importlib.util
import json
import re
import shlex
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

# Flags that only make sense on physical Snapdragon hardware. A VM cannot provide
# Adreno, ADSP, WCN7850, GENI I2C, DPU, NVMe or the Type-C/USB4 blocks.
BANNED_VM_FLAGS = re.compile(
    r"\b(x1e-(?:native-metal|gpu-irq|gpu-dcvs|gpu-va-gib|dpu-[a-z0-9-]+|fb-bgra|wifi-[a-z0-9-]+|"
    r"bt(?:-[a-z0-9-]+)?|usb4(?:=[0-9]+)?|hid-irq|touch-native|backlight|batt|cpufreq|memlat|"
    r"iomfb-[a-z0-9-]+|scale|ssbs|input-boost|typec-[a-z0-9-]+|ext|awdl|qrtr-probe|gpr|"
    r"gpu-(?:2m-pages|llcc|pt-wb|actlr|anim-opp|bw-fix|preempt|slumber|cboost|dcvs-min|dcvs-swap-opp)))\b"
)


def load_profile(name: str) -> dict:
    path = ROOT / "config" / "profiles" / f"{name}.env"
    if not path.is_file():
        known = ", ".join(sorted(p.stem for p in (ROOT / "config" / "profiles").glob("*.env")))
        raise SystemExit(f"ERROR: unknown profile '{name}'. Known profiles: {known}")
    values = {}
    for line in path.read_text().splitlines():
        line = line.strip()
        if line and not line.startswith("#") and "=" in line:
            k, v = line.split("=", 1)
            values[k.strip()] = v.strip()
    return values


def load_board(board_id: str) -> dict:
    path = ROOT / "config" / "boards" / f"{board_id}.json"
    if not path.is_file():
        raise SystemExit(f"ERROR: missing board profile {path}")
    return json.loads(path.read_text())


def check_toml(path: Path) -> tuple[int, int]:
    spec = importlib.util.spec_from_file_location("bootargs", ROOT / "tools" / "check-bootargs-len.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    count, max_seen, errors = mod.check_file(path)
    if errors:
        raise SystemExit("ERROR: " + "; ".join(errors))
    for eid, args in mod.parse_entries(path.read_text()):
        hit = BANNED_VM_FLAGS.search(args)
        if hit:
            raise SystemExit(
                f"ERROR: VM boot entry '{eid}' in {path} contains a Snapdragon hardware flag: {hit.group(0)}. "
                "Remove it: a QEMU VM cannot expose that hardware."
            )
    return count, max_seen


def build_soc_mpidrs(cpus: int) -> list[int]:
    # QEMU virt exposes MPIDR 0..cpus-1 for -smp N (no topology). Keep in one place;
    # tools/vm/build-vm-adt.sh passes the same list to build_x1e_adt.py.
    return list(range(cpus))


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--profile", default="vm-aarch64-virt-8g")
    ap.add_argument("--out", type=Path, default=ROOT / "build" / "vm")
    ap.add_argument("--memory-gib", type=int, default=None)
    ap.add_argument("--cpus", type=int, default=None)
    ap.add_argument("--disk-gib", type=int, default=None)
    ap.add_argument("--host-ram-gib", type=int, default=16, help="physical host RAM; used for the memory budget check")
    ap.add_argument("--host-reserve-gib", type=int, default=5, help="RAM kept for Windows and QEMU overhead")
    ap.add_argument("--host-os", choices=["windows", "linux"], default="windows")
    ap.add_argument("--display", choices=["sdl", "gtk", "none"], default=None)
    ap.add_argument("--no-gen-adt-hint", action="store_true", help=argparse.SUPPRESS)
    args = ap.parse_args()

    prof = load_profile(args.profile)
    if prof.get("X1E_BOARD") != "vm-aarch64-virt":
        raise SystemExit(f"ERROR: profile '{args.profile}' is not a VM profile (X1E_BOARD={prof.get('X1E_BOARD')})")
    board = load_board(prof["X1E_BOARD"])
    if board["kind"] != "vm":
        raise SystemExit("ERROR: board profile is not kind 'vm'")

    memory_gib = args.memory_gib or int(prof.get("X1E_GUEST_MEM_GIB") or 8)
    cpus = args.cpus or int(prof.get("X1E_CPUS") or 8)
    disk_gib = args.disk_gib or int(prof.get("X1E_VM_DISK_GIB") or 64)
    toml_rel = prof.get("X1E_BOOT_CFG") or "config/unixnu.vm.toml"
    toml_path = ROOT / toml_rel

    # ---- validation -------------------------------------------------------------
    if cpus != 8:
        raise SystemExit(
            f"ERROR: this VM ADT profile has 8 vCPUs; --cpus {cpus} needs a new ADT "
            "(run tools/vm/build-vm-adt.sh --cpus " + str(cpus) + " and keep them in sync)."
        )
    budget_gib = args.host_ram_gib - args.host_reserve_gib
    if memory_gib < 4:
        raise SystemExit("ERROR: guest memory below 4 GiB will not boot macOS 27 usably.")
    if memory_gib > budget_gib:
        raise SystemExit(
            f"ERROR: guest memory {memory_gib} GiB leaves less than {args.host_reserve_gib} GiB of the "
            f"{args.host_ram_gib} GiB host. Use --memory-gib <= {budget_gib} or free host memory."
        )
    if disk_gib < 32:
        raise SystemExit("ERROR: guest disk must be at least 32 GiB.")
    if not toml_path.is_file():
        raise SystemExit(f"ERROR: missing boot menu {toml_path}")
    entry_count, max_args = check_toml(toml_path)

    # ---- machine description ----------------------------------------------------
    disk_rel = "disk/macos-vm.img"
    firmware = (
        "C:/Program Files/qemu/share/edk2-aarch64-code.fd"
        if args.host_os == "windows"
        else "/usr/share/qemu/edk2-aarch64-code.fd"
    )
    firmware_candidates = [
        firmware,
        "C:/Program Files/qemu/share/QEMU_EFI.fd",
        "/usr/share/AAVMF/AAVMF_CODE.fd",
        "/usr/share/qemu/edk2-aarch64-code.fd",
    ]
    display = args.display or "sdl"

    qemu = {
        "machine": "virt",
        "machine_options": "gic-version=3",
        "cpu": "max",
        "accel_preference": ["whpx", "tcg"],
        "smp": cpus,
        "memory_mib": memory_gib * 1024,
        "firmware_candidates": firmware_candidates,
        "display": display,
        "disk": {
            "path": disk_rel,
            "format": "raw",
            "size_gib": disk_gib,
            "interface": "virtio-blk-pci",
            "bootindex": 1,
        },
        "network": {"model": "virtio-net-pci", "backend": "user", "hostfwd_ssh": "tcp::2222-:22"},
        "input": ["virtio-tablet-pci", "virtio-keyboard-pci", "qemu-xhci", "usb-kbd", "usb-tablet"],
        "extra_devices": ["virtio-rng-pci"],
        "serial": "serial.log",
        "name": "Snapdragon-Hackintosh-ASUS-VM",
        "rtc": "base=utc",
    }
    config = {
        "schema": 1,
        "generated_by": "tools/vm/gen-vm-config.py",
        "profile": args.profile,
        "board": board["id"],
        "guest": {
            "boot_menu": toml_rel,
            "boot_entries": entry_count,
            "max_bootargs_bytes": max_args,
            "tmux_note": "boot menu entries are software-rendered only",
            "graphics": "virtio-gpu + ramfb (software rendering; no Adreno/Metal passthrough)",
            "required_kernel": "k27 Kernel Collection with AppleVirtualPlatform + virtio drivers (see docs)",
        },
        "host": {
            "os": args.host_os,
            "ram_gib": args.host_ram_gib,
            "reserve_gib": args.host_reserve_gib,
            # Relative on purpose: the committed default config must not contain a machine path.
            # launch-vm.ps1 resolves everything from the repository root anyway.
            "vm_dir": "build/vm",
        },
        "qemu": qemu,
        "artifacts": {
            "esp_dir": "esp",
            "adt": "Payloads/kc-x1e.macho.adt",
            "serial_log": "serial.log",
            "pid_file": "vm.pid",
        },
    }

    args_lines = [
        "-M", f"virt,{qemu['machine_options']}",
        "-cpu", qemu["cpu"],
        "-smp", str(cpus),
        "-m", str(memory_gib * 1024),
        "-bios", "<FIRMWARE>",
        "-drive", f"file={disk_rel},if=none,id=blk0,format=raw,cache=writeback",
        "-device", "virtio-blk-pci,drive=blk0,bootindex=1",
        "-device", "virtio-gpu-pci",
        "-device", "virtio-tablet-pci",
        "-device", "virtio-keyboard-pci",
        "-device", "virtio-rng-pci",
        "-netdev", "user,id=net0,hostfwd=tcp:127.0.0.1:2222-:22",
        "-device", "virtio-net-pci,netdev=net0",
        "-device", "qemu-xhci",
        "-device", "usb-kbd",
        "-device", "usb-tablet",
        "-name", qemu["name"],
        "-rtc", qemu["rtc"],
        "-serial", f"file:{qemu['serial']}",
        "-monitor", "none",
        "-display", display,
    ]

    out = args.out.resolve()
    (out / "disk").mkdir(parents=True, exist_ok=True)
    (out / "vm-config.json").write_text(json.dumps(config, indent=2) + "\n")
    (out / "qemu-args.txt").write_text("\n".join(args_lines) + "\n")
    (out / "README.txt").write_text(
        "Snapdragon Hackintosh ASUS VM\n"
        "=============================\n"
        "Easy start: powershell -ExecutionPolicy Bypass -File tools/vm/windows/setup-vm.ps1\n"
        "  (installs QEMU + firmware, creates the disk, adds a 'macOS VM' desktop shortcut)\n"
        "Then open the 'macOS VM' shortcut, or: powershell -ExecutionPolicy Bypass -File tools/vm/windows/macos-vm.ps1\n"
        "Manual:\n"
        "1. Create the guest disk:  powershell -ExecutionPolicy Bypass -File tools/vm/windows/create-vm-disk.ps1\n"
        "2. Put the VM guest bundle on the disk ESP (see docs/en/asus-s5507qa-vm.md section 2.3).\n"
        "3. Start the VM:            powershell -ExecutionPolicy Bypass -File tools/vm/windows/launch-vm.ps1\n"
        "   Check the host first:    powershell -ExecutionPolicy Bypass -File tools/vm/windows/check-host.ps1\n"
        f"Guest memory: {memory_gib} GiB, vCPUs: {cpus}, disk: {disk_gib} GiB ({disk_rel})\n"
        "Graphics: virtio-gpu / ramfb with software rendering only. No Adreno GPU passthrough.\n"
        "The first boot needs a virtio-capable k27 Kernel Collection; the bare-metal X1E KC will not boot.\n"
    )
    print(f"Wrote {out / 'vm-config.json'}")
    print(f"  profile={args.profile} board={board['id']} cpus={cpus} memory={memory_gib} GiB disk={disk_gib} GiB")
    print(f"  boot menu {toml_rel}: {entry_count} entries, max {max_args}/1023 boot-args bytes, no Snapdragon hardware flags")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
