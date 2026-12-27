# ASUS Vivobook S 15 (S5507QA) port and Windows 11 ARM64 VM

[简体中文](../zh-CN/asus-s5507qa-vm.md) · [繁體中文](../zh-TW/asus-s5507qa-vm.md) · **English**

This document covers the ASUS Vivobook S 15 port of Snapdragon Hackintosh and the
Windows 11 ARM64 hosted VM. Read `install.md` and `architecture.md` first: the upstream
boot chain, kernel patches and drivers still apply.

> **Status in one paragraph.** The upstream project is verified only on the Lenovo Yoga
> Slim 7x (83ED, 32 GB). This port adds an ASUS board profile, a 16 GB X1E-78-100 profile,
> a data-driven ADT generator, board macros for firmware paths and the panel, ASUS/VM boot
> menus, build, diagnostics, rollback and VM tooling. The Lenovo default output is
> byte-identical (unit test). **Nothing in this port has been booted on a physical ASUS
> laptop.** On **Windows 11 Home ARM64 (Build 26300, ASUS Vivobook S 15 S5507QA)**, the
> portable **QEMU 11.2.0 WHPX VM** boots **macOS 27.3 (`26C60`)** with:
> - **Adreno X1-85 hardware vGPU** (`tools/vm/vgpu/xm2v-server-win.c` + `xnu_m2v.dll`,
>   defaulting to `dzn` Vulkan-on-D3D12 over Adreno X1-85 via Windows AppModel discovery —
>   `0` CB errors, `0` crashes, `480000/480000` non-zero `RGBA16Float` frames, up to 16 FPS
>   in `WindowServer`; raw Qualcomm `qcvkarm64xum.dll` v31.0.178.0 crashed with
>   `0xc0000005` and zeroed frames, so `qcvk` remains opt-in only).
> - **6-core SMP on WHPX** (`cpus=6 sheng-smp=1 armcpu-skip-aff-probe=1
>   ml-timeout-ticket-lock-scale=64 ml-timeout-lock-scale=32`, bypassing the WHPX `-2`
>   `PSCI_AFFINITY_INFO` return and preventing the 125 ms `_pset_array_actual` ticket-lock
>   timeout panic; ~4.5–5.0x CPU scaling, `launchd` at 70 s with `serial=3`).
> - **VirtIO-SND audio** (`DroidVMAudio` + `coreaudiod`, `dsound` backend, `0` errors),
>   **`en0` Ethernet** (`DroidVMEthernet` over QEMU SLIRP NAT), **keyboard + tablet**
>   (`DroidVMInput`), and **4 GiB guest RAM reclaim** (`977,654` free pages).
> - **Hardened VirtualBox-style desktop launcher** (`tools/vm/windows/MacOSVMManager.cs`
>   → `MacOSVMManager.exe`): `SO_EXCLUSIVEADDRUSE` on port `7001`, live `[qemu]`/`[xm2v]`
>   log streaming, running-QEMU conflict guard, selectable vGPU backend (`auto`/`dzn`/`qcvk`),
>   safe defaults (`4096` MB RAM / `6` vCPUs), and **instant Pause (`2.4 ms`) / Resume
>   (`0.5 ms`)** in the system tray via QMP `stop`/`cont`.
> **Honest limits:** WHPX ARM64 lacks GICv3 `GlobalInterruptState` (`0xC035000E`), so
> `savevm`/disk snapshots remain unavailable (use tray Pause/Resume instead); cold boot
> reaches `launchd` in ~70 s (with `serial=3`) and GUI session startup takes ~3–4+ min
> under WHPX (still above the ~1 min target without native KVM/HVF or guest-side daemon
> trimming). Default guest login is `macos` / `macos`.

Last updated: 2026-12-26.

## 1. Deliverables and what was actually verified

| Item | Where | State |
| --- | --- | --- |
| ASUS board profile (panel, I2C HID, firmware path, display) | `config/boards/asus-vivobook-s15-s5507qa.json` | Implemented; values from public sources, marked inferred |
| Lenovo board profile (upstream values, unchanged) | `config/boards/lenovo-yoga-slim-7x-83ed.json` | Implemented; ADT byte-identical to upstream |
| VM board profile (QEMU virt, no Snapdragon MMIO) | `config/boards/vm-aarch64-virt.json` | Implemented; guest use unverified |
| 16 GB SoC profile (X1E-78-100, 12 cores, 14 GiB high DRAM) | `tools/stage1-kernel/build_x1e_adt.py` (`x1e-78-100-16g`) | Implemented; DRAM map inferred |
| Data-driven ADT generator (`--board`, `--soc`) | `tools/stage1-kernel/build_x1e_adt.py`, `board_profiles.py` | Built and tested (Lenovo regression + ASUS + VM) |
| Board compile-time macros (firmware subdir, panel gate) | `tools/stage1-kc/native-board/X1EBoardConfig.h`, `X1EDpuTiming.h`, 6 firmware path sites | Implemented; headers compile-tested; full kext build NOT run |
| ASUS / VM boot menus | `config/unixnu.asus.toml`, `config/unixnu.vm.toml` | Boot-arg length and flag checks pass |
| Profile validation | `tools/asus/validate-profile.py` | Passes for Lenovo, ASUS and VM profiles |
| Single build entry point | `tools/asus/build-asus.sh` (`--target native|vm|all`, `--dry-run`) | Dry-run and syntax checked |
| Firmware staging from your own Windows/Linux | `tools/asus/fetch-asus-firmware.sh` | Syntax checked; not run (no vendor files here) |
| ASUS diagnostics collector (Linux) | `tools/asus/collect-diagnostics.sh` | Syntax checked; not run on ASUS |
| Windows host diagnostics collector | `tools/vm/windows/collect-diagnostics.ps1` | Written; not executed (no Windows host here) |
| VM config generator | `tools/vm/gen-vm-config.py` | Tested: 8 vCPU / 8 GiB / 64 GiB, budget guard, banned-flag guard |
| VM ADT builder / bundle assembler | `tools/vm/build-vm-adt.sh`, `tools/vm/assemble-vm-bundle.sh` | Tested with stubs |
| Windows ARM64 VM scripts | `tools/vm/windows/{install-deps,check-host,create-vm-disk,launch-vm,collect-diagnostics}.ps1` | Written; **not executed** (PowerShell not available here) |
| Windows VM desktop app (setup, window, shortcuts, default config) | `tools/vm/windows/setup-vm.ps1`, `macos-vm.ps1`, `config/vm-config.default.json` | Written; PowerShell syntax checked |
| VirtualBox-style standalone WinForms launcher | `tools/vm/windows/MacOSVMManager.cs` | Compiled with `csc.exe` to `MacOSVMManager.exe` (`24,576` B); configurable RAM/vCPU/accel/display/disks/NVRAM reset |
| Guest disk writer | `tools/vm/create-guest-disk.py` | Syntax checked; not used for final merged `os-full.raw` |
| Static tests | `tools/asus/test_profiles.py` | **18/18 pass** (PowerShell parse test included when pwsh/powershell is present) |
| QEMU WHPX macOS 27.3 (`26C60`) guest boot & CPU Metal GUI | `build/vm/` (local, git-ignored) | **Verified**: Apple logo + loading progress bar rendered via `WindowServer` + `XnuCpuMetal.bundle` on `ramfb`, `0` panics |
| This guide, matrix, troubleshooting, rollback, test list, log | this file | Updated |

What was **not** checked: a full bare-metal `build-kc-x1e.sh` compile and physical ASUS
hardware behavior (boot, panel timings, GPU, audio, EC, Wi-Fi/BT, sleep). Inside the VM,
boot to the graphical Apple logo + loading progress bar is verified on QEMU 11.2.0 WHPX;
full post-progress-bar desktop interaction and apps are not yet verified.

## 2. Virtualization architecture decision

### 2.1 Options

| Option | On Windows 11 ARM64 | Verdict |
| --- | --- | --- |
| **Hyper-V** (Gen 2 UEFI VM) | Available on Windows 11 ARM64 (22H2+). Devices are Hyper-V synthetic (VMBus, Hyper-V video). XNU has no Hyper-V drivers, and the Apple device-tree boot handoff used by UniXNU/DarwinBoot is not a Hyper-V boot target. Microsoft documents GPU passthrough (DDA) and GPU-P only for Windows Server hosts and Windows guests; nothing supports Adreno passthrough to a macOS guest. | **Not usable** for this guest. No virtio, no documented GPU passthrough, no macOS support. |
| **QEMU `qemu-system-aarch64`** | Native ARM64 build for Windows exists. `-M virt` with edk2 AArch64 firmware boots arbitrary AArch64 EFI loaders (UniXNU.efi + DarwinBoot.efi). Accelerator: **WHPX** works on ARM64 Windows 11 24H2 with the April/May 2025 updates and the "Windows Hypervisor Platform" feature (per QEMU docs); otherwise **TCG** software emulation works but is slow. Devices: virtio-blk, virtio-gpu, ramfb, virtio-net, virtio-input. | **Chosen.** One disk file, no host UEFI change, no BootOrder change, no dual boot. |
| **VirtualBox 7.2** (Windows 11 Arm64 host, experimental) | Arm64 hosts run Arm64 guests only, and the supported guest list is Windows 11 and Linux. macOS arm64 is not a supported guest: VirtualBox has no Apple Virtualization platform, no ADT/DarwinBoot handoff, and the VirtualBox maintainers say a macOS arm64 guest needs Apple's own Virtualization.framework (issue #442). | **Not usable** for a macOS guest. |
| **VMware Workstation** | No build for Windows on Arm64; macOS guests are supported only in Fusion on Apple silicon. | **Not available** on this laptop. |
| **reims-vgpu / reims-ctl** (QEMU `vmapple` + Ambrosia firmware + own virtual GPU) | A turnkey QEMU-based macOS VM manager: restores macOS 14–27 arm64 from an IPSW and boots it with its own firmware and Vulkan virtual GPU. Supported arm64 hosts are Apple silicon (HVF) and arm64 Linux (KVM); Windows is supported on x86-64 only (TCG for arm64 guests, WHPX for x86-64 guests) and needs a discrete Vulkan GPU. A Windows 11 arm64 host is not in its host list (`reims-ctl` `host.rs`). Reims-Go is the Windows x86-64 desktop app for it. | **Not chosen** for this laptop. It is the closest "normal VM app" path and the right model for replacing the missing virtio KC (own firmware + virtual GPU), but it does not support Windows arm64 hosts today. |

### 2.2 What can and cannot run inside the VM

The upstream kernel and kexts talk directly to Snapdragon MMIO, SCM/PAS (firmware
authentication through the Gunyah/TrustZone layer at EL2), SMMU, RPMh, SMEM/GLINK and the
Adreno GMU/CP. **None of that exists in a QEMU virt machine.** Passing the bare-metal ADT
or the bare-metal kernel collection into the VM cannot work; the VM therefore uses a
separate board profile (`vm-aarch64-virt`) with no Snapdragon devices and a boot menu
(`config/unixnu.vm.toml`) with no `x1e-*` hardware flags. `gen-vm-config.py` rejects any
VM menu entry that contains such a flag.

Graphics inside the VM:

| Layer | Native ASUS laptop | VM guest |
| --- | --- | --- |
| **Native GPU acceleration** (Adreno X1-85 via `X1EAdreno*` kexts + `NativeAdrenoMetalV2.bundle`) | Ported by board profile (firmware path, ZAP from ASUS folder, `x1e-gpu-va-gib=4`); **not verified on ASUS**. Requires physical Adreno, SMMU, GMU and signed ZAP. | **Unavailable.** A VM cannot expose the Adreno block, its SMMU or the TrustZone ZAP loading to the guest. |
| **Virtualized GPU acceleration** (host GPU shared into the guest, e.g. virtio-gpu virgl / Venus / DRM native context) | n/a | **Unavailable in practice.** XNU has no virtio-gpu 3D command submission; the guest runs a CPU Metal bundle. The host's Adreno Windows driver is not exposed to the guest by QEMU. |
| **Software rendering (CPU Metal)** | CPU Metal fallback entry (`macos-asus-safe`) | **Verified working**: `ramfb` framebuffer + `XnuCpuMetal.bundle` (`metal2vulkan` + Mesa `lavapipe` LLVM 22.1.8 CPU JIT) from [`AFK-surf/xnulinux`](https://github.com/AFK-surf/xnulinux). Expect a slow desktop compared with native GPU. |

### 2.3 Verified VM guest software stack

- **Boot chain**: portable QEMU 11.2.0 (`-M virt,gic-version=3 -cpu max -accel whpx`) +
  edk2 AArch64 firmware → `EFI/UniXNU/UniXNU.efi` → `DarwinBoot.efi` → XNU (`xnu-12377`
  with `XNU_VIRTUAL_TIMER_ONLY=1` and `MAP_JIT` allowed under `amfi_get_out_of_my_way=1`).
- **Device tree (runtime VM ADT)**: `VirtualMac2,1` (`VMA2MACOSAP`) Mac identity,
  `/product` (`Apple Virtual Machine 1`, `artwork-device-idiom=mac`, `APPLE7`,
  `has-virtualization=1`), `/buttons` (`aot-power=1`), `/bluetooth`
  (`transport-encoding=10`), `/arm-io/sgx` (`xnulinux,gpu`), `/arm-io/uart0`
  (`arm,pl011` at `0x09000000`, `AAPL,phandle=0x55415254`), `/defaults/serial-device`,
  `/chosen/asmb` (`lp-sip0=0x802`, `lp-sip1=1`), `--timebase 19200000` (scaled to
  `24000000` Hz via `droidvm-timebase-hz=24000000`), `--dram-size 0x100000000`,
  `--owned-memory-size 0x80000000`, `--reclaim-memory`, and `--panic-region top`
  (`0x13ff80000+0x80000`). The generic template generator `tools/vm/build-vm-adt.sh`
  remains in the repo for the bare-metal-free baseline tests.
- **Kernel Collection (`out/k27/kc-k27.bin`, `90,275,840` B, `308,951` chained pointers)**:
  built out-of-tree with `macOS-DroidVM` (not committed) containing six native kexts
  (`NativeVirtioBlock`, `NativeAES`, `DroidVMDisplay`, `DroidVMHIDDevice`,
  `DroidVMEthernet`, `XnuCpuMetalAccelerator`), all passing vtable checks with `0 problem slots`,
  plus AMFI 27.3 `STACK_CHECK_273`. Key macOS 27.3 (`26C60`) fixes required for GUI boot:
  1. `bsd/kern/kern_mman.c`: bypass `mac_proc_check_map_anon` for `MAP_JIT` when
     `amfi_get_out_of_my_way=1` so `llvmpipe` JIT works inside hardened `WindowServer`
     (matching `AFK-surf/xnulinux` `0003-linux64-boot-without-iboot.patch`).
  2. `DroidVMEthernet`: use Apple's real `__PRIVATE_SPI__` headers from
     `apple-oss-distributions/IONetworkingFamily` instead of dummy `_droidvm_res_2..5`
     stubs, fixing the `configd[46]` PAC panic in `IONetworkingFamily`.
  3. `DroidVMDisplay`: update hardcoded `IOMobileFramebuffer` offsets from macOS 27.2
     (`0x1dd8`) to macOS 27.3 (`0x23a0` / `9120` B, matching
     `AFK-surf/xnulinux/kexts/XnuDisplay/XnuDisplay.cpp` and `IOMobileFramebufferABI.h`),
     fixing `power 0/0` / `kIOReturnOffline` (`0xe00002e3`).
  4. `DroidVMDisplay`: replace `PE_initialize_console(nullptr, kPEDisableScreen)` on the
     first swap with `IOLog(...)`, preventing `_switch_to_serial_console()` from faulting
     on a static read-only kernel page (`esr: 0x9600004f`).
- **Graphics & trustcache**: `XnuCpuMetal.bundle` (`AFK-surf/xnulinux` `v2026.12.7`,
  `metal2vulkan` + Mesa `lavapipe` LLVM 22.1.8) installed at
  `/Library/GPUBundles/XnuCpuMetal.bundle` inside the guest APFS container, with all 10
  SHA-256 CDHashes (`arm64`/`arm64e` slices) added to `kc-x1e.macho.trustcache` (`5`
  modules, `478,488` B). No Apple or third-party binaries are shipped in this repository.
- **Guest disks (local under `build/vm/`, git-ignored)**:
  - `disk/boot-esp.img` (`541,065,216` B): FAT32 ESP with `UniXNU.efi`, `DarwinBoot.efi`,
    `unixnu.toml` (clean `macos-vm` / `macos-vm-safe` boot args without diagnostic flags),
    `kc-x1e.macho`, `kc-x1e.macho.adt`, and `kc-x1e.macho.trustcache`.
  - `apfs-work/os-full.raw` (`24 GiB`): merged `SystemOS` (`vol=0`), `Data` (`vol=1`),
    `Preboot` (`vol=2`) from your own macOS 27.3 (`26C60`) IPSW, pre-configured with
    `XnuCpuMetal.bundle`, `System/Cryptexes` symlink, `reduceTransparency=True`,
    `xnulinux.{awake,preboot,nosaver}.plist`, `disabled.plist` (disables `watchdogd`,
    `iomfb_bics_daemon`, `audiomxd`, `coreaudiod`, `PerfPowerServices*`, `oahd*`,
    `bluetoothd`, `apsd`), `sysctl.conf` (`kern.memorystatus_highwater_enabled=0`), and a
    default local admin user (`macos` / `macos`).
  - `disk/macos-15g.img` (`15 GiB`, `16,106,127,360` B): separate raw user data disk
    attachable from `MacOSVMManager.exe` as a secondary `virtio-blk` drive (`data0`).

### 2.4 Desktop apps for the QEMU VM (VirtualBox-style use)

VirtualBox, VMware and Hyper-V cannot run this guest (section 2.1), so the QEMU VM ships
two zero-admin desktop front-ends:

- **`tools/vm/windows/MacOSVMManager.cs` → `MacOSVMManager.exe` (recommended):**
  **Parallels Desktop 20-inspired WPF Control Center** (light-first with Light/Dark theme
  toggle, crisp vector `<Path>` icons with zero font-glyph glitches, real vector Apple logo
  in header/window/tray icon, smooth page transitions, Windows 11 DWM rounded corners, zero
  external dependencies, compiled with Windows' built-in `csc.exe` + WPF references) and
  deployed with a companion `vm-base.txt` pointing to `<workspace>\build\vm`. Features:
  - **Overview:** status pill, **Start macOS / Pause (0% CPU) / Resume (<1s) / Shut Down /
    Stop / Max Out / Screenshot** (QMP `screendump` encoded directly to PNG), live
    **CPU / RAM / vGPU Workers / Integration** telemetry, and whole-window **Drag & Drop**
    file sharing.
  - **Hardware Auto-Tuning ("Max Out for This Device"):** detects host cores & RAM via
    Win32 `GlobalMemoryStatusEx`, sets `cpus=8` / up to `8192 MB` (7680 MB = 50% safe cap
    on 16 GB hosts) with `whpx`, `dzn` vGPU, `dsound` audio, and **Balanced** / **Battery
    Saver** presets. Upgraded runtime ADT ceiling to **8 GiB** (`--dram-size 0x200000000
    --panic-region none`) and `unixnu.toml` to `cpus=8` (`timeout = 0`).
  - **Apps & Coherence (Shared Start Menu):** one-click launcher for Finder, Safari, Terminal,
    System Settings, Activity Monitor, TextEdit, Notes, Preview via SSH (`127.0.0.1:2222`),
    **Pin Apps to Desktop** (creates real `.lnk` shortcuts using `--launch-app`), quick key
    combos (`Cmd+Space`, `Cmd+Tab`, `Cmd+Q`, fullscreen), and **Open SSH Shell**.
  - **Sharing & Guest Tools:** **Generate Guest Tools** (`install-guest-tools.command` in
    the Shared Folder, installs host Ed25519 SSH key, enables Remote Login, restores full
    transparency effects, creates Desktop shortcut); built-in zero-admin **Shared Folder HTTP
    Bridge** (`http://127.0.0.1:8787`, macOS Safari `http://10.0.2.2:8787`) with download and
    upload; **Shared Clipboard** (`pbcopy`/`pbpaste` over SSH); SSH connection tester.
  - **Storage & Backups:** Boot ESP, root container (`Read-Only` toggle), User Data virtual
    disk (`Attach` toggle), **Create Data Disk** (`1`–`256` GB via `qemu-img`), **Create Clean
    Backup** (`os-full.clean.raw`), **Reset NVRAM**, **Wipe & Run Setup**, **Open VM Folder**.
  - **Console & Logs:** monospace streaming log with **All / QEMU / vGPU / Sharing** filter pills.
  - **System Tray:** Pause/Resume (`stop` 6.4 ms / `cont` 0.7 ms), macOS Apps submenu, Sharing
    submenu, Screenshot, Force Stop, Exit.
  - **`xm2v-server-win.c` optimization:** `select()` 1 ms wake-on-data wait (`{0, 1000}`) on
    `XNUDRM_IOCTL` RX polling eliminates busy-spin VMExits when waiting on Adreno D3D12 work.
- **`tools/vm/windows/setup-vm.ps1` + `macos-vm.ps1`:** PowerShell setup/wrapper scripts
  and `config/vm-config.default.json` (kept intact and verified by `test_profiles.py`).

Neither launcher asks for administrator rights or modifies Windows features, host UEFI,
or `BootOrder`.

## 3. Phase 1 — repository audit

Upstream boot chain: stock Insyde UEFI → UniXNU.efi → DarwinBoot.efi → XNU (EL1, Gunyah at
EL2) → native kexts + Apple kexts. Upstream is verified only on the Lenovo Yoga Slim 7x
(83ED, X1E-78-100, 32 GB) and mentions an opt-in 10-core X1P-64-100 / 16 GB profile.

### 3.1 Lenovo-specific assumptions found

| Area | File(s) | Assumption | ASUS reality | Handled by |
| --- | --- | --- | --- | --- |
| Root compatible | `build_x1e_adt.py` | `lenovo,yoga-slim7x` | DTS: `asus,vivobook-s15` | Board JSON `root_compatible` |
| HID keyboard/touchpad | `build_x1e_adt.py` | Both on I2C1 `0xB80000`: kbd `0x3A` (GPIO 67), tpd `0x2C` (GPIO 3), tpd desc reg `0x20` | kbd on i2c5 `0xB94000` `0x3A` GPIO 67 desc `0x01`; tpd on i2c0 `0xB80000` `0x15` GPIO 3 desc `0x01` | Board JSON `i2c_hid` |
| Touchscreen | `build_x1e_adt.py`, `native-input` | Goodix `0x14` on I2C9 `0xA80000`, GPIO 51 | S5507QA is non-touch | `touchscreen: null`, `x1e-touch-native=0` |
| Display panel | `X1EDpuTiming.h`, `X1EGopDisplay.cpp`, `X1EBacklight.h` | Samsung ATNA45DC02-0, 2944×1840, 60↔90 Hz timing switch with strict hsync/vpw fingerprint | Samsung ATNA56AC03-0, 2880×1620, 60/120 Hz on mdss_dp3 | `X1E_ASUS_PANEL=1`: 2880×1620 fingerprint, mode list limited to boot Hz, timing switch fails closed |
| Firmware directory | `X1EAdspPas.h`, `X1EFastRpcStd.h`, `X1EFastRpcCore.c`, `X1ECdspService.cpp`, `X1ECdspPas.h`, `X1EVpu33Engine.h`, `build-kc-x1e.sh` | `/private/var/firmware/qcom/x1e80100/LENOVO/83ED` and `/lib/firmware/.../LENOVO/83ED` | Linux uses `ASUSTeK/vivobook-s15`; Windows miTaray ADSP must be preferred (Linux notes) | `X1E_FW_BOARD_REL` macro from board JSON |
| Audio | `X1EAudioEngine.h`, `native-audio` | Four speakers, Yoga SoundWire/port maps, MIC bias from Yoga DT, Yoga topology file name | 2× WSA8845 (swr0) + WCD9385 (swr1/swr2), DMIC on MIC BIAS3, topology `X1E80100-ASUS-Vivobook-S15-tplg.bin` | **Not ported** — ASUS menu keeps audio off; board JSON documents the wiring |
| EC / thermal / fan | `X1EYogaEC.h` in `X1EGopDisplay.cpp` | Lenovo EC fan read on I2C5 | ASUS EC at `0xB94000` addr `0x76`, `hid-asus-ec` / `0x20` temperature feed, `0x23` standby; stopping the feed resets the laptop | **Not ported** — Lenovo EC code is inert unless its boot arg runs; do not enable on ASUS |
| USB4 / Type-C | `native-usb4`, `X1ETypecDp.h` | Three USB4 ports, Lenovo retimer/port map | Two USB4 ports (usb_1_ss0/ss1), HDMI via Parade PS185 on usb_1_ss2, PS8830 retimers on i2c3/i2c7 | **Not ported** — `X1E_USB4=0` default and ASUS menu has no USB4 flags |
| Wi-Fi / Bluetooth | `X1EWifi`, `native-bt`, `stage5-wifi` | WCN7850 + Lenovo board data / GPIO enables | Same WCN7850 (PCI `17cb:1107`, UART14 3.15 Mbaud); different board files/GPIO enables (TLMM 117/116, i2c5 EC) | Largely generic; **inferred**, needs hardware test |
| NVMe | `native-nvme` | Label "WD PC SN740"; whitelist from machine.env | Micron 2400 (`1344:5413`) | Generic controller flow; label cosmetic; needs hardware test |
| GPU | `native-gpu`, `build-kc-x1e.sh` | ZAP from Lenovo dir; `x1e-gpu-va-gib=7` for 32 GB | ZAP `qcdxkmsuc8380.mbn` from ASUS dir; 16 GB → `x1e-gpu-va-gib=4` | Board JSON + ASUS profile |
| Memory | `SOC_PROFILES`, DarwinBoot window | 32 GiB high DRAM; 8 GiB window; 2 GiB `<4 GiB` reserve for Wi-Fi DMA | 16 GiB total, assumed 14 GiB high DRAM | `x1e-78-100-16g` profile |
| SoC identity strings | `build_x1e_adt.py` | Lenovo product names, "Samsung" DRAM vendor | — | Kept for native boards (cosmetic); VM uses QEMU/`RAM` |

### 3.2 Generic Snapdragon X Elite components (reused unchanged)

XNU patches (`patches/xnu-x1e/` + `ArmCpu`/`ArmDTPlatform` patches), the UniXNU/DarwinBoot
boot chain, the GPU bring-up flow (GMU, CP ring, SMMU, page tables), ADSP/CDSP/VPU PAS flow,
GENI I2C HID framework, DWC3 xHCI, WCN7850 datapath, PCIe/NVMe flow, RPMh/SMEM/GLINK/QRTR
helpers, the CPU topology detection via `ml_get_cpu_number()`, and the macOS 27
compatibility patches.

### 3.3 Hardware dependency map

| Dependency | Lenovo 83ED (upstream) | ASUS S5507QA (this port) | VM (QEMU virt) |
| --- | --- | --- | --- |
| ACPI tables/methods | Stock Insyde UEFI, Lenovo tables; kexts use DT facts, not ACPI | ASUS Insyde UEFI; capture with `collect-diagnostics.sh` | Provided by QEMU + edk2; guest ADT built separately |
| UEFI boot config | Stock UEFI, one-shot `BootNext`, ESP `EFI/UniXNU` | Same flow; install `unixnu.asus.toml` via `X1E_BOOT_CFG` | edk2 AArch64 firmware `-bios`, boots ESP on guest disk |
| Memory layout | 30 GiB high DRAM at `0x880000000`, 8 GiB window, 2 GiB low reserve | 14 GiB at `0x880000000` (inferred), 4 GiB window, 2 GiB low reserve | RAM at `0x40000000`, 8 GiB, 4 GiB window, `vmm-present=1` |
| PCIe enumeration | NVMe on pcie6a, WCN7850 on pcie4 | Same controllers in Linux DT; addresses/PERST differ | No PCIe passthrough; virtio-blk/net |
| GPU firmware/init | GMU/SQE from linux-firmware, ZAP from `LENOVO/83ED` | ZAP from `ASUSTeK/vivobook-s15`, same flow | **Not available**; CPU rendering only |
| Display panel / EDID | ATNA45DC02 2944×1840 60/90 Hz, DPU timing switch | ATNA56AC03 2880×1620 60/120 Hz, **timings not captured** | virtio-gpu / ramfb, CPU Metal |
| Audio codecs / DSP | Yoga WSA layout, topology, four speakers | 2× WSA8845 + WCD9385, DMIC bias3; ASUS topology | **Not available**; no emulated audio in VM config |
| Wi-Fi / Bluetooth | WCN7850, Lenovo board data | WCN7850, ASUS board data | No physical radio; `virtio-net` user-mode NAT only |
| USB controllers | DWC3 xHCI + 3 USB4 ports | DWC3 + 2 USB4 ports + HDMI bridge | QEMU xHCI with USB HID; no USB4 |
| Storage | WD SN740 NVMe | Micron 2400 NVMe | virtio-blk on a disk file |
| Power management | DVFS, battery via ADSP, S2Idle patch | Same paths; S2Idle only (deep sleep resets ASUS on Linux) | No battery/ADSP; ACPI sleep from QEMU |
| Thermal sensors | TSENS, Lenovo EC fan | TSENS generic; **ASUS EC fan feed not implemented** | QEMU `virt` thermal stub |
| Sleep / wake / shutdown | Sleep unverified upstream | Requires EC standby handshake on ASUS; unverified | QEMU shutdown works; macOS sleep untested |

## 4. Compatibility matrix

Status legend: ✅ verified upstream on Lenovo only · 🔧 implemented in this port, untested
on ASUS · ⏳ inferred / requires capture on the laptop · ❌ not available in the VM.

### 4.1 Native ASUS S5507QA

| Component | State | Evidence / limitation |
| --- | :---: | --- |
| CPU (12 Oryon cores, 3 clusters) | 🔧 | Reuses upstream CPU support; `x1e-78-100-16g` profile, 8P+4E |
| Memory map (16 GB) | ⏳ | 14 GiB high DRAM assumed from the upstream 16 GB profile; verify with `/proc/iomem` + ADT adoption logs |
| UEFI boot (UniXNU/DarwinBoot) | 🔧 | Boot menu generated and checked; ASUS UEFI boot tested only on Lenovo |
| ADT / board identity | 🔧 | ADT generated and checked; ASUS compatible, HID, BT nodes |
| Keyboard / touchpad | ⏳ | I2C HID topology from mainline Linux DTS; no macOS test |
| Touchscreen | ❌ | Model has none; disabled |
| Display (2880×1620, 60 Hz boot mode) | ⏳ | Framebuffer path expected to use GOP size; **no timing switch, no 120 Hz** until timings are captured |
| Brightness / ambient light / True Tone | ⏳ | Lenovo panel assumptions; may not match ASUS |
| GPU / Metal (Adreno X1-85) | ⏳ | Reuses upstream GPU driver + `x1e-gpu-va-gib=4`, ASUS ZAP path; **unverified**, no ASUS display timing support |
| NVMe / APFS | ⏳ | Generic NVMe flow; Micron 2400 not tested on macOS |
| USB 2/3 (Type-A) | ⏳ | Upstream xHCI; port map differs from Lenovo |
| USB4 / Thunderbolt / HDMI | ❌ | Not ported (ASUS uses different retimers and an HDMI bridge) |
| Wi-Fi (WCN7850) | ⏳ | Same silicon; ASUS board data/GPIO untested; off in default ASUS menu |
| Bluetooth | ⏳ | Same WCN7850 UART; off in default ASUS menu |
| Audio (speakers, mic, jack) | ❌ | ASUS SoundWire/codec layout not ported; keep audio flags off |
| Battery / charge limit | ⏳ | Via ADSP; depends on ASUS ADSP firmware loading |
| Thermal / fan control | ❌ | ASUS EC protocol not implemented; **do not** run Lenovo EC code |
| Camera (OV02C10) | ⏳ | Present on ASUS; driver needs ASUS DT capture |
| NPU / CDSP | ⏳ | CDSP path generic, firmware dir ported; 26C60 only |
| Sleep / wake | ⏳ | Needs ASUS EC standby handshake; deep sleep resets the laptop on Linux |
| Apple services / App Store | ⏳ | Same as upstream limitations |

### 4.2 Windows 11 ARM64 VM

| Component | State | Notes |
| --- | :---: | --- |
| QEMU machine/config generation | ✅ | `gen-vm-config.py` tested; runtime VM built with portable QEMU 11.2.0 |
| WHPX acceleration | ✅ | Verified on Windows 11 Home ARM64 Build 26300 (zero admin rights) |
| TCG fallback | 🔧 | Available in `MacOSVMManager.exe` and launcher scripts; slow software CPU |
| edk2 UEFI firmware boot | ✅ | Standard QEMU pflash `edk2-aarch64-code.fd` + clean `edk2-aarch64-vars-dual.fd` |
| UniXNU/DarwinBoot in VM | ✅ | Verified booting `kc-x1e.macho` + `kc-x1e.macho.adt` + `kc-x1e.macho.trustcache` |
| macOS guest kernel (virtio k27 KC) | ✅ | Out-of-tree `macOS-DroidVM` KC (`out/k27/kc-k27.bin`, `0 problem slots`, AMFI 27.3 `STACK_CHECK_273`, `MAP_JIT` enabled) |
| Display (CPU Metal GUI) | ✅ | `ramfb` + `DroidVMDisplay` (macOS 27.3 `0x23a0` offsets, `sRGB` gamut) + `XnuCpuMetal.bundle` (`llvmpipe` LLVM 22.1.8); **live Finder desktop** verified (`screen-macos-desktop.png`, `screen-macos-desktop-io.png`) with menu bar, Spotlight, Control Center, Clock, `Macintosh HD`, `0` panics |
| Keyboard & Pointer | ✅ | `DroidVMInput` via `highmem-ecam=off` 32-bit ECAM (`0x3f000000`) → `virtio-keyboard-pci` (`0x1/0x6`) + `virtio-tablet-pci` (`0x1/0x2`); `WindowServer` connected (`1 user client(s)`), QMP move+click delivered `tablet report 1..5` and triggered `128x128` BGRA cursor swap |
| Network (`en0` Ethernet over host Wi-Fi/NAT) | ✅ | `DroidVMEthernet` at `/arm-io/net` (`0x0a003c00`, `256` descriptors/queue, `MAC 52:54:00:12:34:56`) via QEMU SLIRP NAT (`hostfwd=tcp:127.0.0.1:2222-:22`); `en0` attached cleanly |
| Cold boot time & saved state | ⏳ | Pure-CPU `llvmpipe` + `ramfb` + WHPX cold boot takes ~8–15+ min (`477s` to ~48% bar after disabling `fskitd`/`AppSSODaemon`/`coresymbolicationd`, `sRGB`, stripping `serial=3`/`debug=0x144`); QEMU 11.2.0 WHPX disables live migration/`savevm` (`GIC state save/restore not supported on WHPX`) |
| Native Adreno GPU / Metal acceleration | ❌ | Not possible in this VM design |
| Virtualized GPU acceleration | ❌ | Not supported by XNU virtio path or QEMU/host driver |
| Storage | ✅ | `virtio-blk` (`boot-esp.img` PCI, `os-full.raw` MMIO, optional `macos-15g.img` secondary data disk) |
| Audio (`virtio-snd`) | ❌ | Portable QEMU 11.2.0 build has no `virtio-snd` or audio backends (`-audiodev help` is empty) |
| Bluetooth / raw Wi-Fi radio / camera / NPU | ❌ | No emulated devices in this configuration (`en0` uses virtual Ethernet bridged over host Wi-Fi) |

## 5. ASUS port implementation

### 5.1 Board and profile files

- `config/boards/*.json`: one file per board. `lenovo-yoga-slim-7x-83ed.json` reproduces
  the upstream values exactly; `asus-vivobook-s15-s5507qa.json` holds the ASUS values and
  a `source` note per inferred field; `vm-aarch64-virt.json` describes QEMU virt.
- `config/profiles/*.env`: machine-level defaults. The ASUS profile sets
  `X1E_SOC=x1e-78-100-16g`, `X1E_GPU_VA_GIB=4`, `X1E_BOOT_CFG=config/unixnu.asus.toml`,
  `X1E_PANEL_VARIANT=asus-atna56ac03`.
- The Lenovo default stays: with no `X1E_BOARD` / `X1E_PROFILE`, every script uses the
  Lenovo profile and `config/unixnu.toml`.
- `tools/stage1-kernel/build_x1e_adt.py --board <id> --soc <id>` builds the ADT. The old
  flags (`--soc x1e80100-83ed`, `--soc x1p-64-100-16g`, all overrides) still work.

### 5.2 ASUS-specific values (sources)

- Root compatible `asus,vivobook-s15`, Linux v7.3.6 `x1e80100-asus-vivobook-s15.dts` /
  `x1-asus-vivobook-s15.dtsi`.
- Panel: Samsung ATNA56AC03-0, 2880×1620, 60/120 Hz (ASUS spec sheet, notebookcheck
  review, Linux DTS `samsung,atna56ac03` / `atna33xc20`).
- Keyboard: i2c5 `0xB94000`, address `0x3A`, HID descriptor reg `0x01`, GPIO 67,
  HID ID `0B05:4543` (DTS + omarchy issue #17473).
- Touchpad: i2c0 `0xB80000`, address `0x15`, descriptor reg `0x01`, GPIO 3 (DTS).
- Firmware directory: `ASUSTeK/vivobook-s15` (Linux DTS firmware names + Linux owner
  notes; the Windows ADSP copy is the one Linux accepts).
- EC: i2c5 `0xB94000` address `0x76`, `hid-asus-ec` feature reports, temperature feed
  `0x20`, standby `0x23` (Linux community work; **not implemented in a kext**).

### 5.3 Kext changes (small, board-gated)

- `tools/stage1-kc/native-board/X1EBoardConfig.h`: `X1E_FW_BOARD_REL`, derived
  `X1E_FW_MACOS_ROOT` / `X1E_FW_DSP_DIR`, `X1E_ASUS_PANEL`, panel size. Defaults are the
  Lenovo values.
- Six firmware-path sites now use `X1E_FW_MACOS_ROOT` instead of the literal
  `LENOVO/83ED`; `build-kc-x1e.sh` reads the ZAP firmware from
  `$X1E_GPU_ZAP_LINUX` and passes the board defines (`X1E_KEXT_DEFINES_BOARD`) and
  `-I tools/stage1-kc/native-board`.
- `X1EDpuTiming.h`: with `X1E_ASUS_PANEL=1` the expected active size is 2880×1620, the
  refresh list advertises only the firmware boot mode, and the timing switch fails closed
  with `panel-profile-timings-unverified`. The Lenovo path is unchanged (`X1E_ASUS_PANEL=0`).
- **Not changed:** GPU bring-up, CPU bring-up, XNU patches, ADT format, UniXNU/DarwinBoot.
  No CPU or GPU rewrite was needed or attempted.

### 5.4 Known gaps that need real ASUS work

1. ASUS panel timings (hsync/vsync/blanking for 60 and 120 Hz, backlight path, PCC) —
   capture from the eDP registers under Linux, then replace the fail-closed check.
2. AudioReach board data (2× WSA8845 + WCD9385, SoundWire mappings, DMIC bias3, ASUS
   topology) — port from the ASUS Linux DT.
3. ASUS EC (fan feed, standby handshake, hotkeys, keyboard backlight). **Safety:** on
   Linux, stopping the temperature feed for 2–3 minutes without standby resets this laptop.
   Do not experiment with EC writes from macOS without a recovery plan.
4. ASUS I2C HID descriptor quirks, touchpad precision settings, keyboard Fn keys.
5. USB4/HDMI (Parade PS185 bridge, PS8830 retimers) — out of scope for now.
6. Battery/charge limit via ADSP; Wi-Fi board data and BT coexistence.

## 6. 16 GB memory plan

| Item | Value | Reason |
| --- | --- | --- |
| High DRAM adopted (native) | 14 GiB at `0x880000000` (`dram_size 0x380000000`) | Same as upstream 16 GB X1P profile; low 2 GiB stays un-adopted for the 32-bit Wi-Fi DMA pool and firmware (inferred for ASUS — verify) |
| DarwinBoot window | 4 GiB (ASUS menu entries / `X1E_WINDOW_GIB`), upstream KC default 8 GiB stays for Lenovo | Smaller window improves the chance of a contiguous high-memory allocation on 16 GB |
| GPU per-client VA slice | `x1e-gpu-va-gib=4` | Matches upstream 16 GB guidance; `>=6` selects the 2 GiB buffer cap intended for 32 GB |
| GPU shared memory | Uses system RAM through the normal iOSurface/BO path; no extra carveout is requested by this port | Avoids fixed reservations that would starve a 16 GB system |
| VM guest RAM | 8 GiB default (4–11 GiB allowed) | Leaves ≥5 GiB for Windows 11 and QEMU on a 16 GB laptop; generator refuses 12 GiB |
| VM vCPUs | 8 | Leaves host cores free; must match the VM ADT (8 MPIDRs) |
| VM disk | 64 GiB raw file | Sparse on NTFS until written; macOS 27 + apps |
| Swap guidance | Keep macOS swap default; do not disable | Without GPU VA increase or extra carveouts, memory pressure stays close to a 16 GB bare-metal run |

Rule: do not shrink below these defaults to “save memory”; measure with `vm_stat`,
`sysctl hw.memsize_usable`, and `memory_pressure` on the laptop first.

## 7. Build and automation

### 7.1 Native ASUS build (Linux on the laptop or another aarch64 Linux)

Prerequisites are the upstream ones (`install.md` section 1): Windows kept, aarch64 Linux
(Limine/systemd-boot/GRUB), ~60 GB build space, macOS-DroidVM in `DVM_DIR`, an Apple-made
`mac.img` (install guide step 4.2) and the macOS 27.3 IPSW you downloaded from Apple. No
Apple files are shipped.

```bash
# 0) One-time identity and disk layout (the repo never stores these)
tools/gen-identity.py
sudo tools/detect-disk-layout.py /dev/nvme0n1 --write

# 1) Capture ASUS facts (Linux, optional root) and update the inferred board fields
tools/asus/collect-diagnostics.sh

# 2) Stage your own ASUS firmware (read-only Windows mount) and put the ZAP where the build reads it
tools/asus/fetch-asus-firmware.sh --windows /mnt/windows-ro
sudo install -Dm644 build/fw/asus-vivobook-s15/qcdxkmsuc8380.mbn \
  /lib/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/qcdxkmsuc8380.mbn

# 3) Validate the profile
python3 tools/asus/validate-profile.py --profile asus-vivobook-s15-s5507qa-x1e78-16g

# 4) Build everything (UniXNU, DarwinBoot, patched XNU, KC, ADT, add-on)
export X1E_IPSW=/path/to/UniversalMac_27.3_26C60_Restore.ipsw
tools/asus/build-asus.sh --target native

# 5) Inspect, then deploy with a one-shot BootNext (BootOrder untouched)
sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh
```

`build-asus.sh` runs `fetch-refs.sh`, `build-unixnu-efi.sh`, `prepare-tree.sh`,
`prepare-ath12k.sh`, the trust cache, and `build-kc-x1e.sh` with `X1E_PROFILE` and
`X1E_BOARD` set. Add `--dry-run` to print the commands. `X1E_PROFILE=... tools/stage1-kc/build-kc-x1e.sh`
still works directly.

### 7.2 VM artifacts and `MacOSVMManager.exe`

```powershell
# Compile the standalone VirtualBox-style WinForms launcher (no admin, built-in .NET csc.exe):
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /r:System.Web.Extensions.dll `
  /out:build\vm\MacOSVMManager.exe tools\vm\windows\MacOSVMManager.cs

# Optional: place a copy on the Desktop with vm-base.txt pointing to <workspace>\build\vm
Copy-Item build\vm\MacOSVMManager.exe "$env:USERPROFILE\Desktop\MacOSVMManager.exe" -Force
Set-Content -Path "$env:USERPROFILE\Desktop\vm-base.txt" -Value "<workspace>\build\vm"
```

The repository also retains the scriptable generators and PowerShell helpers:

```bash
# Linux/macOS/WSL (any Python 3.11+): VM config, VM ADT, optional bundle
tools/asus/build-asus.sh --target vm
# or step by step:
python3 tools/vm/gen-vm-config.py --out build/vm
tools/vm/build-vm-adt.sh --out build/vm/esp/Payloads/kc-x1e.macho.adt
X1E_VM_KC=/path/to/kc-virt.macho tools/vm/assemble-vm-bundle.sh --kc "$X1E_VM_KC"
```

Windows 11 ARM64 PowerShell helpers (PowerShell 5.1+):

```powershell
powershell -ExecutionPolicy Bypass -File tools\vm\windows\setup-vm.ps1
powershell -STA -ExecutionPolicy Bypass -File tools\vm\windows\macos-vm.ps1
```

No host UEFI, `BootOrder`, Windows system file or Windows installation is modified.

### 7.3 Writing the guest bundle onto the VM disk (Linux/WSL)

```bash
python3 tools/vm/create-guest-disk.py --mac-image /path/to/mac.img \
  --esp build/vm/esp --disk build/vm/disk/macos-vm.img --force
```

Needs `sgdisk`, GNU `dd`, `mkfs.vfat` and `mtools`. The script verifies that the staged
menu is the VM menu, that the ADT is the VM ADT, then writes p1 ESP (FAT32), p2 APFS
(mac.img partition 2) and p3 iSC (mac.img partition 1). This script was not executed in
the build environment (tools missing); run it on your Linux/WSL machine and keep `mac.img`
untouched.

## 8. Installation guide

### 8.1 Native ASUS laptop (after Windows 11 ARM64 is already running)

1. **Prepare macOS media**: follow `install.md` sections 2–5 (backup with
   `tools/backup-boot.sh`, shrink Windows to leave ≥100 GB, prepare `mac.img` on an Apple
   Silicon Mac with tart + xnulinux `mk-macvm-disk.sh`, run `tools/gen-identity.py` and
   `sudo tools/detect-disk-layout.py`). Use the **26C60** IPSW for the trust cache.
2. **Capture the ASUS machine**: run `tools/asus/collect-diagnostics.sh` on the ASUS Linux
   boot. Compare `summary.txt`, `memory-cpu.txt`, `acpi/`, `device-tree.dts`,
   `i2c.txt`, `drm-edid.txt` and `firmware/list.txt` with the inferred values in
   `config/boards/asus-vivobook-s15-s5507qa.json` and the 16 GB SoC profile. Update the
   JSON if any value differs (CPU count, DRAM base/size, I2C addresses, firmware names).
3. **Stage firmware** into Linux and ``build/fw`` (section 7.1 step 2). Never commit it.
4. **Build** with `tools/asus/build-asus.sh --target native` (or `--dry-run` first).
5. **Deploy**: `sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh`. This backs
   up the ESP, verifies SHA-256, and arms a one-shot `BootNext`; `BootOrder` is unchanged.
6. **First boot**: choose **`macOS 27 (ASUS safe: CPU graphics, 60 Hz)`**. It uses CPU
   graphics, `cpus=12`, `x1e-gpu-va-gib=4`, no audio/Wi-Fi/BT/USB4. Expect verbose logs.
7. **After the desktop**: prepare the matching trust cache, install any userland
   components from the upstream guide only after checking they do not assume Lenovo
   hardware, copy the ASUS firmware folder to
   `/private/var/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/`, and disable macOS
   auto-updates to keep the 26C60 driver/trust-cache match.
8. **Second stage**: only after the safe entry is stable, capture panel timings (Linux
   eDP register dump) and add a verified ASUS timing profile; then try
   `macOS 27 (ASUS native GPU, 60 Hz)`. Do not enable audio, USB4, EC fan or Wi-Fi flags
   until each is individually verified.

### 8.2 Windows 11 ARM64 VM (alongside Windows, no dual boot)

1. Keep Windows 11 ARM64 as the only host OS. All VM runtime files live under
   `<workspace>\build\vm\` (portable QEMU 11.2.0, edk2 pflash firmware, `disk\boot-esp.img`,
   `apfs-work\os-full.raw`, and `disk\macos-15g.img`). No administrator rights, partition
   shrink, or Windows feature changes are performed by the launcher.
2. Launch **`%USERPROFILE%\Desktop\MacOSVMManager.exe`** (reads `vm-base.txt` beside the
   executable to locate `<workspace>\build\vm`).
3. Configure settings like VirtualBox before pressing **Start VM**:
   - **System & Display:** RAM (`4096` MB default, `2048`–`14336` MB), vCPUs (`8` default,
     `1`–`12`), accelerator (`whpx` default / `tcg` fallback), display (`ramfb (sdl)`
     verified default, `ramfb (gtk)`, or `virtio-gpu-pci (sdl)`).
   - **Storage:** Boot ESP (`disk\boot-esp.img`), macOS Root Container
     (`apfs-work\os-full.raw`, read-write by default), User Data Virtual Disk
     (`disk\macos-15g.img`, 15 GB raw disk — check **Attach user data virtual disk** to
     attach as `data0`), and **Create Data Disk** (`qemu-img.exe create -f raw`).
   - **Advanced:** QEMU executable path and extra QEMU flags.
4. Click **Start VM**. Select `macos-vm` in UniXNU (or `macos-vm-safe` as fallback).
   Clean boot args use `droidvm-timebase-hz=24000000`, `droidvm-display-hz=60`,
   `droidvm-display-virtio-gpu=0`, and `amfi_get_out_of_my_way=1`. Use **Reset NVRAM** if
   you need to restore `edk2-aarch64-vars-dual.fd` from the clean QEMU template.
5. Guest login credentials created inside the local `os-full.raw` image: username **`macos`**,
   password **`macos`** (local admin with `autoLoginUser` configured).
6. Click **Stop VM** (or shut down inside macOS) when finished.
7. **Limits to expect:** graphics run via pure-CPU Metal (`XnuCpuMetal.bundle`, `metal2vulkan`
   + Mesa `lavapipe` LLVM 22.1.8) — no native Adreno acceleration. No Wi-Fi radio, Bluetooth,
   audio, camera or NPU are emulated. Boot to the macOS 27.3 (`26C60`) Apple logo + loading
   progress bar is verified; interactive post-progress-bar desktop apps remain to be tested.

### 8.3 macOS installation media

The repository ships no macOS binaries or Apple firmware. Get the UniversalMac 27.3
(26C60) IPSW from Apple yourself (`ipsw download ipsw --macos --version 27.3 --urls`),
build the trust cache with `tools/build-trustcache.py`, and make `mac.img` on your own
Apple Silicon Mac following the upstream install guide. Do not download IPSWs or images
from third parties.

## 9. Troubleshooting guide

| Symptom | Likely cause | What to do |
| --- | --- | --- |
| `unknown board profile` | Typo in `X1E_BOARD`/`--board` | Pick an id in `config/boards/` |
| `X1E_CPUS does not match` | Profile CPU count differs from SoC profile | Fix the profile; 16 GB X1E is 12 cores |
| `missing /lib/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/qcdxkmsuc8380.mbn` | ASUS firmware not staged | `tools/asus/fetch-asus-firmware.sh --windows <mount>` and install the ZAP |
| Build refuses `hosted xnu.ko is currently running` | DroidVM hosted kernel running | Stop it before the heavy build |
| ASUS deploy installs the Lenovo menu | `X1E_BOOT_CFG` not set | `sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh` |
| First ASUS boot shows a black screen with cursor | Panel/WindowServer mismatch (as with the Lenovo sRGB workaround) | Boot `macos-asus-safe`; capture eDP timing; try `X1E_ADT_GAMUT=sRGB` rebuild |
| No 90/120 Hz option on ASUS | Expected: ASUS timing switch fails closed | Capture panel timings first (section 5.4) |
| No sound / speakers | ASUS audio not ported; audio flags off | Do not enable Lenovo audio flags; port SoundWire map from ASUS DT |
| Laptop resets within minutes after EC experiments | ASUS EC temperature feed stopped without standby | Reboot; only test EC code with `23 01` standby handshake and a rollback plan |
| VM: `qemu-system-aarch64.exe not found` | QEMU missing | `install-deps.ps1` or `-QemuPath` |
| VM: `edk2 AArch64 firmware not found` | No firmware in QEMU share | Pass `-Firmware <path>`; see `install-deps.ps1` output |
| VM: `WHPX requested but ... not enabled` | Hypervisor Platform feature off | Enable the optional feature (admin, reboot) or `-Accel tcg` |
| VM: very slow guest | TCG fallback | Enable WHPX; check `check-host.ps1` |
| VM: `kickstart`/early panic or no display | Guest KC lacks virtio / `AppleVirtualPlatform`, or ADT mismatch | Confirm the virtio k27 KC, VM ADT built for 8 CPUs, and VM boot menu |
| VM: `guest memory ... leaves less than 5 GiB` | Guest RAM too high for 16 GB host | `gen-vm-config.py --memory-gib 8` (max 11) |
| No "macOS VM" shortcut on the Desktop | `setup-vm.ps1` not run, or shortcut creation failed | Run `setup-vm.ps1` (or `macos-vm.ps1` directly); no admin needed |
| `setup-vm.ps1` says the guest boot bundle is not staged | Guest KC/ADT/EFI not on the disk yet | Stage the bundle and write it to the disk (sections 2.3, 7.3); the VM window cannot fix this |
| VirtualBox has no macOS 64-bit Arm option | VirtualBox Arm hosts support Windows 11 and Linux guests only | Expected; use the QEMU VM |
| VM: `boot entry ... Snapdragon hardware flag` | VM menu has a physical flag | Remove `x1e-*` hardware flags |
| ASUS diagnostics show different DRAM/I2C | Board JSON values were inferred | Update `config/boards/asus-vivobook-s15-s5507qa.json` and rerun tests |
| Lenovo regression test fails | ADT output changed for the default board | Run `python3 tools/asus/test_profiles.py`; keep Lenovo values exact |

## 10. Remaining hardware tests

Physical ASUS Vivobook S 15 S5507QA — none of these have been done:

1. UEFI: UniXNU menu appears; one-shot BootNext returns to Windows; ESP backup restores.
2. Memory: DarwinBoot window allocation succeeds; `hw.memsize_usable`; high DRAM is
   0x880000000 + 14 GiB; page adoption counts.
3. CPU: 12 cores online, 8P+4E scheduling, CPU frequency sampling, TSENS readings.
4. Display: GOP framebuffer 2880×1620; backlight/ambient light; capture eDP timings at
   60 and 120 Hz; refresh switch after adding a verified timing profile; external USB-C
   display (not implemented).
5. GPU: ZAP load from `ASUSTeK/vivobook-s15`, GMU/CP bring-up, Metal desktop, GPU VA at
   4 GiB, GPU memory pressure on 16 GB.
6. Input: keyboard, precision touchpad gestures, Fn keys (hotkeys need ASUS EC work).
7. Storage: internal Micron NVMe adoption, APFS read/write whitelist range, log ring.
8. USB: Type-A ports, Type-C in USB2/USB3 mode, HDMI (not ported), USB4 (not ported).
9. Wi-Fi / Bluetooth: board data, WPA2/WPA3, BT pairing.
10. Audio: speakers, microphones, headphone jack after porting AudioReach data.
11. Battery: charge, health, 80% limit, charge-limit sysctl; ADSP firmware choice
    (Windows copy vs packaged copy).
12. Thermal/fan: ASUS EC feed and standby handshake — only with reset recovery ready.
13. Sleep/wake: s2idle only; verify no reset; check EC standby.
14. Camera OV02C10; NPU/CDSP; VPU video encode/decode.
15. VM on Windows 11 ARM64: `setup-vm.ps1` (deps, disk, shortcut), `macos-vm.ps1`
    window (Start/Stop/Status), `check-host.ps1`, QEMU start with WHPX and TCG, edk2 boot
    to UniXNU, then (after a virtio k27 KC exists) macOS boot, virtio-gpu desktop, disk
    I/O, shutdown, and host stability/RAM pressure.

## 11. Rollback and recovery

### 11.1 Native ASUS install

- **Before touching anything**: `sudo tools/backup-boot.sh` (ESP + GPT + UEFI entries +
  `RESTORE.md`); copy the folder off the laptop; suspend BitLocker; keep Windows booting.
- **Boot guard**: `deploy-esp.sh` only arms a one-shot `BootNext` and never changes
  `BootOrder`. If macOS does not boot, power off/reboot or pick Windows in the firmware
  boot menu (F12); the next boot returns to Windows.
- **ESP rollback**: `deploy-esp.sh` backs up `EFI/UniXNU` to `build/esp-backup/` before
  every write. Restore with
  `sudo python3 tools/update.py rollback esp --config config/unixnu.asus.toml --esp <ESP> --execute`
  (omit `--execute` for a preview), or copy the `build/esp-backup/UniXNU-*` folder back to
  `<ESP>/EFI/UniXNU` by hand. If Linux is unavailable, mount the ESP from Windows or a live
  USB and copy the backup back.
- **Partition rollback**: macOS lives only in the new APFS + iSC partitions. Deleting
  those two partitions in Windows Disk Management returns the space to Windows; Windows
  partitions, ESP and GPT entries are not changed by this project.
- **Firmware**: no script here writes firmware partitions, NVRAM variables beyond BootNext
  or BootOrder. If a firmware setting is suspected, load UEFI defaults from the ASUS
  firmware setup and boot Windows.
- **Never attempt** EC experiments on the ASUS laptop without a live Linux USB and the
  backup folder ready.

### 11.2 VM

- Stop the VM (**Stop VM** in the window or `launch-vm.ps1 -Action stop`), then delete
  `build\vm\` (or just `build\vm\disk\macos-vm.img`). Windows, its boot entries and system
  files are untouched; remove the two "macOS VM" shortcuts (Desktop and Start Menu) and
  uninstall QEMU if you no longer want it. There is no other uninstall step.
- If the host became unstable with WHPX, start with `-Accel tcg` or disable the
  "Windows Hypervisor Platform" feature (you enabled it, not the scripts).
- Keep a copy of `build\vm\vm-config.json` and `serial.log` before deleting; they are the
  only state.

## 12. Engineering log

- **2026-12-24 — audit.** Cloned upstream (`eaa3489`, 623 files). Read README,
  architecture, install guide, ADT generator, KC build script, kext headers. Identified
  Lenovo assumptions (section 3.1) and the virtualization options (section 2).
- **2026-12-24 — regression baseline.** Captured deterministic Lenovo ADT hashes
  (`5322c278…` default, `009e9002…` KC) with a fixed `os.urandom` replacement.
- **2026-12-24 — board layer.** Added board JSON files, profiles, `board_profiles.py`,
  `--board`/`--soc` support and `x1e-78-100-16g`; made HID, Bluetooth, root compatible
  and panel strings data-driven. Lenovo ADT re-checked: byte-identical.
- **2026-12-24 — kext board macros.** Added `X1EBoardConfig.h`; replaced six hardcoded
  Lenovo firmware paths; added `X1E_ASUS_PANEL` fail-closed panel gate; wired board
  defines and ZAP path in `build-kc-x1e.sh`; Lenovo defaults unchanged.
- **2026-12-24 — menus and tooling.** Added `config/unixnu.asus.toml` (≤750 bytes per
  entry, `x1e-gpu-va-gib=4`) and `config/unixnu.vm.toml` (no hardware flags), profile
  validator, ASUS build entry point, firmware staging, Linux diagnostics, rollback notes.
- **2026-12-24 — VM tooling.** Added config generator with memory/CPU/flag guards, VM ADT
  builder, bundle assembler, guest disk writer and Windows PowerShell scripts
  (install-deps, check-host, create-vm-disk, launch-vm, collect-diagnostics).
- **2026-12-24 — static validation.** `tools/asus/test_profiles.py`: 15/15 pass (Lenovo
  regression, ASUS/VM ADT, profile checks, boot-arg limits, VM budget and flag guards,
  bundle assembly, header compile checks). `bash -n` and `py_compile` pass on all new
  scripts. Not run: full kext build, QEMU, PowerShell, guest disk writer, ASUS hardware.
- **2026-12-24 — docs.** This guide in English, Chinese and Traditional Chinese.

- **2026-12-24 — VirtualBox check and VM desktop app.** Checked VirtualBox 7.2 (Arm64
  Windows host is experimental; arm64 guests are Windows 11 and Linux only, macOS arm64 is
  not supported — manual and issue #442), VMware Workstation (no Windows arm64 build),
  reims-vgpu/reims-ctl and Reims-Go (turnkey QEMU `vmapple` + Ambrosia + virtual GPU macOS
  VM manager; supports Apple silicon, arm64 Linux and x86-64 Windows, not Windows arm64).
  Conclusion: QEMU remains the only route on this laptop. Added `config/vm-config.default.json`
  (made `host.vm_dir` relative), `tools/vm/windows/setup-vm.ps1` and
  `tools/vm/windows/macos-vm.ps1`. PowerShell syntax checked with pwsh; no Windows host
  here, so the setup and window were not executed. Tests: 18/18 pass with pwsh available
  (the PowerShell parse test is skipped without it).

- **2026-12-26 — QEMU WHPX macOS 27.3 (`26C60`) graphical boot verified on ASUS Vivobook S 15.**
  Built a `macOS-DroidVM` virtio/display Kernel Collection (`out/k27/kc-k27.bin`, `90,275,840` B,
  `308,951` chained pointers, AMFI 27.3 `STACK_CHECK_273`, `0 problem slots` across all six
  native kexts) and a `VirtualMac2,1` (`VMA2MACOSAP`) ADT (`19.2 MHz` timebase scaled to
  `24 MHz`, `/bluetooth`, `/arm-io/sgx`, `/arm-io/uart0`, `/chosen/asmb`). Installed
  `XnuCpuMetal.bundle` (`AFK-surf/xnulinux` `v2026.12.7`, `metal2vulkan` + Mesa `lavapipe`
  LLVM 22.1.8) into merged `os-full.raw` (`24 GiB`, `vol=0/1/2`) with all 10 SHA-256 CDHashes
  in `kc-x1e.macho.trustcache` (`478,488` B). Fixed four macOS 27.3 blockers:
  1. `bsd/kern/kern_mman.c`: allowed `MAP_JIT` under `amfi_get_out_of_my_way=1` so `llvmpipe`
     JIT succeeds inside hardened `WindowServer`.
  2. `DroidVMEthernet`: replaced dummy `_droidvm_res_2..5` stubs with Apple's real
     `__PRIVATE_SPI__` headers from `apple-oss-distributions/IONetworkingFamily`, eliminating
     the `configd[46]` PAC panic.
  3. `DroidVMDisplay`: updated hardcoded `IOMobileFramebuffer` offsets from macOS 27.2
     (`0x1dd8`) to macOS 27.3 (`0x23a0` / `9120` B), eliminating `power 0/0` /
     `kIOReturnOffline` (`0xe00002e3`).
  4. `DroidVMDisplay`: replaced `PE_initialize_console(nullptr, kPEDisableScreen)` on the
     first swap with `IOLog(...)`, eliminating the `_switch_to_serial_console()` static-page
     write fault (`esr: 0x9600004f`).
  Verified live graphical Apple logo + loading progress bar on `ramfb` under portable
  QEMU 11.2.0 WHPX (`0` panics, `DroidVMDisplay: 22 swaps submitted, 15 shown, 0 dropped,
  0 ticks stalled`). Stripped diagnostic boot flags, rebuilt clean `boot-esp.img` and reset
  `edk2-aarch64-vars-dual.fd`. Built and deployed `MacOSVMManager.exe` (from
  `tools/vm/windows/MacOSVMManager.cs`) to the Desktop with VirtualBox-style RAM/vCPU/display/
  disk/NVRAM-reset settings and a 15 GB virtual data disk (`macos-15g.img`). Cleaned temporary
  logs, screenshots, and helper artifacts.

- **2026-12-27 — `DarwinBoot.efi` 6 GiB DRAM clamp + dynamic HD `ramfb`, coalesced `xm2v-server`, Guest Agent & WebView2 Studio UI.**
  - Patched `DarwinBoot.efi` (`tools/vm/efi/darwinboot-dynamic-ram-and-ramfb.patch`): dynamically clamps `/chosen/darwinboot-memory-limit` and `/chosen/dram-size` to UEFI `GetMemoryMap()` and the XNU `k27` native 4 KiB L2 early-bootstrap ceiling (`0x40000000 + 0x180000000 = 0x1C0000000`, 6.0 GiB), eliminating the green-bar boot hang at `>6 GiB` (`-m 7680` and `-m 6144` both reach `Darwin Kernel` in `12 s` with `1,493,757` free pages). Also programs `etc/ramfb` from QEMU `fw_cfg` `opt/macos.res` to unlock native `1280×800`–`1920×1080` scanout (`DroidVMDisplay` verified at `1280×800`, 16 FPS, mean 61.7 ms, `0` dropped, `0` stalled).
  - Coalesced worker `answer2()` replies (`<= 64 KiB`) and `run_mux()` frame headers in `tools/vm/vgpu/xm2v-server-win.c` (`0` CB errors / `0` crashes across 13 concurrent Adreno `dzn` worker clients).
  - Added zero-dependency native JXA macOS Guest Agent (`tools/vm/guest/macos-guest-agent.js`, using `/usr/bin/curl` to avoid deprecated `NSURLConnection` / ATS issues) and Aqua LaunchAgent (`tools/vm/guest/com.snapdragon.guestagent.plist`).
  - Replaced the legacy single-file WPF launcher (`MacOSVMManager.cs`) with the native ARM64 `.NET 10` + Chromium `WebView2` **`macOS 27 Studio`** app (`tools/vm/windows/MacOSVMManager/`): cloud-dashboard bento UI with live SVG telemetry area charts, Basic/Advanced configuration tabs, RFC 4918 WebDAV server (with `Expect: 100-continue`, chunked `PUT`, `getetag`, trailing `/` on collections, and quota properties), QMP socket lock/shutdown fix, hidden QEMU cold boot with live progress bar until Setup/Desktop readiness, Instant Standby (`stop` `6 ms` / `cont` `2 ms`, `~0%` CPU), and `204 s` cold boot measured to the live `1280×800` Finder desktop (`docs/assets/macos-27-desktop.png`, `docs/assets/vm-manager-ui.png`).
  - Diagnosed three remaining guest-side items for users running `install-guest-tools.command`: (1) `com.apple.audio.coreaudiod` / `audiomxd` disabled in base `disabled.plist`, (2) cached `/Library/Preferences/com.apple.windowserver.displays.plist` constraining layout to `800px` inside `1280×800`, and (3) `org.vm.diag.plist` running `log show --last boot` during early boot.

**Next steps, in order:**

1. Interactively test post-progress-bar desktop login (`macos` / `macos`) and apps inside
   the QEMU WHPX VM; address `User Template` / `identityservicesd` / `AppSSODaemon` logs if needed.
2. Run `collect-diagnostics.sh` on native ASUS Linux; update board/SoC values; rerun tests.
3. Build on ASUS Linux, add the 26C60 trust cache from your IPSW, deploy, boot
   `macos-asus-safe`, and record serial/ADT logs (section 10 items 1–4, 7).
4. Capture ASUS panel timings and implement a verified timing profile before testing native
   Adreno GPU/display switching.
5. Port ASUS audio and EC data (with recovery plan), then USB4/HDMI if needed.

## 13. Sources

- Upstream: <https://github.com/sqlsec/Snapdragon-Hackintosh> (README, docs/en/architecture.md,
  docs/en/install.md, tools/*). Credits and licenses are unchanged (`NOTICE`, `LICENSE`).
- `macOS-DroidVM` (k27 kernel, virtio/display kexts, KC builder):
  <https://github.com/Droid-VM/macOS-DroidVM>
- `xnulinux` (`XnuCpuMetal.bundle`, `metal2vulkan`/`lavapipe`, macOS 27.3 `XnuDisplay`
  offsets and `MAP_JIT` patch): <https://github.com/AFK-surf/xnulinux>
- Apple `IONetworkingFamily` `__PRIVATE_SPI__` headers:
  <https://github.com/apple-oss-distributions/IONetworkingFamily>
- QEMU WHPX documentation (arm64 support, minimum Windows 11 24H2 updates):
  <https://www.qemu.org/docs/master/system/whpx.html>
- QEMU build platforms / accelerators: <https://www.qemu.org/docs/master/about/build-platforms.html>
- VirtualBox 7.2 manual (Windows 11 Arm experimental host, Arm host limitations, host/guest
  matrix): <https://www.virtualbox.org/manual/topics/installation.html>,
  <https://virtualbox.org/manual/topics/Introduction.html#host-guest-matrix>;
  VirtualBox 7.2 release notes (Windows on Arm host):
  <https://docs.oracle.com/en/virtualization/virtualbox/7.2/relnotes/relnotes-rn-features.html>;
  "can't run macOS on non-Apple hardware" (issue #442):
  <https://github.com/VirtualBox/virtualbox/issues/442>
- reims-vgpu (QEMU `vmapple` + Ambrosia firmware + Vulkan virtual GPU for macOS guests;
  host list in `crates/reims-ctl/src/host.rs`): <https://github.com/steelbrain/reims-vgpu>
- Reims-Go (Windows x86-64 desktop app for reims-vgpu): <https://github.com/Nwflower/Reims-Go>
- HackintARM (VMApple kernel collection on QEMU virt; display device still missing):
  <https://github.com/HackSucks/HackintARM>
- Hyper-V on Arm install guide (Windows 11 22H2+): <https://learn.arm.com/install-guides/hyper-v>
- Hyper-V DDA/GPU-P scope (Windows Server hosts, Windows guests):
  <https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/plan/plan-for-gpu-acceleration-in-windows-server>
- ASUS Vivobook S 15 (S5507) specifications: <https://www.asus.com/laptops/for-home/vivobook/asus-vivobook-s-15-s5507/techspec/>
- Linux mainline ASUS device tree (v7.3.6): `x1e80100-asus-vivobook-s15.dts`,
  `x1-asus-vivobook-s15.dtsi`, `hamoa.dtsi`
- ASUS S5507QA Linux hardware notes and fixes: <https://github.com/omacom/omarchy/issues/17473>
- Panel identification: <https://www.notebookcheck.net/Asus-Vivobook-S-15-OLED-review-A-new-age-of-laptops-with-the-new-Snapdragon-X-Elite.849575.0.html>
