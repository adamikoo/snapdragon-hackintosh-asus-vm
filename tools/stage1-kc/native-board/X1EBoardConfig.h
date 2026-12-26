/* SPDX-License-Identifier: BSD-2-Clause-Patent */
/*
 * X1EBoardConfig.h: compile-time board defaults shared by the native kexts.
 *
 * Values come from config/boards/<board>.json through tools/asus/build-asus.sh and
 * tools/stage1-kc/build-kc-x1e.sh (X1E_KEXT_DEFINES). Left unset, every macro keeps
 * the original Lenovo Yoga Slim 7x (83ED) value so upstream builds are unchanged.
 *
 *   X1E_FW_BOARD_REL   "LENOVO/83ED" (default) or "ASUSTeK/vivobook-s15"
 *   X1E_ASUS_PANEL     0 (default, Lenovo ATNA45DC02 timing switch) or 1 (ASUS ATNA56AC03, no timing switch yet)
 *   X1E_PANEL_WIDTH    panel width in pixels (default 2944)
 *   X1E_PANEL_HEIGHT   panel height in pixels (default 1840)
 *
 * The firmware path layout under /private/var/firmware/qcom/x1e80100/ matches what
 * ASUS Linux firmware uses (qcadsp8380.mbn, qccdsp8380.mbn, qcvss8380.mbn, qcdxkmsuc8380.mbn).
 * Kernels using /lib/firmware on Linux need the same board subdirectory.
 */
#ifndef X1E_BOARD_CONFIG_H
#define X1E_BOARD_CONFIG_H

#ifndef X1E_FW_BOARD_REL
#define X1E_FW_BOARD_REL "LENOVO/83ED"
#endif

#ifndef X1E_ASUS_PANEL
#define X1E_ASUS_PANEL 0
#endif

#ifndef X1E_PANEL_WIDTH
#define X1E_PANEL_WIDTH 2944
#endif

#ifndef X1E_PANEL_HEIGHT
#define X1E_PANEL_HEIGHT 1840
#endif

/* macOS staging root: /private/var/firmware/qcom/x1e80100/<board subdir> */
#define X1E_FW_MACOS_PREFIX "/private/var/firmware/qcom/x1e80100/"
#define X1E_FW_MACOS_ROOT X1E_FW_MACOS_PREFIX X1E_FW_BOARD_REL
#define X1E_FW_DSP_DIR X1E_FW_MACOS_ROOT "/dsp"

#endif /* X1E_BOARD_CONFIG_H */
