<p align="center">
  <img src="docs/assets/elite-circuit.webp" alt="Snapdragon X Elite" width="100%">
</p>

<h1 align="center">Snapdragon Hackintosh · macOS 27 Studio</h1>

<p align="center">
  <b>macOS 27.3 (26C60) on Snapdragon X Elite — both as a standalone Windows 11 ARM64 VM (QEMU WHPX + Adreno X1-85 vGPU) and bare-metal UEFI port</b>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Host-Windows%2011%20ARM64-0078D4?style=flat-square&logo=windows" alt="Windows 11 ARM64">
  <img src="https://img.shields.io/badge/SoC-Snapdragon%20X%20Elite-E31937?style=flat-square&logo=qualcomm" alt="Snapdragon X Elite">
  <img src="https://img.shields.io/badge/Guest-macOS%2027.3%20(26C60)-111827?style=flat-square&logo=apple" alt="macOS 27.3">
  <img src="https://img.shields.io/badge/Hypervisor-QEMU%2011.2%20WHPX-FF6600?style=flat-square" alt="QEMU WHPX">
  <img src="https://img.shields.io/badge/UI-.NET%2010%20%2B%20WebView2-1D63ED?style=flat-square" alt="WebView2 Studio">
  <img src="https://img.shields.io/badge/License-MIT-16A34A?style=flat-square" alt="MIT License">
</p>

<p align="center">
  <b>English</b> · <a href="README.zh-CN.md">简体中文</a> · <a href="README.zh-TW.md">繁體中文</a>
</p>

<p align="center">
  <a href="#screenshots--live-evidence">Screenshots</a> ·
  <a href="#legal-disclaimer--non-affiliation">Legal Disclaimer</a> ·
  <a href="#features">Features</a> ·
  <a href="#prerequisites">Prerequisites</a> ·
  <a href="#quick-start-windows-11-arm64-vm">Quick Start</a> ·
  <a href="#measured-performance--known-limitations">Performance</a> ·
  <a href="#contributing">Contributing</a> ·
  <a href="docs/en/asus-s5507qa-vm.md">ASUS S5507QA &amp; VM Guide</a>
</p>

---

> [!CAUTION]
> **Legal Disclaimer:** This is an independent, non-profit, experimental open-source project provided **"AS IS"**, without warranty of any kind. It does **NOT** distribute, host, link to, or contain any Apple IPSW files, macOS system images, kernelcaches, kexts, trustcaches, or proprietary Qualcomm, ASUS, or Lenovo firmware/binaries. Users are solely responsible for supplying their own legally obtained macOS firmware and complying with Apple's Software License Agreement (SLA/EULA) and all applicable local laws. No affiliation with, sponsorship by, or endorsement from Apple Inc., Qualcomm Incorporated, Parallels/Alludo, ASUSTeK, or Lenovo is implied. Read the full [Legal Disclaimer & Non-Affiliation](#legal-disclaimer--non-affiliation) section before use.

## Overview

This repository extends [`sqlsec/Snapdragon-Hackintosh`](https://github.com/sqlsec/Snapdragon-Hackintosh) with:

1. **A standalone Windows 11 ARM64 VM Manager (`macOS 27 Studio`)** — a native ARM64 `.NET 10` + Chromium `WebView2` desktop app driving **QEMU 11.2.0 WHPX** with **Adreno X1-85 hardware vGPU** (`xm2v-server` over `dzn` Vulkan-on-D3D12), **dynamic HD `ramfb` resolution** (`DarwinBoot.efi`), **Instant Standby (`<1s` resume at `0%` CPU)**, built-in **RFC 4918 WebDAV Finder sharing**, **bidirectional text + PNG clipboard**, **Coherence app launching & Start Menu pinning**, and **hidden cold-boot startup** that reveals macOS only once the Setup screen or Desktop is ready.
2. **An ASUS Vivobook S 15 (`S5507QA`) bare-metal board port** — board profile (`config/boards/asus-vivobook-s15-s5507qa.json`), 16 GB SoC profile (`x1e-78-100-16g`), data-driven ADT generator, firmware staging helpers, and validation suite (`18/18` passing). Lenovo Yoga Slim 7x upstream default output remains byte-identical.

## Screenshots & Live Evidence

### macOS 27 Studio — VM Manager Control Center (Windows 11 ARM64)

Native ARM64 `.NET 10` + Chromium `WebView2` dashboard featuring live SVG telemetry curves, crimson/emerald/amber resource bars, subsystem health checks, Basic/Advanced VM configuration tabs, hidden cold-boot progress bar, Instant Standby, Apps & Coherence, and WebDAV Guest Tools.

<p align="center">
  <img src="docs/assets/vm-manager-ui.png" alt="macOS 27 Studio VM Manager UI" width="100%">
</p>

### macOS 27.3 (`26C60`) Running Live Inside QEMU WHPX (1280×800)

Captured directly from QEMU `screendump` on an **ASUS Vivobook S 15 (`S5507QA`, Snapdragon X Elite X1E-78-100, 16 GB RAM, Windows 11 Home ARM64 Build 26300)** running **macOS 27.3 (`26C60`)** with Adreno X1-85 `dzn` vGPU bridge (`xm2v-server`), VirtIO-SND audio, `en0` Ethernet, and live Liquid Glass `Spotlight Search`.

<p align="center">
  <img src="docs/assets/macos-27-desktop.png" alt="Live macOS 27.3 desktop running inside QEMU WHPX VM" width="100%">
</p>

## Features

| Capability | Implementation | Status |
| --- | --- | :---: |
| **Native ARM64 Studio UI** | `.NET 10` WinForms + Chromium `WebView2` (`tools/vm/windows/MacOSVMManager/`), Light/Dark mode, single-file binary | ✅ |
| **Hidden Cold-Boot Progress** | Keeps QEMU hidden during UEFI/XNU boot; displays animated progress bar & stage pills until Setup screen or Desktop is ready | ✅ |
| **Instant Standby (`<1s` Resume)** | Closing window suspends via QMP `stop` (`~0%` CPU) and hides QEMU to system tray; reopening resumes via QMP `cont` | ✅ |
| **Dynamic HD `ramfb` Display** | `DarwinBoot.efi` programs `etc/ramfb` from `fw_cfg` `opt/macos.res` (`1280×800` default, up to `1920×1080`) | ✅ |
| **6 GiB Safe DRAM Clamping** | `DarwinBoot.efi` clamps to UEFI memory map & XNU `k27` 6 GiB early-bootstrap ceiling (fixes >6 GiB green-bar hang) | ✅ |
| **Adreno X1-85 Hardware vGPU** | `tools/vm/vgpu/xm2v-server-win.c` coalesced replies + `dzn` Vulkan-on-D3D12 over `virtconsole` (`:7001`) | ✅ |
| **Native Finder Shared Folder** | Built-in RFC 4918 WebDAV server (`/dav`, chunked `PUT`, `100-continue`, quotas, `PROPFIND`, `LOCK`) + drag & drop | ✅ |
| **Zero-Config Guest Agent** | Native JXA script (`tools/vm/guest/macos-guest-agent.js`) — no Python/Xcode CLT popup required | ✅ |
| **Bidirectional Clipboard** | Echo-loop-safe **Text + PNG image** sync between Windows host and macOS `NSPasteboard` | ✅ |
| **Coherence Apps & Pinning** | Live app discovery, one-click app launching, Open URL in Safari, Desktop & Windows Start Menu `.lnk` pinning | ✅ |
| **Audio & Networking** | `VirtIO-SND` (`dsound` backend, `DroidVMAudio`) + `VirtIO-Net` SLIRP NAT (`en0` + SSH `hostfwd :2222`) | ✅ |
| **One-Click Device Tuning** | **Max Out**, **Balanced**, and **Battery Saver** presets + configurable RAM, vCPU, resolution, and virtual data disks | ✅ |
| **Wipe & Setup Assistant** | Clean backup snapshot restore + NVRAM reset + Setup Assistant reset trigger | ✅ |
| **Physical ASUS S5507QA Boot** | Board profile, 16 GB SoC profile, macros & ADT generator implemented (`18/18` static tests; hardware boot pending) | ⏳ |

## Architecture & Boot Chain

### Windows 11 ARM64 VM

```text
Desktop Shortcut / MacOSVMManager.exe (.NET 10 + WebView2, single-file win-arm64)
 ├── HTTP / RFC 4918 WebDAV / Guest Agent Hub (127.0.0.1:8787  <->  guest 10.0.2.2:8787)
 ├── xm2v-server.exe (127.0.0.1:7001)  ──►  Mesa dzn (Vulkan-on-D3D12)  ──►  Adreno X1-85
 └── qemu-system-aarch64.exe (WHPX, -M virt,gic-version=3,highmem-ecam=off, QMP :4444)
      ├── EDK2 AArch64 Firmware  ──►  UniXNU  ──►  DarwinBoot.efi (opt/macos.res + 6 GiB clamp)
      └── XNU 12377 (k27) + VirtualMac2,1 ADT + native VirtIO kexts
           ├── DroidVMDisplay (dynamic 1280×800 ramfb scanout)
           ├── XnuCpuMetal / XnuDrm GPU bridge (xm2v-remote=1)
           ├── DroidVMInput (virtio-keyboard-pci + virtio-tablet-pci)
           ├── DroidVMEthernet (SLIRP NAT en0) + DroidVMAudio (dsound)
           └── macos-guest-agent.js (Aqua LaunchAgent: WebDAV, Clipboard, Coherence)
```

### Bare-Metal Snapdragon X Elite (Upstream Lenovo Yoga Slim 7x)

```text
Stock Insyde UEFI → UniXNU boot menu → DarwinBoot → XNU (EL1, Gunyah at EL2) + native drivers
```

## Prerequisites

### For the Windows 11 ARM64 VM

| Component | Requirement |
| --- | --- |
| **Host Hardware** | Snapdragon X Elite / X Plus laptop (tested on ASUS Vivobook S 15 `S5507QA`, 12 cores, 16 GB RAM, Adreno X1-85) |
| **Operating System** | Windows 11 ARM64 (24H2 / Build 26300+) with **Windows Hypervisor Platform** enabled |
| **Storage** | ~45 GB free disk space (for your guest disk image, optional 15 GB data disk, and clean backup) |
| **.NET Runtime** | [.NET 10 Desktop Runtime (ARM64)](https://dotnet.microsoft.com/) (SDK 10/11 if building from source) |
| **WebView2 Runtime** | Microsoft Edge WebView2 Runtime (preinstalled on Windows 11) |
| **QEMU & Tools** | Portable ARM64 QEMU 11.2+ with WHPX, EDK2 AArch64 firmware, and C compiler (if rebuilding `xm2v-server.exe`) |
| **macOS Firmware** | A **legally obtained** macOS 27.3 (`26C60`) IPSW supplied by you (not included in this repository) |

> [!TIP]
> You also need WSL2 (aarch64 or x86-64 with cross-toolchain) only when rebuilding `DarwinBoot.efi`, the XNU `k27` Kernel Collection, or restoring an IPSW into a raw APFS disk image. Everyday VM launches use only the native Windows `MacOSVMManager.exe` binary.

## Quick Start (Windows 11 ARM64 VM)

### 1. Build `MacOSVMManager.exe` (Studio Control Center)

```powershell
git clone https://github.com/adamikoo/snapdragon-hackintosh-asus-vm.git
cd snapdragon-hackintosh-asus-vm

dotnet publish tools\vm\windows\MacOSVMManager\MacOSVMManager.csproj `
  -c Release -r win-arm64 --no-self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o build\vm\manager-pub

Copy-Item -Force build\vm\manager-pub\MacOSVMManager.exe build\vm\MacOSVMManager.exe
```

If deploying a shortcut or standalone copy on your Desktop, place a one-line `vm-base.txt` next to `MacOSVMManager.exe` containing the absolute path to your `build\vm` directory (where `qemu\`, `disk\boot-esp.img`, `apfs-work\os-full.raw`, and `xm2v-server.exe` live).

### 2. Prepare Your VM Bundle (Out-of-Tree)

Follow [docs/en/asus-s5507qa-vm.md](docs/en/asus-s5507qa-vm.md) to:
1. Supply your own legally obtained macOS 27.3 (`26C60`) IPSW.
2. Build the `k27` Kernel Collection and `os-full.raw` disk image using [`macOS-DroidVM`](https://github.com/Droid-VM/macOS-DroidVM).
3. Apply [`tools/vm/efi/darwinboot-dynamic-ram-and-ramfb.patch`](tools/vm/efi/darwinboot-dynamic-ram-and-ramfb.patch) to enable safe 6 GiB RAM clamping and dynamic HD `ramfb` (`opt/macos.res`).
4. Build `xm2v-server.exe` from [`tools/vm/vgpu/xm2v-server-win.c`](tools/vm/vgpu/xm2v-server-win.c).
5. Run the static validation suite:

```powershell
python tools\asus\test_profiles.py
```

### 3. Launch & Everyday Usage

1. Open **`MacOSVMManager.exe`** (or your Desktop shortcut).
2. Click **Max Out** (or customize CPU, RAM up to **6.0 GB**, resolution, and data disk size under **Configure → Basic / Advanced**).
3. Click **Start macOS**.
   - **First cold launch (~3.4 min measured):** The raw QEMU window stays **hidden** while `macOS 27 Studio` shows an animated progress bar and stage indicators (`UEFI & HD` → `XNU Kernel` → `Adreno vGPU` → `Setup / Desktop`). Once macOS finishes starting (or you click *Show raw display*), the macOS window opens automatically.
   - **Every launch after that (`<1s` Instant Standby):** Closing the Manager window puts macOS into **Instant Standby (`0%` CPU)** instead of shutting it down. Reopening the shortcut, double-clicking the tray icon, or clicking any pinned macOS app shortcut resumes instantly.
4. **Install Guest Tools** (inside macOS, for WebDAV Finder sharing, clipboard sync, and Coherence app discovery):
   - In Studio, open **Sharing → Generate Guest Tools**.
   - Inside macOS Safari or Terminal, fetch and run `http://10.0.2.2:8787/install-guest-tools.command`.
   - Zero Python / Xcode Command Line Tools prompts — the agent runs natively via `/usr/bin/osascript -l JavaScript`.
5. **Reset to Setup Assistant:** Use **Wipe & Setup** in Studio to reset NVRAM and return macOS to the out-of-box Setup Assistant (pair with **Create Clean Backup** first).

## Measured Performance & Known Limitations

All VM metrics below were measured honestly on an **ASUS Vivobook S 15 (`S5507QA`, Snapdragon X Elite X1E-78-100, 12 cores, 16 GB RAM, Windows 11 Home ARM64 Build 26300)** with `6144 MB` RAM, `8 vCPU`, `1280×800` `ramfb`, and coalesced `xm2v-server` (`dzn` over Adreno X1-85):

| Metric | Measured Value | Notes |
| --- | ---: | --- |
| UEFI → XNU `Darwin Kernel` | **12 s** | `1,493,757` free pages (`~6.0 GiB` usable guest RAM) |
| First Cold Boot → Finder Desktop | **204 s (~3.4 min)** | Measured without `serial=3`; previous boot was 311 s |
| Instant Standby **Suspend** (`stop`) | **6 ms** | Freezes vCPUs at ~0% host CPU and hides QEMU window |
| Instant Standby **Resume** (`cont`) | **2 ms** | Restores live macOS state instantly (`<1s` end-to-end UX) |
| Display Scanout (`DroidVMDisplay`) | **1280×800 · ~16 FPS** | Mean frame 61.7 ms, 0 dropped, 0 stalled (diagnostic boot) |
| Adreno X1-85 vGPU (`dzn`) | **0 CB errors / 0 crashes** | Verified across 13 concurrent `xm2v-server` worker clients |
| Static Profile & Config Tests | **18 / 18 passed** | `python tools/asus/test_profiles.py` |

**Honest limitations:**
- **6.0 GiB guest RAM ceiling (`XNU k27`):** Native 4 KiB early bootstrap in `xnu-12377` allocates L2 tables for up to 6 GiB DRAM (`0x40000000..0x1C0000000`). Allocating `>6144 MB` hangs after `DarwinEnter` on the green bar; `DarwinBoot.efi` and `MacOSVMManager` now hard-clamp to `6144 MB` automatically.
- **WHPX ARM64 cold-boot overhead:** First cold boot takes ~3 minutes under Windows WHPX (vs. Instant Standby `<1s` for every subsequent open). Disk snapshots (`savevm`) are unavailable because WHPX ARM64 lacks GICv3 `GlobalInterruptState` (`0xC035000E`).
- **Wireless / Bluetooth:** The VM exposes Ethernet (`en0` via QEMU SLIRP NAT). Physical WCN7850 Wi-Fi/Bluetooth passthrough is not available inside QEMU `virt`.
- **ASUS S5507QA bare-metal boot:** Statically validated only — not yet booted on physical ASUS hardware.

### Upstream Bare-Metal Benchmarks (Lenovo Yoga Slim 7x, 32 GB)

| Test | macOS 27.3 (bare-metal) | Windows 11 (same machine) | Ratio |
| --- | ---: | ---: | ---: |
| CPU single-core (Geekbench 7) | **2,219** | 2,119 | +4.7% |
| CPU multi-core (Geekbench 7) | **16,025** | 14,967 | +7.1% |
| GPU Metal (pure GPU / NPU-assisted) | **20,999 / 22,418** | — | ≈1.3× Win11 GPU |
| GPU OpenCL (pure GPU) | **15,984** | 15,910 | 100.5% |

See [docs/en/benchmarks.md](docs/en/benchmarks.md) for methodology and optimization history.

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| Boot hangs on green bar at boot option 1 | Guest RAM `> 6144 MB` exceeded XNU `k27` bootstrap L2 ceiling | Update `DarwinBoot.efi` with [`darwinboot-dynamic-ram-and-ramfb.patch`](tools/vm/efi/darwinboot-dynamic-ram-and-ramfb.patch) and keep RAM ≤ `6144 MB` |
| Desktop layout appears `800px` wide inside `1280×800` | Cached `/Library/Preferences/com.apple.windowserver.displays.plist` from earlier `800×600` boot | Run `install-guest-tools.command` (or delete that plist) and reboot once |
| `MacOSVMManager.exe` doesn't open on double-click | Missing .NET 10 Desktop Runtime (ARM64) or stale hidden tray instance | Install .NET 10 Desktop Runtime ARM64; check tray icon or `%LOCALAPPDATA%\SnapdragonMacOSVMStudio\crash.log` |
| No audio in macOS guest | `com.apple.audio.coreaudiod` / `audiomxd` disabled in `disabled.plist` | Re-enable both services via `sudo launchctl enable system/...` and bootstrap |
| Finder WebDAV folder empty or won't mount | Studio bridge not running or port conflict | Check **Sharing** tab for active port (`:8787`), then click **Remount in Finder** |

## Repository Layout

| Path | Contents |
| --- | --- |
| [`tools/vm/windows/MacOSVMManager/`](tools/vm/windows/MacOSVMManager/) | Native ARM64 `.NET 10` + `WebView2` Control Center (`VmBackend.cs`, `Program.cs`, `ui/index.html`) |
| [`tools/vm/efi/`](tools/vm/efi/) | `DarwinBoot.efi` dynamic RAM clamping (6 GiB cap) & `fw_cfg` HD `ramfb` patch |
| [`tools/vm/guest/`](tools/vm/guest/) | Zero-dependency native JXA macOS Guest Agent (`macos-guest-agent.js`) & LaunchAgent plist |
| [`tools/vm/vgpu/`](tools/vm/vgpu/) | Coalesced Windows Adreno X1-85 `dzn` vGPU server (`xm2v-server-win.c`) |
| [`tools/asus/`](tools/asus/) | ASUS S5507QA board builder, validator, firmware staging, diagnostics & `test_profiles.py` |
| [`config/`](config/) | Lenovo, ASUS, and VM board profiles + `unixnu.*.toml` boot menus |
| [`patches/`](patches/) | XNU, EFI, and driver patches for bare-metal Snapdragon X Elite |
| [`docs/en/asus-s5507qa-vm.md`](docs/en/asus-s5507qa-vm.md) | Detailed ASUS port & Windows 11 ARM64 VM guide + engineering log |
| [`docs/en/install.md`](docs/en/install.md) · [`architecture.md`](docs/en/architecture.md) · [`bringup-pitfalls.md`](docs/en/bringup-pitfalls.md) | Upstream bare-metal Lenovo Yoga Slim 7x guides |

## Contributing

Contributions are welcome! Please read [CONTRIBUTING.en.md](CONTRIBUTING.en.md) before opening a PR.

**Before submitting a pull request:**
- **Never commit** Apple IPSWs/binaries, vendor firmware, `build/`, `config/machine.env`, `.exe`/`.dll`/`.raw`/`.img`/`.fd` binaries, serial numbers, SSH keys, or personal paths (`C:\Users\...`).
- Keep Lenovo Yoga Slim 7x default ADT output byte-identical.
- Run the static test suite and include output in your PR description:
  ```powershell
  python tools\asus\test_profiles.py
  ```
- For performance or kernel PRs, include honest before/after benchmark numbers.

## Legal Disclaimer & Non-Affiliation

1. **Educational & Research Purpose:** This repository provides source code, build scripts, patches, and documentation solely for interoperability research, virtualization study, and educational experimentation.
2. **No Proprietary Material Distributed:** No Apple macOS operating system images (IPSWs), kernelcaches, binaries, kexts, trustcaches, icons/trademarks (beyond minimal UI vector iconography for OS identification), or Qualcomm, ASUSTeK, or Lenovo proprietary firmware are stored in or distributed by this repository.
3. **Bring Your Own License:** Users must obtain macOS software exclusively through official, lawful channels and are solely responsible for reviewing and complying with Apple's macOS Software License Agreement (EULA), copyright statutes, and all applicable local laws in their jurisdiction.
4. **No Warranty / Limitation of Liability:** All code, scripts, and instructions are provided **"AS IS"** without express or implied warranties of merchantability, fitness for a particular purpose, or non-infringement. Use of experimental bootloaders, kernel patches, or hypervisor tooling may cause data loss or system instability; back up all data before use. The authors and contributors assume no liability for any direct, indirect, incidental, or consequential damages arising from use of this project.
5. **Trademarks & Non-Affiliation:** *Apple*, *macOS*, *Finder*, *Safari*, and *Spotlight* are trademarks of Apple Inc. *Snapdragon* and *Adreno* are trademarks of Qualcomm Incorporated. *Parallels* is a trademark of Alludo/Corel. *Vivobook* is a trademark of ASUSTeK Computer Inc. *Yoga* is a trademark of Lenovo. *Windows* is a trademark of Microsoft Corporation. This independent community project is **not affiliated with, sponsored by, endorsed by, or maintained by** any of those companies.

## Credits

This project builds on the work of the open-source community (alphabetical): [`sqlsec/Snapdragon-Hackintosh`](https://github.com/sqlsec/Snapdragon-Hackintosh) (upstream bare-metal X1E port), [`AFK-surf/xnulinux`](https://github.com/AFK-surf/xnulinux), [`Droid-VM/macOS-DroidVM`](https://github.com/Droid-VM/macOS-DroidVM), [Apple OSS XNU](https://github.com/apple-oss-distributions/xnu), [Mesa](https://gitlab.freedesktop.org/mesa/mesa), [QEMU](https://www.qemu.org/), [Snapintosh](https://github.com/Snapintosh), [UniXNU](https://github.com/UniXNU), `CyberK1911`, `lenzhang`, `mccding`, and `yzddmr6`. See [NOTICE](NOTICE) for full third-party attribution.

## License

Original code in this repository is released under the [MIT License](LICENSE). Third-party code and patches retain their respective licenses (MIT / BSD / APSL / GPL) as noted in [NOTICE](NOTICE) and individual file headers.
