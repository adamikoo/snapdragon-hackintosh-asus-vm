# 由内核和 KC 两个构建入口共同加载。每个试验使用独立的版本头、链接布局和产物。
# Optional hardware profile (config/profiles/<name>.env). Example:
#   X1E_PROFILE=asus-vivobook-s15-s5507qa-x1e78-16g tools/stage1-kc/build-kc-x1e.sh
# Selecting a profile sets X1E_BOARD / X1E_SOC / X1E_GPU_VA_GIB and other defaults.
# Explicit environment variables win. With no X1E_PROFILE the Lenovo 83ED behavior is unchanged.
if [ -n "${X1E_PROFILE:-}" ]; then
  _x1e_prof="$ROOT/config/profiles/$X1E_PROFILE.env"
  [ -f "$_x1e_prof" ] || { echo "ERROR: unknown X1E_PROFILE '$X1E_PROFILE' (looked for $_x1e_prof)" >&2; exit 1; }
  while IFS='=' read -r _k _v; do
    case "$_k" in
      X1E_*) [ -n "${!_k:-}" ] || export "$_k=$_v" ;;
    esac
  done < <(grep -E '^X1E_[A-Z0-9_]+=' "$_x1e_prof" || true)
  unset _x1e_prof _k _v
fi
# Board facts (firmware subdirectory, panel variant, kext -D defines) from config/boards/<id>.json.
if [ -n "${X1E_BOARD:-}" ]; then
  _x1e_board_env="$(python3 "$ROOT/tools/stage1-kernel/board_profiles.py" --shell "$X1E_BOARD")" || exit 1
  eval "$_x1e_board_env"
  unset _x1e_board_env
  export X1E_KEXT_DEFINES_BOARD X1E_FW_BOARD_REL X1E_GPU_ZAP_LINUX X1E_PANEL_VARIANT X1E_BOARD_ID X1E_BOARD_KIND
fi
X1E_SOURCE="$ROOT/build/xnu-x1e"
WORK="$X1E_SOURCE"
OUT_EFI="$ROOT/build/efi"
KC27_BIN="$DVM/out/kc/kc27.bin"
DARWIN_VERSION=25.5.0
case "${X1E_KC_PROFILE:-legacy}" in
  legacy) ;;
  26C60-control|26C60)
    WORK="$X1E_SOURCE/$X1E_KC_PROFILE"
    OUT_EFI="$WORK/efi"
    DARWIN_VERSION=27.3.0
    if [[ "$X1E_KC_PROFILE" == 26C60 ]]; then
      KC27_BIN="$ROOT/build/26C60/kc-26C60-vma2.bin"
    fi
    ;;
  *) echo "Unknown X1E_KC_PROFILE: $X1E_KC_PROFILE" >&2; exit 1 ;;
esac
