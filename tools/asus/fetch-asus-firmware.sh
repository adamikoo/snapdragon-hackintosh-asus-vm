#!/usr/bin/env bash
# fetch-asus-firmware.sh - stage the ASUS Vivobook S 15 firmware files that the native kexts need.
#
# No vendor firmware is stored in this repository. This script only copies files that already
# exist in your own Linux / Windows installation into build/fw/asus-vivobook-s15/ (git-ignored
# through build/). It never downloads anything.
#
# Usage (run on Linux; mount the Windows disk read-only first, e.g. /mnt/windows-ro):
#   tools/asus/fetch-asus-firmware.sh --windows /mnt/windows-ro
#   tools/asus/fetch-asus-firmware.sh --linux-local
#
# After staging, install to macOS after the first boot (see the ASUS guide section 8):
#   /private/var/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
BOARD_REL="ASUSTeK/vivobook-s15"
DST="$ROOT/build/fw/asus-vivobook-s15"
HWIN=""
LOCAL=0

while [ $# -gt 0 ]; do
  case "$1" in
    --windows) HWIN="${2:-}"; shift 2 ;;
    --linux-local) LOCAL=1; shift ;;
    --out) DST="$2"; shift 2 ;;
    -h|--help) sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "ERROR: unknown option $1" >&2; exit 2 ;;
  esac
done

mkdir -p "$DST"
copied=0
copy() { # copy <src> <name>
  local src="$1" name="$2"
  if [ -s "$src" ]; then
    cp -f "$src" "$DST/$name" && { echo "  copied $name ($(stat -c %s "$DST/$name") bytes)"; copied=$((copied + 1)); }
  fi
}

echo "Staging into $DST"

if [ "$LOCAL" = 1 ]; then
  for base in "/lib/firmware/updates/qcom/x1e80100/$BOARD_REL" "/lib/firmware/qcom/x1e80100/$BOARD_REL"; do
    [ -d "$base" ] || continue
    for f in "$base"/*; do
      [ -f "$f" ] && copy "$f" "$(basename "$f")"
    done
  done
  copy /lib/firmware/qcom/gen70500_gmu.bin gen70500_gmu.bin
  copy /lib/firmware/qcom/gen70500_sqe.fw gen70500_sqe.fw
fi

if [ -n "$HWIN" ]; then
  [ -d "$HWIN" ] || { echo "ERROR: --windows path not found: $HWIN" >&2; exit 1; }
  # qcom-firmware-extract style search: ASUS driver stores under Windows/System32/DriverStore/FileRepository.
  # Only files with the known ASUS S5507QA names are copied; nothing is executed.
  for name in qcadsp8380.mbn adsp_dtbs.elf qccdsp8380.mbn cdsp_dtbs.elf qcvss8380.mbn qcdxkmsuc8380.mbn gen70500_gmu.bin gen70500_sqe.fw; do
    found="$(find "$HWIN" -type f -iname "$name" 2>/dev/null | head -1)"
    if [ -n "$found" ]; then
      copy "$found" "$name"
    else
      echo "  not found under $HWIN: $name"
    fi
  done
fi

if [ "$copied" = 0 ]; then
  cat >&2 <<EOF
ERROR: no firmware files were staged.
  Mount the Windows system disk read-only and pass --windows <mount>, or run on the ASUS Linux with --linux-local.
  Expected ASUS S5507QA files: qcadsp8380.mbn, adsp_dtbs.elf, qccdsp8380.mbn, cdsp_dtbs.elf, qcvss8380.mbn,
  qcdxkmsuc8380.mbn, plus gen70500_gmu.bin and gen70500_sqe.fw from linux-firmware.
  On the ASUS laptop, Linux notes say the Windows ADSP copy (qcadsp8380.mbn 22,067,640 bytes) is the one that loads.
EOF
  exit 1
fi

cat <<EOF

Staged $copied file(s) in $DST.
Linux build note: build-kc-x1e.sh reads the GPU ZAP shader from
  /lib/firmware/qcom/x1e80100/$BOARD_REL/qcdxkmsuc8380.mbn
Copy the staged files there (or into /lib/firmware/updates/...) before building:
  sudo install -Dm644 $DST/qcdxkmsuc8380.mbn /lib/firmware/qcom/x1e80100/$BOARD_REL/qcdxkmsuc8380.mbn

After the first boot, copy the whole folder into macOS at:
  /private/var/firmware/qcom/x1e80100/$BOARD_REL/
(see docs/en/asus-s5507qa-vm.md section 8)
EOF
