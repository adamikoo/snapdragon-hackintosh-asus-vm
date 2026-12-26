#!/usr/bin/env bash
# build-asus.sh - single entry point for the ASUS Vivobook S 15 S5507QA port and the Windows ARM64 VM.
#
# Targets:
#   native  ASUS bare-metal boot bundle (UniXNU + DarwinBoot + KC + ADT), run on an aarch64 Linux
#           next to Windows, with the macOS-DroidVM toolchain in DVM_DIR.
#   vm      QEMU VM configuration, VM ADT and (when a virtio-capable k27 KC is supplied) ESP bundle.
#   all     both targets.
#
# Examples:
#   tools/asus/build-asus.sh --target native --dry-run
#   X1E_IPSW=UniversalMac_27.3_26C60_Restore.ipsw tools/asus/build-asus.sh --target native --deploy
#   tools/asus/build-asus.sh --target vm            # then run the Windows scripts on Windows 11 ARM64
#
# Safety: never writes firmware partitions or BootOrder. Deploy uses the upstream one-shot BootNext flow.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
TARGET="native"
PROFILE=""
DRY=0
DEPLOY=0
NO_WIFI=0
FORCE=0

usage() {
  sed -n '2,18p' "$0" | sed 's/^# \{0,1\}//'
}

while [ $# -gt 0 ]; do
  case "$1" in
    --target) TARGET="${2:-}"; shift 2 ;;
    --profile) PROFILE="${2:-}"; shift 2 ;;
    --dry-run) DRY=1; shift ;;
    --deploy) DEPLOY=1; shift ;;
    --no-wifi) NO_WIFI=1; shift ;;
    --force) FORCE=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "ERROR: unknown option $1 (try --help)" >&2; exit 2 ;;
  esac
done
case "$TARGET" in native|vm|all) ;; *) echo "ERROR: --target must be native, vm or all" >&2; exit 2 ;; esac

say()  { printf '\n== %s\n' "$*"; }
run()  { if [ "$DRY" = 1 ]; then printf '  DRY: %s\n' "$*"; else printf '  + %s\n' "$*"; "$@"; fi; }
fail() { echo "ERROR: $*" >&2; exit 1; }

DVM="${DVM_DIR:-$HOME/Documents/Github/xnulinux-dvm}"
MACHINE_ENV="${X1E_MACHINE_ENV:-$ROOT/config/machine.env}"

# ---------------------------------------------------------------------------------
build_vm() {
  say "VM target: QEMU aarch64 virt, software rendering"
  run python3 "$ROOT/tools/asus/validate-profile.py" --profile "${VM_PROFILE:-vm-aarch64-virt-8g}"
  run python3 "$ROOT/tools/vm/gen-vm-config.py" --out "$ROOT/build/vm"
  if [ -f "$MACHINE_ENV" ]; then
    run bash "$ROOT/tools/vm/build-vm-adt.sh" --out "$ROOT/build/vm/esp/Payloads/kc-x1e.macho.adt"
  else
    echo "  WARN: $MACHINE_ENV is missing. The VM ADT is not generated."
    echo "        Run tools/gen-identity.py (on any Linux/macOS) or set X1E_MACHINE_ENV, then re-run."
  fi
  if [ -n "${X1E_VM_KC:-}" ]; then
    run bash "$ROOT/tools/vm/assemble-vm-bundle.sh" --kc "$X1E_VM_KC" ${X1E_VM_TRUSTCACHE:+--trustcache "$X1E_VM_TRUSTCACHE"}
  else
    echo "  NOTE: no virtio-capable k27 Kernel Collection supplied (X1E_VM_KC is unset)."
    echo "        The bare-metal X1E KC built by the native target cannot boot in QEMU virt."
    echo "        Prepare the hosted/virtio k27 KC with the upstream DroidVM toolchain, then run:"
    echo "          X1E_VM_KC=/path/to/kc-virt.macho tools/vm/assemble-vm-bundle.sh --kc \$X1E_VM_KC"
    echo "        This path is NOT verified (see docs/en/asus-s5507qa-vm.md)."
  fi
  cat <<EOF

  Next steps on Windows 11 ARM64:
    1. python tools/vm/gen-vm-config.py                       (or copy build\\vm from this machine)
    2. powershell -ExecutionPolicy Bypass -File tools/vm/windows/install-deps.ps1
    3. powershell -ExecutionPolicy Bypass -File tools/vm/windows/check-host.ps1
    4. powershell -ExecutionPolicy Bypass -File tools/vm/windows/create-vm-disk.ps1
    5. Write the guest disk image onto build\\vm\\disk\\macos-vm.img (docs/en/asus-s5507qa-vm.md section 5)
    6. powershell -ExecutionPolicy Bypass -File tools/vm/windows/launch-vm.ps1
EOF
}

# ---------------------------------------------------------------------------------
build_native() {
  local profile="${PROFILE:-asus-vivobook-s15-s5507qa-x1e78-16g}"
  say "Native target: profile $profile"
  run python3 "$ROOT/tools/asus/validate-profile.py" --profile "$profile"

  # Load profile values for the checks below (explicit environment wins).
  while IFS='=' read -r k v; do
    case "$k" in X1E_*) [ -n "${!k:-}" ] || export "$k=$v" ;; esac
  done < <(grep -E '^X1E_[A-Z0-9_]+=' "$ROOT/config/profiles/$profile.env" || true)
  eval "$(python3 "$ROOT/tools/stage1-kernel/board_profiles.py" --shell "$X1E_BOARD")"

  # Prerequisites: a real build fails clearly; --dry-run only warns so the command plan can be inspected.
  need() {
    if [ -e "$1" ]; then return 0; fi
    if [ "$DRY" = 1 ]; then printf 'NOTE (dry-run, prerequisite missing): %s\n' "$2" >&2; return 0; fi
    fail "$2"
  }
  need "$MACHINE_ENV" "missing $MACHINE_ENV: cp config/machine.env.example config/machine.env && tools/gen-identity.py (keep it local, never commit)"
  need "$DVM/out/k27/xnu/osfmk" "missing macOS-DroidVM kernel tree at $DVM/out/k27/xnu. Set DVM_DIR or follow the install guide section 4.1."
  need "$DVM/toolchains/linux/bin26/target-clang" "missing DroidVM clang toolchain at $DVM/toolchains/linux/bin26. Run DroidVM scripts/setup-env.py toolchain."
  need "$DVM/out/kc/kc27.bin" "missing Apple k27 kernelcache at $DVM/out/kc/kc27.bin. Run DroidVM product.py inputs."
  need "$DVM/out/x12377/un/build/platform-12377-arm64e/ArmCpu/ArmCpu.cpp" "missing DroidVM x12377 platform build (ArmCpu/ArmDTPlatform). Run DroidVM product.py kernel."

  # Local firmware (never redistributed). Paths come from the board profile.
  local fw_missing=0
  local fw_list=(
    "/lib/firmware/qcom/gen70500_gmu.bin"
    "/lib/firmware/qcom/gen70500_sqe.fw"
    "$X1E_GPU_ZAP_LINUX"
  )
  for f in "${fw_list[@]}"; do
    [ -z "$f" ] && continue
    if [ ! -s "$f" ]; then echo "  MISSING firmware: $f"; fw_missing=1; fi
  done
  if [ "$fw_missing" = 1 ]; then
    echo "  Fix: stage the ASUS firmware from your own Windows/Linux installation:"
    echo "         tools/asus/fetch-asus-firmware.sh --windows /mnt/windows-ro"
    echo "       (expected board subdir: ${X1E_FW_BOARD_REL:-unknown})"
    fail "required firmware is missing (no vendor firmware is stored in this repository)"
  fi

  # Trust cache must match the macOS build of the system disk.
  local profile_dir="$ROOT/build/xnu-x1e/${X1E_KC_PROFILE:-legacy}/efi"
  local tc="$ROOT/build/efi/kc-x1e.macho.trustcache"
  [ "${X1E_KC_PROFILE:-legacy}" = legacy ] || tc="$profile_dir/kc-x1e.macho.trustcache"
  if [ ! -s "$tc" ]; then
    [ -n "${X1E_IPSW:-}" ] || fail "missing trust cache $tc. Set X1E_IPSW=/path/to/UniversalMac_27.3_26C60_Restore.ipsw (Apple download, not shipped here) or run tools/build-trustcache.py yourself."
    [ -f "$X1E_IPSW" ] || fail "X1E_IPSW does not exist: $X1E_IPSW"
    run env X1E_BOARD="$X1E_BOARD" python3 "$ROOT/tools/build-trustcache.py" --ipsw "$X1E_IPSW" --out "$tc"
  fi

  if [ ! -d "$ROOT/refs/UniXNU_DarwinBoot/.git" ]; then
    run bash "$ROOT/tools/fetch-refs.sh"
  fi
  say "Building UniXNU.efi and DarwinBoot.efi"
  run bash "$ROOT/tools/build-unixnu-efi.sh"

  if [ ! -d "$ROOT/build/xnu-x1e/xnu/osfmk" ] || [ "$FORCE" = 1 ]; then
    say "Preparing XNU tree with patches/xnu-x1e"
    run env FORCE="${FORCE:-0}" bash "$ROOT/tools/stage1-kernel/prepare-tree.sh"
  else
    echo "== XNU tree already prepared (FORCE=1 refreshes it)"
  fi

  if [ "$NO_WIFI" != 1 ]; then
    if [ ! -d "$ROOT/build/ath12k/src" ]; then
      say "Preparing Ath12k Wi-Fi sources"
      run bash "$ROOT/tools/stage5-wifi/prepare-ath12k.sh"
    fi
  fi

  say "Building the ASUS Kernel Collection, GPU add-on and ADT"
  run env X1E_PROFILE="$profile" X1E_BOARD="$X1E_BOARD" X1E_SOC="$X1E_SOC" \
    X1E_GPU_ZAP_LINUX="$X1E_GPU_ZAP_LINUX" X1E_MACOS_BUILD="${X1E_MACOS_BUILD:-custom}" \
    ${NO_WIFI:+WIFI_ADDON=$([ "$NO_WIFI" = 1 ] && echo 0 || echo 1)} \
    bash "$ROOT/tools/stage1-kc/build-kc-x1e.sh"

  echo
  echo "Artifacts:"
  echo "  $ROOT/build/efi/UniXNU.efi"
  echo "  $ROOT/build/efi/DarwinBoot.efi"
  echo "  $ROOT/build/efi/kc-x1e.macho*        (ADT targets board $X1E_BOARD, SoC $X1E_SOC)"
  echo "  boot menu: ${X1E_BOOT_CFG:-config/unixnu.toml}"
  if [ "$DEPLOY" = 1 ]; then
    [ "$DRY" = 1 ] || [ "$(id -u)" = 0 ] || fail "--deploy needs root (run with sudo) because it writes the ESP"
    say "Deploying to the ESP (one-shot BootNext, BootOrder untouched)"
    run env X1E_BOOT_CFG="${X1E_BOOT_CFG:-$ROOT/config/unixnu.toml}" bash "$ROOT/tools/deploy-esp.sh"
  else
    cat <<EOF

  Next: review the artifacts, then deploy (one-shot BootNext, BootOrder untouched):
    sudo X1E_BOOT_CFG=${X1E_BOOT_CFG:-config/unixnu.toml} tools/deploy-esp.sh
    (the deploy script installs the boot menu from X1E_BOOT_CFG; default is the Lenovo config/unixnu.toml)
  First boot on the ASUS laptop: choose "macOS 27 (ASUS safe: CPU graphics, 60 Hz)".
  This port is NOT verified on physical ASUS hardware. See docs/en/asus-s5507qa-vm.md.
EOF
  fi
}

case "$TARGET" in
  vm) build_vm ;;
  native) build_native ;;
  all) build_native; build_vm ;;
esac
