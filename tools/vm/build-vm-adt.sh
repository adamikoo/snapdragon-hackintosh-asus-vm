#!/usr/bin/env bash
# Build the VM Apple Device Tree (QEMU aarch64 virt, no Snapdragon MMIO devices).
# Usage: tools/vm/build-vm-adt.sh [--cpus 8] [--memory-gib 8] [--out build/vm/esp/Payloads/kc-x1e.macho.adt]
# Needs a machine identity in config/machine.env (run tools/gen-identity.py first).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
CPUS=8
MEM_GIB=8
WINDOW_GIB=4
OUT="$ROOT/build/vm/esp/Payloads/kc-x1e.macho.adt"
ROOT_UUID=""
BOOT_UUID=""
while [ $# -gt 0 ]; do
  case "$1" in
    --cpus) CPUS="$2"; shift 2 ;;
    --memory-gib) MEM_GIB="$2"; shift 2 ;;
    --window-gib) WINDOW_GIB="$2"; shift 2 ;;
    --root-uuid) ROOT_UUID="$2"; shift 2 ;;
    --boot-uuid) BOOT_UUID="$2"; shift 2 ;;
    --out) OUT="$2"; shift 2 ;;
    -h|--help) sed -n '2,5p' "$0"; exit 0 ;;
    *) echo "ERROR: unknown option $1" >&2; exit 2 ;;
  esac
done
case "$CPUS" in
  1|2|4|8) ;;
  *) echo "ERROR: --cpus must be 1, 2, 4 or 8 for QEMU virt" >&2; exit 2 ;;
esac
[ "$MEM_GIB" -ge 4 ] && [ "$MEM_GIB" -le 12 ] || { echo "ERROR: --memory-gib must be 4..12 on a 16 GB host" >&2; exit 2; }
[ "$WINDOW_GIB" -le "$MEM_GIB" ] || { echo "ERROR: --window-gib cannot exceed --memory-gib" >&2; exit 2; }

PY=python3
if ! command -v python3 >/dev/null 2>&1 || ! python3 -c "" >/dev/null 2>&1; then
  PY=python
fi
MPIDRS="$("$PY" - "$CPUS" <<'PY'
import sys
print(",".join(f"0x{i:x}" for i in range(int(sys.argv[1]))))
PY
)"
ECORES=2
if [ "$CPUS" -le 2 ]; then ECORES=1; fi
DRAM_SIZE=$("$PY" -c "print(hex(int('$MEM_GIB') << 30))")
MACHINE_ENV="${X1E_MACHINE_ENV:-$ROOT/config/machine.env}"
[ -f "$MACHINE_ENV" ] || { echo "ERROR: missing $MACHINE_ENV (cp config/machine.env.example config/machine.env; run tools/gen-identity.py)" >&2; exit 1; }
# VM guest disks do not exist on a physical NVMe drive, so allow overriding or using
# placeholder UUIDs when config/machine.env has not been populated by detect-disk-layout.py.
if [ -n "$ROOT_UUID" ]; then
  export X1E_ROOT_UUID="$ROOT_UUID"
elif ! grep -qE '^X1E_ROOT_UUID=.+$' "$MACHINE_ENV" && [ -z "${X1E_ROOT_UUID:-}" ]; then
  export X1E_ROOT_UUID="00000000-0000-4000-8000-000000000001"
  echo "NOTE: X1E_ROOT_UUID not set; using VM placeholder $X1E_ROOT_UUID (override with --root-uuid after mac.img is ready)."
fi
if [ -n "$BOOT_UUID" ]; then
  export X1E_BOOT_UUID="$BOOT_UUID"
elif ! grep -qE '^X1E_BOOT_UUID=.+$' "$MACHINE_ENV" && [ -z "${X1E_BOOT_UUID:-}" ]; then
  export X1E_BOOT_UUID="00000000-0000-4000-8000-000000000002"
  echo "NOTE: X1E_BOOT_UUID not set; using VM placeholder $X1E_BOOT_UUID (override with --boot-uuid after mac.img is ready)."
fi
PY=python3
if ! command -v python3 >/dev/null 2>&1 || ! python3 -c "" >/dev/null 2>&1; then
  PY=python
fi
mkdir -p "$(dirname "$OUT")"
"$PY" "$ROOT/tools/stage1-kernel/build_x1e_adt.py" \
  --board vm-aarch64-virt --soc vm-aarch64-virt \
  --dram-base 0x40000000 --dram-size "$DRAM_SIZE" --mpidrs "$MPIDRS" --ecore-count "$ECORES" \
  --window-gib "$WINDOW_GIB" --for-kc --no-ramdisk --lp-sip0 0x802 --identity "${X1E_ADT_IDENTITY:-Mac17,11}" \
  --output "$OUT"
echo "NOTE: VM ADT generated for $CPUS vCPUs, ${MEM_GIB} GiB guest RAM. Guest use is UNVERIFIED;"
echo "      see docs/en/asus-s5507qa-vm.md. Re-run with matching --cpus/--memory-gib after any change."
