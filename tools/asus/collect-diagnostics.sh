#!/usr/bin/env bash
# collect-diagnostics.sh - read-only hardware capture for the ASUS Vivobook S 15 S5507QA.
#
# Run on an aarch64 Linux booted on the laptop (installed Linux or a live USB). Root is
# optional; some tables need it. Nothing is written outside the output directory.
#
# Output: build/diagnostics/asus-s5507qa-<timestamp>/
#   summary.txt        human-readable facts
#   machine.env.candidate   identity-free values for a local config/machine.env check
#   *.txt / *.bin      ACPI tables, DT, PCI/USB/I2C, DRM/EDID, firmware list, EFI vars (no keys)
#   asus-s5507qa-diag-<timestamp>.tar.gz
#
# Use the result to replace the inferred values in config/boards/asus-vivobook-s15-s5507qa.json
# and config/profiles/asus-vivobook-s15-s5507qa-x1e78-16g.env.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
STAMP="$(date +%Y%m%d-%H%M%S)"
OUT="$ROOT/build/diagnostics/asus-s5507qa-$STAMP"
mkdir -p "$OUT/acpi" "$OUT/firmware"
SUDO=""
[ "$(id -u)" = 0 ] || { command -v sudo >/dev/null 2>&1 && sudo -n true 2>/dev/null && SUDO="sudo"; }

have() { command -v "$1" >/dev/null 2>&1; }
save() { # save <name> <command...>
  local name="$1"; shift
  { echo "# $*"; "$@" 2>&1; } > "$OUT/$name" || true
}

# --- DMI / board ----------------------------------------------------------------
{
  for f in sys_vendor product_name product_version board_vendor board_name board_version bios_vendor bios_version bios_date chassis_type; do
    v="$(cat "/sys/class/dmi/id/$f" 2>/dev/null || echo unavailable)"
    printf '%-16s %s\n' "$f:" "$v"
  done
} > "$OUT/summary.txt"
echo "Collected: $(date -Is)" >> "$OUT/summary.txt"
echo "Kernel: $(uname -srmo)" >> "$OUT/summary.txt"

# --- CPU / memory ---------------------------------------------------------------
{
  echo "== cpuinfo (model, features) =="
  grep -m1 -E 'model name|CPU implementer|Features' /proc/cpuinfo || true
  echo "== online cpus =="; cat /sys/devices/system/cpu/online 2>/dev/null || true
  echo "== cpufreq policy counts =="; ls /sys/devices/system/cpu/cpufreq 2>/dev/null || true
  echo "== meminfo =="; cat /proc/meminfo
  echo "== memory blocks =="; ls /sys/devices/system/memory 2>/dev/null | grep -c '^memory' || true
  echo "== /proc/iomem (first 60 lines) =="; head -60 /proc/iomem
  echo "== device tree (if any) =="; cat /sys/firmware/devicetree/base/model 2>/dev/null || echo "no /sys/firmware/devicetree (ACPI boot)"
} > "$OUT/memory-cpu.txt"

# --- Device tree (Linux often boots with ACPI; DT may be absent) ----------------
if [ -d /sys/firmware/devicetree/base ]; then
  if have dtc; then
    dtc -I fs -O dts /sys/firmware/devicetree/base > "$OUT/device-tree.dts" 2>/dev/null || true
  fi
  find /sys/firmware/devicetree/base -maxdepth 3 -type f 2>/dev/null | sort > "$OUT/device-tree-files.txt"
fi

# --- ACPI -----------------------------------------------------------------------
if have acpidump; then
  ( cd "$OUT/acpi" && $SUDO acpidump -b >/dev/null 2>&1 || acpidump -b >/dev/null 2>&1 || true )
elif [ -d /sys/firmware/acpi/tables ]; then
  cp -a /sys/firmware/acpi/tables/. "$OUT/acpi/" 2>/dev/null || $SUDO cp -a /sys/firmware/acpi/tables/. "$OUT/acpi/" 2>/dev/null || true
fi
( dmesg 2>/dev/null || $SUDO dmesg 2>/dev/null || true ) > "$OUT/dmesg.txt"

# --- PCI / USB / I2C / DRM ------------------------------------------------------
save pci.txt lspci -nn -vv
save usb.txt lsusb -t
save block.txt lsblk -o NAME,SIZE,TYPE,FSTYPE,PARTTYPENAME,PARTLABEL,MODEL
save drm-modes.txt sh -c 'for c in /sys/class/drm/card*-*/modes; do echo "== $c"; cat "$c"; done'
save drm-edid.txt sh -c 'for e in /sys/class/drm/card*-*/edid; do echo "== $e"; [ -s "$e" ] && sha256sum "$e" && od -An -tx1 "$e" | head -20; done'
save i2c.txt sh -c 'ls -l /sys/bus/i2c/devices 2>/dev/null; for d in /sys/bus/i2c/devices/*-*; do echo "$d name=$(cat $d/name 2>/dev/null)"; done'
save temperature.txt sh -c 'for z in /sys/class/thermal/thermal_zone*/type; do echo "$(cat $z) $(cat ${z%type}temp 2>/dev/null)"; done; for h in /sys/class/hwmon/hwmon*; do echo "== $h"; cat $h/name 2>/dev/null; ls $h 2>/dev/null | grep -E "temp|fan" | while read f; do echo "$f=$(cat $h/$f 2>/dev/null)"; done; done'
save delete-sleep.txt sh -c 'cat /sys/power/mem_sleep 2>/dev/null; cat /sys/power/state 2>/dev/null'
save cmdline.txt sh -c 'cat /proc/cmdline; ls /boot/dtb* /boot/dtbs 2>/dev/null | head -30'

# --- Firmware files (names and sizes only; no vendor blobs copied out) ----------
for base in /lib/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15 /lib/firmware/updates/qcom/x1e80100/ASUSTeK/vivobook-s15 /lib/firmware/qcom/x1e80100/LENOVO/83ED /lib/firmware/qcom /lib/firmware/ath12k/WCN7850/hw2.0 /lib/firmware/qca; do
  [ -d "$base" ] || continue
  echo "== $base"
  find "$base" -maxdepth 3 -type f -printf '%p %s\n' 2>/dev/null
done > "$OUT/firmware/list.txt"

# --- EFI / virtualisation (read-only) -------------------------------------------
save efivars.txt sh -c 'cat /sys/firmware/efi/efivars/BootOrder-* 2>/dev/null | od -An -tx1 | head -5; ls /sys/firmware/efi/efivars 2>/dev/null | grep -E "^(Boot|SecureBoot|PK|KEK|db)" | head -40'
if have efibootmgr; then save efibootmgr.txt efibootmgr -v; fi
save virt.txt sh -c 'ls -l /dev/kvm 2>/dev/null || echo "no /dev/kvm"; cat /proc/cpuinfo | grep -m1 -iE "Features.*(el2|vhe)" || true; dmesg 2>/dev/null | grep -iE "kvm|hyp|gunyah" | head -20'
save systemd.txt sh -c 'systemctl --version 2>/dev/null | head -1; upower -i $(upower -e 2>/dev/null | grep battery | head -1) 2>/dev/null | head -25'

# --- Candidate values for the local profile check -------------------------------
{
  echo "# Generated by tools/asus/collect-diagnostics.sh on $(date -Is). Review before use."
  echo "# Values below are identity-free. Never copy another machine's config/machine.env."
  echo "DMI_PRODUCT=$(cat /sys/class/dmi/id/product_name 2>/dev/null || echo unknown)"
  echo "DMI_BOARD=$(cat /sys/class/dmi/id/board_name 2>/dev/null || echo unknown)"
  echo "BIOS=$(cat /sys/class/dmi/id/bios_version 2>/dev/null || echo unknown)"
  echo "CPU_ONLINE=$(cat /sys/devices/system/cpu/online 2>/dev/null || echo unknown)"
  echo "MEM_TOTAL=$(awk '/MemTotal/ {printf "%.2f GiB", $2/1048576}' /proc/meminfo 2>/dev/null || echo unknown)"
  echo "DT_MODEL=$(tr -d '\0' < /sys/firmware/devicetree/base/model 2>/dev/null || echo none)"
  echo "DT_COMPATIBLE=$(tr '\0' ',' < /sys/firmware/devicetree/base/compatible 2>/dev/null || echo none)"
} > "$OUT/machine.env.candidate"

# --- Findings summary -----------------------------------------------------------
{
  echo ""
  echo "== Quick checks =="
  printf 'Product: %s\n' "$(cat /sys/class/dmi/id/product_name 2>/dev/null || echo unknown)"
  printf 'Online CPUs: %s\n' "$(cat /sys/devices/system/cpu/online 2>/dev/null || echo unknown)"
  printf 'MemTotal: %s\n' "$(awk '/MemTotal/ {printf "%.2f GiB", $2/1048576}' /proc/meminfo 2>/dev/null || echo unknown)"
  printf 'iSC/APFS partitions visible: %s\n' "$(lsblk -o PARTTYPENAME 2>/dev/null | grep -cE 'Apple APFS|iBootSystemContainer' || true)"
  printf 'Firmware files under ASUSTeK/vivobook-s15: %s\n' "$(find /lib/firmware -path '*ASUSTeK/vivobook-s15*' -type f 2>/dev/null | wc -l)"
} >> "$OUT/summary.txt"

tar -C "$(dirname "$OUT")" -czf "$OUT/asus-s5507qa-diag-$STAMP.tar.gz" "$(basename "$OUT")"
echo "Diagnostics written to $OUT"
echo "Archive: $OUT/asus-s5507qa-diag-$STAMP.tar.gz"
echo "Review summary.txt and machine.env.candidate. Do not share full dmesg or EFI variable dumps publicly."
