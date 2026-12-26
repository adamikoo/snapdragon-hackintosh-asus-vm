#!/usr/bin/env python3
"""Write the macOS system image plus the VM boot bundle into one raw guest disk file.

Layout of the target disk (GPT, 512-byte sectors):
  p1  EFI System Partition (FAT32, 512 MiB)  -> build/vm/esp staged as EFI/UniXNU/...
  p2  Apple APFS (7C3457EF-...)              <- partition 2 of mac.img (main APFS container)
  p3  Apple iBootSystemContainer (69646961-...) <- partition 1 of mac.img (iSC, 501 MiB), adjacent to p2

mac.img is the Apple Silicon system disk image prepared on a Mac in the upstream install guide
(step 4.2: tart + xnulinux mk-macvm-disk.sh). It is never downloaded or redistributed here.
Disk writes happen only inside the target --disk file; no loop devices and no root are required.

Requires: sgdisk (gptfdisk), dd (GNU coreutils with seek_bytes), mkfs.vfat (dosfstools), mtools
(mmd/mcopy). The ESP is built as a separate FAT32 file, then copied into partition 1.
"""
from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

APFS_GUID = "7C3457EF-0000-11AA-AA11-00306543ECAC"
ISC_GUID = "69646961-6700-11AA-AA11-00306543ECAC"
ESP_GUID = "C12A7328-F81F-11D2-BA4B-00A0C93EC93B"
SECTOR = 512
ESP_BYTES = 512 * 1024 * 1024
ALIGN = 2048  # 1 MiB in sectors


def run(cmd: list[str], **kw) -> subprocess.CompletedProcess:
    res = subprocess.run(cmd, text=True, capture_output=True, **kw)
    if res.returncode != 0:
        sys.stderr.write(res.stdout + res.stderr)
        raise SystemExit(f"ERROR: command failed ({res.returncode}): {' '.join(cmd)}")
    return res


def need(tool: str) -> None:
    if shutil.which(tool) is None:
        raise SystemExit(f"ERROR: required tool '{tool}' is not installed (sgdisk: gptfdisk, mkfs.vfat: dosfstools, mmd/mcopy: mtools, dd: coreutils)")


def gpt_parts(image: Path) -> dict[int, tuple[int, int]]:
    """Return {partnum: (first_sector, last_sector)} from sgdisk -p."""
    out = run(["sgdisk", "-p", str(image)]).stdout
    parts = {}
    for line in out.splitlines():
        m = re.match(r"^\s*(\d+)\s+(\d+)\s+(\d+)\s", line)
        if m:
            parts[int(m.group(1))] = (int(m.group(2)), int(m.group(3)))
    return parts


def copy_range(src: Path, src_off: int, dst: Path, dst_off: int, nbytes: int) -> None:
    run(["dd", f"if={src}", f"of={dst}", "bs=4M", "iflag=skip_bytes,count_bytes",
         f"skip={src_off}", f"count={nbytes}", f"oflag=seek_bytes", f"seek={dst_off}", "conv=notrunc,sparse", "status=none"])


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--mac-image", required=True, type=Path, help="mac.img from the upstream install guide (p1 iSC, p2 APFS)")
    ap.add_argument("--esp", type=Path, default=Path("build/vm/esp"), help="staged ESP tree (contains EFI/UniXNU/...)")
    ap.add_argument("--disk", type=Path, default=Path("build/vm/disk/macos-vm.img"), help="raw guest disk file")
    ap.add_argument("--force", action="store_true", help="repartition and overwrite an existing disk file")
    ap.add_argument("--check", action="store_true", help="validate inputs and print the plan only")
    args = ap.parse_args()

    for tool in ("sgdisk", "dd", "mkfs.vfat", "mmd", "mcopy"):
        need(tool)
    mac = args.mac_image
    disk = args.disk
    esp = args.esp
    if not mac.is_file():
        raise SystemExit(f"ERROR: mac.img not found: {mac} (prepare it on an Apple Silicon Mac, install guide step 4.2)")
    for rel in ("EFI/UniXNU/UniXNU.efi", "EFI/UniXNU/Drivers/DarwinBoot.efi", "EFI/UniXNU/unixnu.toml",
                "EFI/UniXNU/Payloads/kc-x1e.macho", "EFI/UniXNU/Payloads/kc-x1e.macho.adt"):
        if not (esp / rel).is_file():
            raise SystemExit(f"ERROR: ESP tree incomplete: missing {esp / rel}. Run tools/vm/assemble-vm-bundle.sh first.")
    toml = (esp / "EFI/UniXNU/unixnu.toml").read_text()
    if "macos-vm" not in toml:
        raise SystemExit("ERROR: staged unixnu.toml is not the VM boot menu (no 'macos-vm' entry). Use config/unixnu.vm.toml.")
    if "x1e-native-metal" in toml or "x1e-gpu-va-gib" in toml:
        raise SystemExit("ERROR: staged unixnu.toml contains Snapdragon hardware flags; a QEMU VM cannot use them.")

    src_parts = gpt_parts(mac)
    if 1 not in src_parts or 2 not in src_parts:
        raise SystemExit(f"ERROR: {mac} does not look like mac.img (need partitions 1 and 2). Found: {sorted(src_parts)}")
    isc_start, isc_end = src_parts[1]
    apfs_start, apfs_end = src_parts[2]
    isc_sectors = isc_end - isc_start + 1
    apfs_sectors = apfs_end - apfs_start + 1
    print(f"mac.img: p1 iSC {isc_sectors * SECTOR // (1024*1024)} MiB, p2 APFS {apfs_sectors * SECTOR // (1024*1024)} MiB")

    # Disk size: existing file (from create-vm-disk.ps1) or --size-gib need. Default: enough for 100 GiB.
    apfs_plan_sectors = (100 << 30) // SECTOR
    needed = ALIGN + ESP_BYTES // SECTOR + apfs_plan_sectors + isc_sectors + 2 * ALIGN
    if disk.exists():
        total_sectors = disk.stat().st_size // SECTOR
    else:
        total_sectors = needed
    if total_sectors * SECTOR < len(esp) or total_sectors < ALIGN + ESP_BYTES // SECTOR + apfs_sectors + isc_sectors + 2 * ALIGN:
        raise SystemExit(
            f"ERROR: guest disk is too small: {total_sectors * SECTOR // (1<<30)} GiB. "
            f"Need at least {(ALIGN + ESP_BYTES // SECTOR + apfs_sectors + isc_sectors + 2 * ALIGN) * SECTOR // (1<<30) + 1} GiB "
            "(create it with tools/vm/windows/create-vm-disk.ps1 -SizeGB 64)."
        )

    # Partition plan
    p1_start = ALIGN
    p1_end = p1_start + ESP_BYTES // SECTOR - 1
    p2_start = p1_end + 1
    p3_end = total_sectors - 1 - 33  # keep room for the backup GPT
    p3_end = (p3_end + 1) // ALIGN * ALIGN - 1
    p3_start = p3_end - isc_sectors + 1
    p2_end = p3_start - 1
    apfs_avail_sectors = p2_end - p2_start + 1
    if apfs_avail_sectors < apfs_sectors:
        raise SystemExit(
            f"ERROR: guest disk too small for the APFS image: available {apfs_avail_sectors * SECTOR // (1<<30)} GiB, "
            f"image needs {apfs_sectors * SECTOR // (1<<30)} GiB. Increase -SizeGB."
        )
    print(f"target {disk}: {total_sectors * SECTOR // (1<<30)} GiB")
    print(f"  p1 ESP : sectors {p1_start}..{p1_end} (512 MiB)")
    print(f"  p2 APFS: sectors {p2_start}..{p2_end} ({(p2_end - p2_start + 1) * SECTOR // (1<<20)} MiB; image uses {apfs_sectors * SECTOR // (1<<20)} MiB; grow online later)")
    print(f"  p3 iSC : sectors {p3_start}..{p3_end} ({isc_sectors * SECTOR // (1<<20)} MiB)")

    if args.check:
        print("Check only: no writes done.")
        return 0
    if disk.exists() and not args.force:
        raise SystemExit(f"ERROR: {disk} exists. Use --force to repartition and overwrite the guest disk.")
    disk.parent.mkdir(parents=True, exist_ok=True)
    with open(disk, "wb") as f:
        f.truncate(total_sectors * SECTOR)

    run(["sgdisk", "--zap-all", str(disk)])
    run(["sgdisk",
         "-n", f"1:{p1_start}:{p1_end}", "-t", f"1:{ESP_GUID}", "-c", "1:EFI",
         "-n", f"2:{p2_start}:{p2_end}", "-t", f"2:{APFS_GUID}", "-c", "2:macOS",
         "-n", f"3:{p3_start}:{p3_end}", "-t", f"3:{ISC_GUID}", "-c", "3:iSC",
         str(disk)])

    # Build the FAT32 ESP as its own file, copy the bundle into it, then place it into p1.
    with tempfile.TemporaryDirectory() as td:
        esp_img = Path(td) / "esp.img"
        with open(esp_img, "wb") as f:
            f.truncate(ESP_BYTES)
        run(["mkfs.vfat", "-F", "32", "-n", "EFI", str(esp_img)])
        for root, dirs, files in os.walk(esp, topdown=True):
            rel = Path(root).relative_to(esp)
            for d in dirs:
                r = (rel / d).as_posix()
                run(["mmd", "-D", "s", "-i", str(esp_img), f"::{r}"])
            for fn in files:
                r = (rel / fn).as_posix()
                run(["mcopy", "-D", "o", "-i", str(esp_img), str(Path(root) / fn), f"::{r}"])
        copy_range(esp_img, 0, disk, p1_start * SECTOR, ESP_BYTES)

    # Copy the iSC and APFS partitions.
    copy_range(mac, isc_start * SECTOR, disk, p3_start * SECTOR, isc_sectors * SECTOR)
    copy_range(mac, apfs_start * SECTOR, disk, p2_start * SECTOR, apfs_sectors * SECTOR)
    run(["sgdisk", "-v", str(disk)])
    print("")
    print(f"OK: guest disk written: {disk}")
    print("Start the VM on Windows 11 ARM64: powershell -ExecutionPolicy Bypass -File tools/vm/windows/launch-vm.ps1")
    print("Guest boot on QEMU virt is UNVERIFIED. Grow APFS online after first boot (upstream x1e-apfs-grow is bare-metal only).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
