#!/usr/bin/env bash
# assemble-vm-bundle.sh - stage the guest boot bundle for the Windows ARM64 VM on the local disk.
#
# Staging only: writes files under build/vm/esp/. Does not touch any ESP or host firmware.
# Inputs:
#   --kc <file>          k27 Kernel Collection (MH_FILESET) built with AppleVirtualPlatform + virtio
#                        support from the DroidVM/xnulinux toolchain. The bare-metal X1E KC does NOT work.
#   --trustcache <file>  optional matching trust cache
#   --adt <file>         VM ADT (default build/vm/esp/Payloads/kc-x1e.macho.adt from tools/vm/build-vm-adt.sh)
#   --boot-config <file> UniXNU menu (default config/unixnu.vm.toml)
#   --unixnu <file> / --darwinboot <file>  override EFI binaries (default build/efi/)
#
# The guest boot path in QEMU virt is UNVERIFIED. This script only checks file structure and
# coherence; it cannot prove that macOS boots on QEMU virt.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/build/vm/esp"
KC=""
TC=""
ADT="$OUT/Payloads/kc-x1e.macho.adt"
BOOT_CFG="$ROOT/config/unixnu.vm.toml"
UNIXNU="$ROOT/build/efi/UniXNU.efi"
DARWINBOOT="$ROOT/build/efi/DarwinBoot.efi"

while [ $# -gt 0 ]; do
  case "$1" in
    --kc) KC="$2"; shift 2 ;;
    --trustcache) TC="$2"; shift 2 ;;
    --adt) ADT="$2"; shift 2 ;;
    --boot-config) BOOT_CFG="$2"; shift 2 ;;
    --unixnu) UNIXNU="$2"; shift 2 ;;
    --darwinboot) DARWINBOOT="$2"; shift 2 ;;
    --out) OUT="$2"; shift 2 ;;
    -h|--help) sed -n '2,16p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "ERROR: unknown option $1" >&2; exit 2 ;;
  esac
done

fail() { echo "ERROR: $*" >&2; exit 1; }

[ -n "$KC" ] || fail "no VM kernel collection supplied. Use --kc <k27 virtio KC>.
  The native X1E Kernel Collection has no virtio-gpu / AppleVirtualPlatform drivers and cannot boot in QEMU.
  Build a hosted/virtio k27 KC with the upstream DroidVM toolchain first (see docs/en/asus-s5507qa-vm.md)."
[ -s "$KC" ] || fail "missing or empty --kc file: $KC"
[ -s "$ADT" ] || fail "missing VM ADT $ADT. Run: tools/vm/build-vm-adt.sh"
[ -s "$BOOT_CFG" ] || fail "missing boot menu $BOOT_CFG"
[ -s "$UNIXNU" ] || fail "missing UniXNU.efi at $UNIXNU. Run tools/build-unixnu-efi.sh first (or pass --unixnu)."
[ -s "$DARWINBOOT" ] || fail "missing DarwinBoot.efi at $DARWINBOOT. Run tools/build-unixnu-efi.sh first (or pass --darwinboot)."

# The ADT must be the VM board tree, not the Snapdragon one.
if ! grep -aq "vm,aarch64-virt" "$ADT"; then
  fail "$ADT is not a VM ADT (no 'vm,aarch64-virt' string). Build it with tools/vm/build-vm-adt.sh."
fi
if grep -aq "snapintosh\|qcom,oryon" "$ADT"; then
  fail "$ADT still describes Snapdragon hardware; a QEMU VM cannot provide it."
fi

# UniXNU/DarwinBoot are PE32+ images; the KC is an MH_FILESET Mach-O.
for f in "$UNIXNU" "$DARWINBOOT"; do
  magic="$(head -c 2 "$f" | od -An -tx1 | tr -d ' \n')"
  [ "$magic" = "4d5a" ] || fail "$f is not a PE image (expected MZ, got $magic)"
done
magic="$(head -c 4 "$KC" | od -An -tx1 | tr -d ' \n')"
case "$magic" in
  cffaedfe) ;&
  fedfac?f) ;;
esac
if [ "$magic" != "cffaedfe" ]; then
  echo "WARN: $KC does not start with a 64-bit little-endian Mach-O magic (got $magic); continuing, verify it is an MH_FILESET KC." >&2
fi

PY=python3
if ! command -v python3 >/dev/null 2>&1 || ! python3 -c "" >/dev/null 2>&1; then
  PY=python
fi
"$PY" "$ROOT/tools/check-bootargs-len.py" "$BOOT_CFG"
if [ -n "$TC" ]; then
  [ -s "$TC" ] || fail "missing or empty --trustcache file: $TC"
fi

DST="$OUT/EFI/UniXNU"
mkdir -p "$DST/Drivers" "$DST/Payloads"
install -m 644 "$UNIXNU" "$DST/UniXNU.efi"
install -m 644 "$DARWINBOOT" "$DST/Drivers/DarwinBoot.efi"
install -m 644 "$BOOT_CFG" "$DST/unixnu.toml"
install -m 644 "$KC" "$DST/Payloads/kc-x1e.macho"
install -m 644 "$ADT" "$DST/Payloads/kc-x1e.macho.adt"
[ -z "$TC" ] || install -m 644 "$TC" "$DST/Payloads/kc-x1e.macho.trustcache"
rm -f "$DST/Payloads/kc-x1e.macho.gpuaddon"   # no WCN7850 firmware addon in the VM

# Write a manifest with hashes only (no Apple or vendor files are copied outside build/).
( cd "$DST" && find . -type f -exec sha256sum {} + | sort ) > "$DST/SHA256SUMS"
echo "Staged VM guest bundle in $DST:"
sed 's/^/  /' "$DST/SHA256SUMS"
cat <<EOF

NEXT (Linux/WSL, root not needed):
  python3 tools/vm/create-guest-disk.py --mac-image /path/to/mac.img --esp "$OUT" --disk build/vm/disk/macos-vm.img --force
or write the bundle to the disk ESP manually. Then start the VM on Windows 11 ARM64:
  powershell -ExecutionPolicy Bypass -File tools/vm/windows/launch-vm.ps1
REMINDER: guest boot on QEMU virt is UNVERIFIED. Expect software rendering only; no Adreno/Metal GPU.
EOF
