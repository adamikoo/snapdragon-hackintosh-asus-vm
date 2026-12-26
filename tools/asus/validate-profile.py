#!/usr/bin/env python3
"""Validate an ASUS/VM hardware profile and the board profile it uses.

Checks, without touching config/machine.env or any build output:
  - profile fields, board JSON schema, SoC profile, CPU count agreement
  - guest memory budget for VM profiles
  - boot menu exists, boot-args <= 1023 bytes, VM menus carry no Snapdragon flags
  - the ADT generator builds a valid tree for the board/SoC (temporary fake identity)
  - lists every board value still marked inferred / unverified

Usage:
  tools/asus/validate-profile.py --profile asus-vivobook-s15-s5507qa-x1e78-16g
  tools/asus/validate-profile.py --profile vm-aarch64-virt-8g --json
"""
from __future__ import annotations

import argparse
import importlib.util
import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "stage1-kernel"))
from board_profiles import load_board, parse_hex  # noqa: E402

FAKE_ENV = {
    "X1E_SERIAL": "FVFHQ9X1EVALIDATE",
    "X1E_MLB": "FVFHQ9X1EVALIDATE1234",
    "X1E_ECID": "0123456789ABCDEF",
    "X1E_MAC_PREFIX": "02:aa:bb:cc",
    "X1E_ROOT_UUID": "11111111-2222-3333-4444-555555555555",
    "X1E_BOOT_UUID": "66666666-7777-8888-9999-AAAAAAAAAAAA",
}


def load_adt_module():
    spec = importlib.util.spec_from_file_location("adt", ROOT / "tools" / "stage1-kernel" / "build_x1e_adt.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def load_profile(name: str) -> dict:
    path = ROOT / "config" / "profiles" / f"{name}.env"
    if not path.is_file():
        known = ", ".join(sorted(p.stem for p in (ROOT / "config" / "profiles").glob("*.env")))
        raise SystemExit(f"ERROR: unknown profile '{name}'. Known: {known}")
    values = {}
    for line in path.read_text().splitlines():
        line = line.strip()
        if line and not line.startswith("#") and "=" in line:
            k, v = line.split("=", 1)
            values[k.strip()] = v.strip()
    return values


def inferred_fields(obj, prefix="") -> list[str]:
    hits = []
    if isinstance(obj, dict):
        for k, v in obj.items():
            hits += inferred_fields(v, f"{prefix}.{k}" if prefix else k)
    elif isinstance(obj, list):
        for i, v in enumerate(obj):
            hits += inferred_fields(v, f"{prefix}[{i}]")
    elif isinstance(obj, str):
        low = obj.lower()
        if "inferred" in low or "unverified" in low or "not seen on macos" in low:
            hits.append(prefix)
    return hits


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--profile", default=None, help="profile name under config/profiles (default: $X1E_PROFILE)")
    ap.add_argument("--json", action="store_true")
    args = ap.parse_args()
    name = args.profile or os.environ.get("X1E_PROFILE")
    if not name:
        raise SystemExit("ERROR: pass --profile or set X1E_PROFILE")
    prof = load_profile(name)
    errors: list[str] = []
    warnings: list[str] = []

    board_id = prof.get("X1E_BOARD")
    if not board_id:
        raise SystemExit(f"ERROR: profile {name} has no X1E_BOARD")
    board = load_board(board_id)
    adt = load_adt_module()
    soc = prof.get("X1E_SOC")
    if soc not in adt.SOC_PROFILES:
        errors.append(f"X1E_SOC '{soc}' is not a known SoC profile ({', '.join(sorted(adt.SOC_PROFILES))})")
        soc_prof = None
    else:
        soc_prof = adt.SOC_PROFILES[soc]
    kind = board["kind"]
    if kind == "vm" and not (soc or "").startswith("vm-"):
        errors.append("VM board needs the vm-aarch64-virt SoC profile")
    if kind == "native" and (soc or "").startswith("vm-"):
        errors.append("native board cannot use a vm-* SoC profile")
    cpus = int(prof.get("X1E_CPUS") or 0)
    if soc_prof and cpus != len(soc_prof["mpidrs"]):
        errors.append(f"X1E_CPUS={cpus} does not match the {soc} profile ({len(soc_prof['mpidrs'])} CPUs)")

    # Boot menu
    boot_cfg = prof.get("X1E_BOOT_CFG") or "config/unixnu.toml"
    boot_path = ROOT / boot_cfg
    boot_entries = 0
    max_args = 0
    if not boot_path.is_file():
        errors.append(f"boot menu missing: {boot_cfg}")
    else:
        spec = importlib.util.spec_from_file_location("bootargs", ROOT / "tools" / "check-bootargs-len.py")
        ba = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(ba)
        try:
            boot_entries, max_args, boot_errs = ba.check_file(boot_path)
            errors += boot_errs
        except ValueError as exc:
            errors.append(str(exc))
            boot_entries = 0
        if kind == "vm":
            gv_spec = importlib.util.spec_from_file_location("genvm", ROOT / "tools" / "vm" / "gen-vm-config.py")
            gv = importlib.util.module_from_spec(gv_spec)
            gv_spec.loader.exec_module(gv)
            for eid, argv in ba.parse_entries(boot_path.read_text()):
                hit = gv.BANNED_VM_FLAGS.search(argv)
                if hit:
                    errors.append(f"VM boot entry '{eid}' has a Snapdragon hardware flag: {hit.group(0)}")

    # VM memory budget
    if kind == "vm":
        mem = int(prof.get("X1E_GUEST_MEM_GIB") or 0)
        disk = int(prof.get("X1E_VM_DISK_GIB") or 0)
        if not (4 <= mem <= 11):
            errors.append(f"X1E_GUEST_MEM_GIB={mem} is outside the safe 4..11 GiB range on a 16 GB host (5 GiB reserve)")
        if disk < 32:
            errors.append(f"X1E_VM_DISK_GIB={disk} is below the 32 GiB minimum (64 GiB recommended)")

    # ADT smoke test with a temporary identity file (never touches config/machine.env)
    adt_strings: list[str] = []
    with tempfile.TemporaryDirectory() as td:
        env_file = Path(td) / "machine.env"
        env_file.write_text("".join(f"{k}={v}\n" for k, v in FAKE_ENV.items()))
        out_file = Path(td) / "test.adt"
        cmd = [
            sys.executable, str(ROOT / "tools" / "stage1-kernel" / "build_x1e_adt.py"),
            "--board", board_id, "--soc", soc,
            "--for-kc", "--no-ramdisk", "--window-gib", "4",
            "--lp-sip0", "0x802", "--identity", prof.get("X1E_ADT_IDENTITY") or "Mac17,11",
            "--output", str(out_file),
        ]
        env = dict(os.environ, X1E_MACHINE_ENV=str(env_file), X1E_BOARD=board_id)
        res = subprocess.run(cmd, env=env, capture_output=True, text=True)
        if res.returncode != 0:
            errors.append("ADT generation failed: " + (res.stderr.strip().splitlines() or ["unknown error"])[-1])
        else:
            raw = out_file.read_bytes()
            adt_strings = [m.decode() for m in re.findall(rb"[ -~]{4,}", raw)]
            if kind == "native":
                if "qcom,x1e80100" not in adt_strings:
                    errors.append("native ADT lacks qcom,x1e80100 in its root compatible list")
                if any("yoga" in s.lower() or "lenovo" in s.lower() for s in adt_strings) and board_id.startswith("asus"):
                    errors.append("ASUS ADT still contains a Lenovo/Yoga string")
                if board_id.startswith("asus") and "asus,vivobook-s15" not in adt_strings:
                    errors.append("ASUS ADT lacks asus,vivobook-s15 in its root compatible list")
                if board["display"]["variant"] == "asus-atna56ac03" and (int(prof.get("X1E_GPU_VA_GIB") or 7) > 4):
                    errors.append("16 GB ASUS profile should keep X1E_GPU_VA_GIB <= 4")
            else:
                if "vm,aarch64-virt" not in adt_strings:
                    errors.append("VM ADT lacks vm,aarch64-virt")
                if any(k in s for s in adt_strings for k in ("snapintosh", "qcom,oryon", "qcom,wcn7850")):
                    errors.append("VM ADT still describes Snapdragon hardware")

    board_for_scan = {k: v for k, v in board.items() if not k.startswith("_") and k != "provenance"}
    unverified = inferred_fields(board_for_scan)
    if unverified:
        warnings.append("board values still inferred/unverified (need collect-diagnostics.sh on the laptop): " + ", ".join(unverified))

    result = {
        "profile": name,
        "board": board_id,
        "kind": kind,
        "soc": soc,
        "cpus": cpus,
        "boot_menu": boot_cfg,
        "boot_entries": boot_entries,
        "max_bootargs_bytes": max_args,
        "errors": errors,
        "warnings": warnings,
        "unverified_board_fields": unverified,
    }
    if args.json:
        print(json.dumps(result, indent=2))
    else:
        print(f"Profile {name}: board={board_id} kind={kind} soc={soc} cpus={cpus}")
        print(f"  boot menu {boot_cfg}: {boot_entries} entries, max {max_args}/1023 bytes")
        for w in warnings:
            print(f"  WARN: {w}")
        for e in errors:
            print(f"  ERROR: {e}", file=sys.stderr)
        if not errors:
            print("  Profile validation passed" + (" (with warnings)" if warnings else ""))
    return 1 if errors else 0


if __name__ == "__main__":
    raise SystemExit(main())
