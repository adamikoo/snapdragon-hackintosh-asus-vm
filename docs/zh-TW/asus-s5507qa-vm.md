# ASUS Vivobook S 15（S5507QA）移植與 Windows 11 ARM64 虛擬機器

[English](../en/asus-s5507qa-vm.md) · [簡體中文](../zh-CN/asus-s5507qa-vm.md) · **繁體中文**

本文說明 Snapdragon Hackintosh 的 ASUS Vivobook S 15 移植以及執行在 Windows 11 ARM64 上的傳統虛擬機器。
請先閱讀 `install.md` 與 `architecture.md`：上游啟動鏈、核心修補程式和驅動仍然適用。

> **一句話狀態。** 上游專案只在 Lenovo Yoga Slim 7x（83ED，32 GB）上驗證過。本次移植新增了 ASUS 主機板設定、
> 16 GB X1E-78-100 設定、資料驅動的 ADT 生成器、韌體路徑與螢幕的板級宏、ASUS/VM 啟動選單、建置、診斷、回復與
> 虛擬機器工具；Lenovo 預設輸出逐位元組不變（有單元測試）。**本次移植尚未在 ASUS 實機上啟動過。** 虛擬機器使用
> QEMU virt，僅軟體渲染；客戶機啟動需要上游裸機建置無法產出的帶 virtio 的 k27 核心集合，因此**虛擬機器引導同樣
> 未驗證**。Windows 安裝指令碼與一個小型桌面視窗（`setup-vm.ps1`、`macos-vm.ps1`）讓 QEMU 虛擬機器像普通虛擬機器
> 應用一樣使用：一個捷徑、啟動/停止、磁碟與診斷按鈕。這些指令碼只通過語法檢查，未在 Windows 上執行。

最後更新：2026-12-24。

## 1. 交付物與實際驗證範圍

| 專案 | 位置 | 狀態 |
| --- | --- | --- |
| ASUS 主機板設定（螢幕、I2C HID、韌體路徑、顯示） | `config/boards/asus-vivobook-s15-s5507qa.json` | 已實現；來自公開資料，標註為推斷 |
| Lenovo 主機板設定（上游數值，未改動） | `config/boards/lenovo-yoga-slim-7x-83ed.json` | 已實現；ADT 與上游逐位元組一致 |
| 虛擬機器主機板設定（QEMU virt，無 Snapdragon MMIO） | `config/boards/vm-aarch64-virt.json` | 已實現；客戶機未驗證 |
| 16 GB SoC 設定（X1E-78-100，12 核，14 GiB 高區記憶體） | `tools/stage1-kernel/build_x1e_adt.py`（`x1e-78-100-16g`） | 已實現；記憶體對映為推斷 |
| 資料驅動 ADT 生成器（`--board`、`--soc`） | `build_x1e_adt.py`、`board_profiles.py` | 已測試（Lenovo 迴歸 + ASUS + VM） |
| 板級編譯宏（韌體子目錄、螢幕門控） | `native-board/X1EBoardConfig.h`、`X1EDpuTiming.h` 及 6 處韌體路徑 | 已實現；標頭檔案編譯測試透過；**未執行完整 kext 建置** |
| ASUS / VM 啟動選單 | `config/unixnu.asus.toml`、`config/unixnu.vm.toml` | 啟動引數長度與標誌檢查透過 |
| 設定校驗 | `tools/asus/validate-profile.py` | Lenovo、ASUS、VM 三套設定均透過 |
| 單一建置入口 | `tools/asus/build-asus.sh`（`--target native|vm|all`、`--dry-run`） | 已透過 dry-run 與語法檢查 |
| 從自有 Windows/Linux 提取韌體 | `tools/asus/fetch-asus-firmware.sh` | 語法檢查透過；未實際執行 |
| ASUS 診斷採集（Linux） | `tools/asus/collect-diagnostics.sh` | 語法檢查透過；未在 ASUS 上執行 |
| Windows 主機診斷採集 | `tools/vm/windows/collect-diagnostics.ps1` | 已編寫；**未執行** |
| 虛擬機器設定生成器 | `tools/vm/gen-vm-config.py` | 已測試：8 vCPU / 8 GiB / 64 GiB、記憶體預算保護、禁用標誌保護 |
| 虛擬機器 ADT 與啟動包組裝 | `tools/vm/build-vm-adt.sh`、`tools/vm/assemble-vm-bundle.sh` | 已用佔位檔案測試 |
| Windows ARM64 虛擬機器指令碼 | `tools/vm/windows/{install-deps,check-host,create-vm-disk,launch-vm,collect-diagnostics}.ps1` | 已編寫；**未執行**（此處無 Windows 主機；已用 pwsh 做語法檢查） |
| Windows 虛擬機器桌面應用（安裝、視窗、捷徑、預設設定） | `tools/vm/windows/setup-vm.ps1`、`macos-vm.ps1`、`config/vm-config.default.json` | 已編寫；PowerShell 語法檢查透過；**未在 Windows 上執行** |
| 客戶機磁碟寫入 | `tools/vm/create-guest-disk.py` | 語法檢查透過；**未執行**（缺 sgdisk/mtools） |
| 靜態測試 | `tools/asus/test_profiles.py` | **18/18 透過**（無 pwsh 時跳過 PowerShell 語法測試） |
| 本文件、相容性矩陣、故障排查、回復、待測清單、工程日誌 | 本檔案 | 已完成 |

**未驗證：** 完整 `build-kc-x1e.sh` 編譯（需要 macOS-DroidVM 工具鏈與 Apple 核心快取）、任何 QEMU 啟動（需要
ARM64 QEMU 主機、edk2 韌體與 macOS 系統映象）、PowerShell 指令碼執行、客戶機磁碟建立，以及 ASUS 實機行為。
不對 ASUS 或虛擬機器的啟動、GPU 或 Metal 作任何成功宣告。

## 2. 虛擬化架構決策

### 2.1 可選方案

| 方案 | Windows 11 ARM64 上的情況 | 結論 |
| --- | --- | --- |
| **Hyper-V**（第 2 代 UEFI 虛擬機器） | Windows 11 ARM64 22H2+ 提供。裝置為 Hyper-V 合成裝置（VMBus、Hyper-V 影片）；XNU 沒有 Hyper-V 驅動，UniXNU/DarwinBoot 使用的 Apple 裝置樹交接也不是 Hyper-V 的啟動目標。微軟只為 Windows Server 主機與 Windows 客戶機記錄 GPU 直通（DDA）與 GPU-P，沒有任何將 Adreno 直通給 macOS 客戶機的支援。 | **不可用**：無 virtio、無有據可查的 GPU 直通、無 macOS 支援。 |
| **QEMU `qemu-system-aarch64`** | 有 Windows 原生 ARM64 版本。`-M virt` + edk2 AArch64 韌體可引導任意 AArch64 EFI 載入器（UniXNU.efi + DarwinBoot.efi）。加速器：據 QEMU 文件，**WHPX** 在 ARM64 Windows 11 24H2 並安裝 2025 年 4/5 月更新、開啟"Windows Hypervisor Platform"功能後可用；否則可用 **TCG** 軟體模擬（較慢）。裝置：virtio-blk、virtio-gpu、ramfb、virtio-net、virtio-input。 | **選定**：磁碟為單個檔案，不改主機 UEFI、不改 BootOrder、不雙系統。 |
| **VirtualBox 7.2**（Windows 11 Arm64 主機，實驗性） | Arm64 主機只能執行 Arm64 客戶機，且受支援的客戶機只有 Windows 11 與 Linux。macOS arm64 不是受支援的客戶機：VirtualBox 沒有 Apple Virtualization platform，也沒有 ADT/DarwinBoot 交接；VirtualBox 維護者表示 macOS arm64 客戶機需要 Apple 自己的 Virtualization.framework（issue #442）。 | **不能用於** macOS 客戶機。 |
| **VMware Workstation** | 沒有 Windows on Arm64 版本；macOS 客戶機只在 Apple 晶片的 Fusion 中受支援。 | 本機**不可用**。 |
| **reims-vgpu / reims-ctl**（QEMU `vmapple` + Ambrosia 韌體 + 自帶虛擬 GPU） | 開箱即用的 QEMU macOS 虛擬機器管理器：從 IPSW 恢復 macOS 14–27 arm64，並用自有韌體與 Vulkan 虛擬 GPU 啟動。受支援的 arm64 主機為 Apple 晶片（HVF）與 arm64 Linux（KVM）；Windows 僅在 x86-64 上受支援（arm64 客戶機用 TCG，x86-64 客戶機用 WHPX），並需要獨立 Vulkan GPU。Windows 11 arm64 主機不在其主機清單中（`reims-ctl` 的 `host.rs`）。Reims-Go 是其 Windows x86-64 桌面應用。 | 本機**未選用**。它是最接近「普通虛擬機器應用」的路徑，也是替代缺失 virtio KC 的正確方向（自有韌體 + 虛擬 GPU），但目前不支援 Windows arm64 主機。 |

### 2.2 虛擬機器裡能執行什麼、不能執行什麼

上游核心與 kext 直接訪問 Snapdragon MMIO、SCM/PAS（經 EL2 Gunyah/TrustZone 的韌體認證）、SMMU、RPMh、
SMEM/GLINK 與 Adreno GMU/CP。**QEMU virt 中不存在這些硬體。** 把裸機 ADT 或裸機核心集合直接拿進虛擬機器無法
工作；因此虛擬機器使用獨立主機板設定（`vm-aarch64-virt`，無 Snapdragon 裝置）和獨立啟動選單
（`config/unixnu.vm.toml`，不含 `x1e-*` 硬體標誌）。`gen-vm-config.py` 會拒絕任何含此類標誌的選單項。

虛擬機器中的圖形：

| 層次 | ASUS 實機 | 虛擬機器客戶機 |
| --- | --- | --- |
| **原生 GPU 加速**（`X1EAdreno*` kext + `NativeAdrenoMetalV2.bundle`） | 已按主機板設定移植（韌體路徑、ASUS ZAP、`x1e-gpu-va-gib=4`）；**ASUS 上未驗證**。需要真實 Adreno、SMMU、GMU 與已簽名 ZAP。 | **不可用**：虛擬機器無法把 Adreno、SMMU 或 TrustZone ZAP 載入暴露給客戶機。 |
| **虛擬化 GPU 加速**（主機 GPU 共享給客戶機，如 virtio-gpu virgl/Venus） | 不適用 | **實際不可用**：XNU 沒有 virtio-gpu 3D 提交路徑，客戶機跑 CPU Metal；QEMU 也無法把主機的 Adreno Windows 驅動暴露給客戶機。 |
| **軟體渲染** | CPU Metal 後備項（`macos-asus-safe`） | **支援的路徑**：virtio-gpu/ramfb 幀緩衝 + CPU 渲染的 Metal，桌面會較慢。 |

### 2.3 虛擬機器客戶機軟體棧與尚未補齊的環節

- **啟動鏈**：QEMU 韌體 → `EFI/UniXNU/UniXNU.efi` → `DarwinBoot.efi` → XNU。複用現有 EFI 二進位制與選單格式。
- **裝置樹**：`tools/vm/build-vm-adt.sh` 生成 VM ADT（`vm,aarch64-virt`，GICv3 `0x08000000`，GICR `0x080a0000`，
  PSCI `hvc`，62.5 MHz 時基，8 CPU，記憶體 `0x40000000`，`vmm-present=1`，無 Snapdragon 節點）。該 ADT 為**新增且未驗證**。
- **核心**：`build-kc-x1e.sh` 產出的裸機 `kc-x1e.macho` 不含 virtio 或 `AppleVirtualPlatform` 驅動。虛擬機器需要帶
  虛擬平臺與 virtio 驅動的 k27 核心集合（上游透過 `AppleVirtIOStorage`、`AppleVirtualPlatform`、`DroidVMVirtioGpu.h`
  引用的 DroidVM/xnulinux 託管/virtio 路徑），**上游儲存庫沒有建置它的目標**。`assemble-vm-bundle.sh` 不會假裝存在：
  它要求 `--kc <virtio KC>` 並校驗 ADT、PE 與 Mach-O 結構。這是端到端虛擬機器啟動的主要缺口。
- **客戶機磁碟**：單個 raw 檔案 `build/vm/disk/macos-vm.img`，GPT：p1 ESP（FAT32）、p2 APFS（取自 `mac.img` p2）、
  p3 iSC（取自 `mac.img` p1）。由 `tools/vm/create-guest-disk.py` 用上游指南（4.2 節）在 Mac 上製作的同一份
  `mac.img` 生成；儲存庫不附帶任何 Apple 檔案。

### 2.4 QEMU 虛擬機器的桌面應用（像普通虛擬機器一樣使用）

VirtualBox、VMware 與 Hyper-V 都無法執行這個客戶機（2.1 節），因此給 QEMU 虛擬機器配上與普通虛擬機器應用相同的日常形態：

- `tools/vm/windows/setup-vm.ps1`（執行一次）：檢查/安裝 QEMU 與 edk2 韌體，把 `config/vm-config.default.json`
  複製為 `build/vm/vm-config.json`（8 GiB 記憶體、8 vCPU、64 GiB 磁碟），建立客戶機磁碟，執行主機檢查，並在桌面與
  開始選單新增 **macOS VM** 捷徑。它從不請求管理員許可權，也從不開啟 Windows 功能。支援 `-SkipInstall`、
  `-NoShortcuts`、`-NoLaunch`、`-ForceDisk`。
- `tools/vm/windows/macos-vm.ps1`：一個小視窗，包含 **Start VM**、**Stop VM**、**Refresh status**、
  **Open VM folder**、**Setup...**、**Check host**、**Create disk**、**Diagnostics**。虛擬機器在獨立的 QEMU 顯示
  視窗中執行；磁碟仍是 `build\vm\disk\` 下的單個檔案。
- `config/vm-config.default.json`：提交到儲存庫的預設虛擬機器描述（內容與 `gen-vm-config.py` 輸出相同，有單元測試）。
  Windows 安裝不需要 Python。

它做不到的事：在帶 virtio 的 k27 核心集合存在之前啟動 macOS（2.3 節）。視窗可以開啟、檢查並準備虛擬機器，並在缺少
客戶機啟動包時明確提示。

## 3. 第一階段——儲存庫審計

上游啟動鏈：出廠 Insyde UEFI → UniXNU.efi → DarwinBoot.efi → XNU（EL1，Gunyah 在 EL2）→ 原生 kext + Apple kext。
上游只在 Lenovo Yoga Slim 7x（83ED，X1E-78-100，32 GB）驗證，另有 10 核 X1P-64-100 / 16 GB 的可選設定。

### 3.1 發現的 Lenovo 專屬假設

| 領域 | 檔案 | 假設 | ASUS 實際情況 | 處理方式 |
| --- | --- | --- | --- | --- |
| 根節點 compatible | `build_x1e_adt.py` | `lenovo,yoga-slim7x` | 核心 DTS：`asus,vivobook-s15` | 主機板 JSON `root_compatible` |
| HID 鍵盤/觸控板 | `build_x1e_adt.py` | 同在 I2C1 `0xB80000`：鍵盤 `0x3A`（GPIO 67）、觸控板 `0x2C`（GPIO 3）、描述符暫存器 `0x20` | 鍵盤在 i2c5 `0xB94000` `0x3A` GPIO 67 暫存器 `0x01`；觸控板在 i2c0 `0xB80000` `0x15` GPIO 3 暫存器 `0x01` | 主機板 JSON `i2c_hid` |
| 觸控式螢幕 | `build_x1e_adt.py`、`native-input` | Goodix `0x14` 在 I2C9 `0xA80000`，GPIO 51 | S5507QA 無觸控式螢幕 | `touchscreen: null`，`x1e-touch-native=0` |
| 顯示面板 | `X1EDpuTiming.h`、`X1EGopDisplay.cpp`、`X1EBacklight.h` | Samsung ATNA45DC02-0，2944×1840，60↔90 Hz 時序切換，嚴格 hsync/vpw 指紋 | Samsung ATNA56AC03-0，2880×1620，mdss_dp3 上 60/120 Hz | `X1E_ASUS_PANEL=1`：2880×1620 指紋，僅公佈啟動重新整理率，切換時序直接失敗關閉 |
| 韌體目錄 | `X1EAdspPas.h`、`X1EFastRpcStd.h`、`X1EFastRpcCore.c`、`X1ECdspService.cpp`、`X1ECdspPas.h`、`X1EVpu33Engine.h`、`build-kc-x1e.sh` | `/private/var/firmware/qcom/x1e80100/LENOVO/83ED` 及 `/lib/firmware/.../LENOVO/83ED` | Linux 使用 `ASUSTeK/vivobook-s15`；優先 Windows miTaray 的 ADSP（Linux 備註） | `X1E_FW_BOARD_REL` 宏，取自主機板 JSON |
| 音訊 | `X1EAudioEngine.h`、`native-audio` | 四揚聲器、Yoga SoundWire/埠對映、Yoga DT 的麥克風偏置、Yoga 拓撲檔案 | 2× WSA8845（swr0）+ WCD9385（swr1/swr2），DMIC 在 MIC BIAS3，拓撲 `X1E80100-ASUS-Vivobook-S15-tplg.bin` | **未移植**；ASUS 選單保持音訊關閉 |
| EC / 溫控 / 風扇 | `X1EGopDisplay.cpp` 中的 `X1EYogaEC.h` | 透過 I2C5 讀取 Lenovo EC 風扇 | ASUS EC 在 `0xB94000` 地址 `0x76`，`hid-asus-ec` / `0x20` 溫度上報，`0x23` 待機；停止上報會復位 | **未移植**；Lenovo EC 程式碼僅在對應啟動引數下生效，ASUS 上不要啟用 |
| USB4 / Type-C | `native-usb4`、`X1ETypecDp.h` | 3 個 USB4 口及 Lenovo retimer/埠對映 | 2 個 USB4（usb_1_ss0/ss1）、HDMI 經 Parade PS185（usb_1_ss2）、PS8830 retimer 在 i2c3/i2c7 | **未移植**；`X1E_USB4=0`，ASUS 選單無 USB4 引數 |
| Wi-Fi / 藍芽 | `X1EWifi`、`native-bt`、`stage5-wifi` | WCN7850 + Lenovo board data / GPIO 使能 | 同為 WCN7850（PCI `17cb:1107`，UART14 3.15 Mbaud）；board 檔案與 GPIO 使能不同（TLMM 117/116，i2c5 EC） | 基本通用；**推斷**，需實機測試 |
| NVMe | `native-nvme` | 標籤 "WD PC SN740"；白名單來自 machine.env | Micron 2400（`1344:5413`） | 控制器流程通用；標籤僅顯示；需實機測試 |
| GPU | `native-gpu`、`build-kc-x1e.sh` | ZAP 取自 Lenovo 目錄；32 GB 使用 `x1e-gpu-va-gib=7` | ZAP `qcdxkmsuc8380.mbn` 取自 ASUS 目錄；16 GB 用 `x1e-gpu-va-gib=4` | 主機板 JSON + ASUS 設定 |
| 記憶體 | `SOC_PROFILES`、DarwinBoot 視窗 | 32 GiB 高區記憶體；8 GiB 視窗；2 GiB `<4 GiB` 保留給 Wi-Fi DMA | 16 GiB 總量，假定 14 GiB 高區記憶體 | `x1e-78-100-16g` 設定 |
| SoC 標識字串 | `build_x1e_adt.py` | Lenovo 產品名、DRAM 廠商 "Samsung" | — | 實機板保留（僅顯示）；VM 使用 QEMU/`RAM` |

### 3.2 通用 Snapdragon X Elite 元件（原樣複用）

XNU 修補程式（`patches/xnu-x1e/` 與 `ArmCpu`/`ArmDTPlatform`）、UniXNU/DarwinBoot 啟動鏈、GPU 初始化流程（GMU、CP ring、
SMMU、頁表）、ADSP/CDSP/VPU PAS 流程、GENI I2C HID 框架、DWC3 xHCI、WCN7850 資料通路、PCIe/NVMe 流程、
RPMh/SMEM/GLINK/QRTR 輔助程式碼、`ml_get_cpu_number()` CPU 拓撲檢測以及 macOS 27 相容修補程式。

### 3.3 硬體依賴對映

| 依賴 | Lenovo 83ED（上游） | ASUS S5507QA（本次移植） | 虛擬機器（QEMU virt） |
| --- | --- | --- | --- |
| ACPI 表/方法 | 出廠 Insyde UEFI、Lenovo 表；kext 使用 DT 事實而非 ACPI | ASUS Insyde UEFI；用 `collect-diagnostics.sh` 採集 | 由 QEMU + edk2 提供；客戶機 ADT 單獨生成 |
| UEFI 啟動設定 | 出廠 UEFI，一次性 `BootNext`，ESP `EFI/UniXNU` | 相同流程；透過 `X1E_BOOT_CFG` 安裝 `unixnu.asus.toml` | edk2 AArch64 韌體 `-bios`，引導客戶機磁碟上的 ESP |
| 記憶體佈局 | 高區 30 GiB @ `0x880000000`，8 GiB 視窗，2 GiB 低區保留 | 高區 14 GiB @ `0x880000000`（推斷），4 GiB 視窗，2 GiB 低區保留 | 記憶體 @ `0x40000000`，8 GiB，4 GiB 視窗，`vmm-present=1` |
| PCIe 列舉 | pcie6a 上的 NVMe，pcie4 上的 WCN7850 | Linux DT 中為相同控制器；地址/PERST 不同 | 無 PCIe 直通；virtio-blk/net |
| GPU 韌體/初始化 | linux-firmware 的 GMU/SQE，ZAP 取自 `LENOVO/83ED` | ZAP 取自 `ASUSTeK/vivobook-s15`，流程相同 | **不可用**；僅 CPU 渲染 |
| 顯示面板 / EDID | ATNA45DC02 2944×1840 60/90 Hz，DPU 時序切換 | ATNA56AC03 2880×1620 60/120 Hz，**時序未採集** | virtio-gpu / ramfb，CPU Metal |
| 音訊編解碼 / DSP | Yoga WSA 佈局、拓撲、四揚聲器 | 2× WSA8845 + WCD9385，DMIC bias3；ASUS 拓撲 | **不可用**；VM 設定無音訊裝置 |
| Wi-Fi / 藍芽 | WCN7850，Lenovo board data | WCN7850，ASUS board data | 無物理射頻；僅 `virtio-net` 使用者態 NAT |
| USB 控制器 | DWC3 xHCI + 3 個 USB4 口 | DWC3 + 2 個 USB4 口 + HDMI 橋 | QEMU xHCI + USB HID；無 USB4 |
| 儲存 | WD SN740 NVMe | Micron 2400 NVMe | 磁碟檔案上的 virtio-blk |
| 電源管理 | DVFS、經 ADSP 讀電池、S2Idle 修補程式 | 相同路徑；僅 S2Idle（Linux 上深度睡眠會復位 ASUS） | 無電池/ADSP；由 QEMU 提供 ACPI 睡眠 |
| 溫度感測器 | TSENS、Lenovo EC 風扇 | TSENS 通用；**ASUS EC 風扇上報未實現** | QEMU `virt` 溫度佔位 |
| 睡眠/喚醒/關機 | 上游睡眠未驗證 | ASUS 上需要 EC 待機握手；未驗證 | QEMU 關機可用；macOS 睡眠未測 |

## 4. 相容性矩陣

圖例：✅ 上游僅在 Lenovo 驗證 · 🔧 本次移植已實現，ASUS 實機未測 · ⏳ 推斷/需實機採集 · ❌ 虛擬機器不可用。

### 4.1 ASUS S5507QA 實機

| 元件 | 狀態 | 依據/限制 |
| --- | :---: | --- |
| CPU（12 個 Oryon 核心、3 簇） | 🔧 | 複用上游 CPU 支援；`x1e-78-100-16g` 設定，8P+4E |
| 記憶體對映（16 GB） | ⏳ | 14 GiB 高區記憶體取自上游 16 GB 設定的假設；用 `/proc/iomem` 與 ADT 日誌核對 |
| UEFI 啟動（UniXNU/DarwinBoot） | 🔧 | 啟動選單已生成並檢查；ASUS UEFI 啟動僅在 Lenovo 驗證過 |
| ADT / 主機板標識 | 🔧 | ADT 已生成並檢查：ASUS compatible、HID、藍芽節點 |
| 鍵盤 / 觸控板 | ⏳ | I2C HID 拓撲來自主線 Linux DTS；無 macOS 測試 |
| 觸控式螢幕 | ❌ | 該型號沒有；已禁用 |
| 顯示（2880×1620，60 Hz 啟動模式） | ⏳ | 幀緩衝預計使用 GOP 尺寸；**在採集時序前不支援切換、不支援 120 Hz** |
| 亮度 / 環境光 / 原彩 | ⏳ | Lenovo 面板假設，可能與 ASUS 不符 |
| GPU / Metal（Adreno X1-85） | ⏳ | 複用上游 GPU 驅動與 `x1e-gpu-va-gib=4`、ASUS ZAP 路徑；**未驗證**，且無 ASUS 面板時序支援 |
| NVMe / APFS | ⏳ | NVMe 流程通用；Micron 2400 未在 macOS 上測試 |
| USB 2/3（Type-A） | ⏳ | 上游 xHCI；埠對映與 Lenovo 不同 |
| USB4 / 雷電 / HDMI | ❌ | 未移植（ASUS 使用不同 retimer 與 HDMI 橋） |
| Wi-Fi（WCN7850） | ⏳ | 同型號晶片；ASUS board data/GPIO 未測；預設 ASUS 選單關閉 |
| 藍芽 | ⏳ | 同 WCN7850 UART；預設 ASUS 選單關閉 |
| 音訊（揚聲器、麥克風、耳機） | ❌ | ASUS SoundWire/編解碼佈局未移植；保持音訊引數關閉 |
| 電池 / 充電上限 | ⏳ | 經 ADSP；取決於 ASUS ADSP 韌體載入 |
| 溫控 / 風扇 | ❌ | ASUS EC 協議未實現；**不要**執行 Lenovo EC 程式碼 |
| 攝影機（OV02C10） | ⏳ | ASUS 有該攝影機；驅動需 ASUS DT 採集 |
| NPU / CDSP | ⏳ | CDSP 流程通用，韌體目錄已移植；僅 26C60 |
| 睡眠 / 喚醒 | ⏳ | 需要 ASUS EC 待機握手；Linux 上深度睡眠會導致復位 |
| Apple 服務 / App Store | ⏳ | 與上游限制相同 |

### 4.2 Windows 11 ARM64 虛擬機器

| 元件 | 狀態 | 說明 |
| --- | :---: | --- |
| QEMU 機器/設定生成 | ✅（僅設定） | `gen-vm-config.py` 已測試；啟動指令碼在此未執行 |
| WHPX 加速 | ⏳ | 需要 Windows 11 24H2 build 26100 + 2025 年 4/5 月更新 + "Windows Hypervisor Platform" 功能 |
| TCG 後備 | ⏳ | 始終可用；CPU 為慢速軟體模擬 |
| edk2 UEFI 韌體啟動 | ⏳ | 標準 QEMU `-bios edk2-aarch64-code.fd`；此處未執行 |
| 虛擬機器中的 UniXNU/DarwinBoot | 🔧 | 啟動包佈局與檢查已實現；未啟動過 |
| macOS 客戶機核心（virtio k27 KC） | ❌ / 未完成 | **缺少產物**：上游裸機建置無法產出 |
| 顯示 | ⏳ | virtio-gpu / ramfb，軟體渲染 |
| 原生 Adreno GPU / Metal 加速 | ❌ | 本虛擬機器設計下不可能 |
| 虛擬化 GPU 加速 | ❌ | XNU virtio 路徑與 QEMU/主機驅動均不支援 |
| 儲存 | ⏳ | virtio-blk raw 磁碟檔案 |
| 網路 | ⏳ | `virtio-net` 使用者態 NAT（主機迴環 SSH 轉發 2222→22） |
| 音訊 / 藍芽 / Wi-Fi 射頻 / 攝影機 / NPU | ❌ | 本設定未模擬這些裝置 |

## 5. ASUS 移植實現

### 5.1 主機板與設定檔

- `config/boards/*.json`：每個主機板一個檔案。`lenovo-yoga-slim-7x-83ed.json` 精確復現上游數值；
  `asus-vivobook-s15-s5507qa.json` 儲存 ASUS 數值，每個推斷欄位帶 `source` 說明；`vm-aarch64-virt.json` 描述 QEMU virt。
- `config/profiles/*.env`：機器級預設值。ASUS 設定設定 `X1E_SOC=x1e-78-100-16g`、`X1E_GPU_VA_GIB=4`、
  `X1E_BOOT_CFG=config/unixnu.asus.toml`、`X1E_PANEL_VARIANT=asus-atna56ac03`。
- Lenovo 預設保持不變：不設定 `X1E_BOARD` / `X1E_PROFILE` 時，所有指令碼使用 Lenovo 設定與 `config/unixnu.toml`。
- `tools/stage1-kernel/build_x1e_adt.py --board <id> --soc <id>` 生成 ADT；舊引數（`--soc x1e80100-83ed`、
  `--soc x1p-64-100-16g`、各類覆蓋值）仍可用。

### 5.2 ASUS 專屬數值（來源）

- 根節點 compatible `asus,vivobook-s15`：Linux v7.3.6 `x1e80100-asus-vivobook-s15.dts` / `x1-asus-vivobook-s15.dtsi`。
- 面板：Samsung ATNA56AC03-0，2880×1620，60/120 Hz（ASUS 規格頁、notebookcheck 評測、Linux DTS
  `samsung,atna56ac03` / `atna33xc20`）。
- 鍵盤：i2c5 `0xB94000`，地址 `0x3A`，HID 描述符暫存器 `0x01`，GPIO 67，HID ID `0B05:4543`（DTS + omarchy issue #17473）。
- 觸控板：i2c0 `0xB80000`，地址 `0x15`，描述符暫存器 `0x01`，GPIO 3（DTS）。
- 韌體目錄：`ASUSTeK/vivobook-s15`（Linux DTS 韌體名 + Linux 維護者備註；Linux 接受的是 Windows ADSP 副本）。
- EC：i2c5 `0xB94000` 地址 `0x76`，`hid-asus-ec` 特性報告，溫度上報 `0x20`，待機 `0x23`（Linux 社群成果；**未在 kext 中實現**）。

### 5.3 kext 改動（小範圍、按主機板門控）

- `tools/stage1-kc/native-board/X1EBoardConfig.h`：`X1E_FW_BOARD_REL`、派生的 `X1E_FW_MACOS_ROOT` /
  `X1E_FW_DSP_DIR`、`X1E_ASUS_PANEL`、面板尺寸。預設值即 Lenovo 數值。
- 六處韌體路徑改用 `X1E_FW_MACOS_ROOT`，不再寫死 `LENOVO/83ED`；`build-kc-x1e.sh` 從 `$X1E_GPU_ZAP_LINUX` 讀取
  ZAP，並傳入板級宏（`X1E_KEXT_DEFINES_BOARD`）與 `-I tools/stage1-kc/native-board`。
- `X1EDpuTiming.h`：`X1E_ASUS_PANEL=1` 時預期有效尺寸 2880×1620，重新整理率列表只公佈韌體啟動模式，切換時序以
  `panel-profile-timings-unverified` 失敗關閉。Lenovo 路徑不變（`X1E_ASUS_PANEL=0`）。
- **未改動：** GPU 初始化、CPU 初始化、XNU 修補程式、ADT 格式、UniXNU/DarwinBoot。沒有重寫 CPU 或 GPU。

### 5.4 仍需在 ASUS 上完成的工作

1. ASUS 面板時序（60/120 Hz 的 hsync/vsync/blanking、背光路徑、PCC）：在 Linux 下抓取 eDP 暫存器後替換失敗關閉檢查。
2. AudioReach 板級資料（2× WSA8845 + WCD9385、SoundWire 對映、DMIC bias3、ASUS 拓撲）：從 ASUS Linux DT 移植。
3. ASUS EC（風扇上報、待機握手、熱鍵、鍵盤背光）。**安全提醒：** Linux 上停止溫度上報 2–3 分鐘且未待機會使
   該筆記型電腦復位。沒有恢復方案不要在 macOS 中嘗試 EC 寫入。
4. ASUS I2C HID 描述符細節、觸控板精度設定、Fn 熱鍵。
5. USB4/HDMI（Parade PS185 橋、PS8830 retimer）——暫不處理。
6. 經 ADSP 的電池/充電上限；Wi-Fi board data 與藍芽共存。

## 6. 16 GB 記憶體方案

| 專案 | 數值 | 原因 |
| --- | --- | --- |
| 實機採用的高區記憶體 | 14 GiB @ `0x880000000`（`dram_size 0x380000000`） | 與上游 16 GB X1P 設定一致；低區 2 GiB 不採用，留給 32 位 Wi-Fi DMA 池與韌體（ASUS 上為推斷，需核對） |
| DarwinBoot 視窗 | 4 GiB（ASUS 選單項 / `X1E_WINDOW_GIB`），Lenovo 的 KC 預設 8 GiB 保持 | 更小視窗提高在 16 GB 上獲得連續高區記憶體分配的機會 |
| GPU 每客戶端 VA 配額 | `x1e-gpu-va-gib=4` | 與上游 16 GB 指引一致；`>=6` 會啟用面向 32 GB 的 2 GiB 緩衝上限 |
| GPU 共享記憶體 | 透過正常 iOSurface/BO 路徑使用系統記憶體；本次移植不請求額外固定預留 | 避免固定預留擠佔 16 GB 系統 |
| 虛擬機器客戶機記憶體 | 預設 8 GiB（允許 4–11 GiB） | 在 16 GB 筆記型電腦上給 Windows 11 與 QEMU 留 ≥5 GiB；生成器拒絕 12 GiB |
| 虛擬機器 vCPU | 8 | 給主機留出核心；必須與 VM ADT（8 個 MPIDR）一致 |
| 虛擬機器磁碟 | 64 GiB raw 檔案 | NTFS 上稀疏，寫入後才佔空間；容納 macOS 27 與應用 |
| 交換空間建議 | 保持 macOS 預設，不要關閉 | 未增加 GPU VA 或額外預留時，記憶體壓力接近 16 GB 實機 |

原則：不要為"省記憶體"低於以上預設值；先在實機上用 `vm_stat`、`sysctl hw.memsize_usable`、`memory_pressure` 測量。

## 7. 建置與自動化

### 7.1 ASUS 實機建置（筆記型電腦上的 Linux 或其他 aarch64 Linux）

前置條件與上游相同（`install.md` 第 1 節）：保留 Windows、aarch64 Linux（Limine/systemd-boot/GRUB）、約 60 GB
建置空間、`DVM_DIR` 中的 macOS-DroidVM、你在 Apple Silicon Mac 上按上游 4.2 節制作的 `mac.img`，以及自己從
Apple 下載的 macOS 27.3 IPSW。儲存庫不附帶任何 Apple 檔案。

```bash
# 0) 一次性生成身份與磁碟佈局（儲存庫不儲存這些資訊）
tools/gen-identity.py
sudo tools/detect-disk-layout.py /dev/nvme0n1 --write

# 1) 採集 ASUS 硬體資訊（Linux，可選 root），據此更新推斷欄位
tools/asus/collect-diagnostics.sh

# 2) 從自有 Windows 只讀掛載提取 ASUS 韌體，並把 ZAP 放到建置讀取的位置
tools/asus/fetch-asus-firmware.sh --windows /mnt/windows-ro
sudo install -Dm644 build/fw/asus-vivobook-s15/qcdxkmsuc8380.mbn \
  /lib/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/qcdxkmsuc8380.mbn

# 3) 校驗設定
python3 tools/asus/validate-profile.py --profile asus-vivobook-s15-s5507qa-x1e78-16g

# 4) 建置全部產物（UniXNU、DarwinBoot、修補程式 XNU、KC、ADT、add-on）
export X1E_IPSW=/path/to/UniversalMac_27.3_26C60_Restore.ipsw
tools/asus/build-asus.sh --target native

# 5) 檢查後用一次性 BootNext 部署（不改 BootOrder）
sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh
```

`build-asus.sh` 依次執行 `fetch-refs.sh`、`build-unixnu-efi.sh`、`prepare-tree.sh`、`prepare-ath12k.sh`、信任快取，
再以 `X1E_PROFILE` 和 `X1E_BOARD` 呼叫 `build-kc-x1e.sh`；`--dry-run` 只列印命令。也可直接執行
`X1E_PROFILE=... tools/stage1-kc/build-kc-x1e.sh`。

### 7.2 虛擬機器產物

```bash
# Linux/macOS/WSL（Python 3.11+）：VM 設定、VM ADT、可選啟動包
tools/asus/build-asus.sh --target vm
# 或分步：
python3 tools/vm/gen-vm-config.py --out build/vm
tools/vm/build-vm-adt.sh --out build/vm/esp/Payloads/kc-x1e.macho.adt
X1E_VM_KC=/path/to/kc-virt.macho tools/vm/assemble-vm-bundle.sh --kc "$X1E_VM_KC"
```

Windows 11 ARM64 端（PowerShell 5.1+）。一次性安裝（推薦）：

```powershell
powershell -ExecutionPolicy Bypass -File tools\vm\windows\setup-vm.ps1
# 然後開啟桌面上的 "macOS VM" 捷徑，或直接執行視窗：
powershell -STA -ExecutionPolicy Bypass -File tools\vm\windows\macos-vm.ps1
```

手動步驟（同樣的指令碼，逐條執行）：

```powershell
powershell -ExecutionPolicy Bypass -File tools\vm\windows\install-deps.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\check-host.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\create-vm-disk.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\launch-vm.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\launch-vm.ps1 -Action status
powershell -ExecutionPolicy Bypass -File tools\vm\windows\launch-vm.ps1 -Action stop
```

啟動器在開啟"Windows Hypervisor Platform"可選功能時使用 WHPX，否則回退到 TCG 並明確提示。支援
`-Accel whpx|tcg`、`-Display sdl|gtk|none`、`-MemoryGB`、`-QemuPath`、`-Firmware`。不修改主機 UEFI、BootOrder、
Windows 系統檔案或 Windows 安裝。

### 7.3 把客戶機啟動包寫入虛擬機器磁碟（Linux/WSL）

```bash
python3 tools/vm/create-guest-disk.py --mac-image /path/to/mac.img \
  --esp build/vm/esp --disk build/vm/disk/macos-vm.img --force
```

需要 `sgdisk`、GNU `dd`、`mkfs.vfat`、`mtools`。指令碼先校驗暫存的選單是 VM 選單、ADT 是 VM ADT，然後寫入
p1 ESP（FAT32）、p2 APFS（mac.img 分割槽 2）、p3 iSC（mac.img 分割槽 1）。該指令碼在建置環境中**未執行**
（缺少工具）；請在你的 Linux/WSL 上執行，並保留原始 `mac.img`。

## 8. 安裝指南

### 8.1 ASUS 實機（Windows 11 ARM64 已就緒）

1. **準備 macOS 介質**：按 `install.md` 第 2–5 節備份（`tools/backup-boot.sh`）、縮小 Windows 留出 ≥100 GB、
   在你自己的 Apple Silicon Mac 上用 tart + xnulinux `mk-macvm-disk.sh` 製作 `mac.img`、執行 `tools/gen-identity.py`
   和 `sudo tools/detect-disk-layout.py`。信任快取使用 **26C60** IPSW。
2. **採集 ASUS 機器資訊**：在 ASUS Linux 啟動中執行 `tools/asus/collect-diagnostics.sh`，把 `summary.txt`、
   `memory-cpu.txt`、`acpi/`、`device-tree.dts`、`i2c.txt`、`drm-edid.txt`、`firmware/list.txt` 與
   `config/boards/asus-vivobook-s15-s5507qa.json` 及 16 GB SoC 設定的推斷值對照；如有不同，修改 JSON 並重跑測試。
3. **準備韌體**（7.1 節第 2 步）。切勿提交到儲存庫。
4. **建置**：`tools/asus/build-asus.sh --target native`（可先 `--dry-run`）。
5. **部署**：`sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh`。會先備份 ESP、校驗 SHA-256，並設定
   一次性 `BootNext`；`BootOrder` 不變。
6. **首次啟動**：選擇 **`macOS 27 (ASUS safe: CPU graphics, 60 Hz)`**（CPU 圖形、`cpus=12`、`x1e-gpu-va-gib=4`，
   無音訊/Wi-Fi/藍芽/USB4）。預期為 verbose 日誌。
7. **進入桌面後**：準備匹配的信任快取；僅在確認不依賴 Lenovo 硬體後才安裝上游指南中的使用者態元件；把 ASUS 韌體
   目錄複製到 `/private/var/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/`；關閉 macOS 自動更新以保持與 26C60
   驅動/信任快取匹配。
8. **第二階段**：safe 項穩定後，先採集面板時序（Linux eDP 暫存器轉儲）並加入經過驗證的 ASUS 時序設定，再嘗試
   `macOS 27 (ASUS native GPU, 60 Hz)`。逐項驗證前不要啟用音訊、USB4、EC 風扇或 Wi-Fi 引數。

### 8.2 Windows 11 ARM64 虛擬機器（與 Windows 並存，不雙系統）

1. Windows 11 ARM64 仍是唯一主機系統；在磁碟檔案增長前不需要為虛擬機器縮小分割槽。客戶機磁碟是
   `build\vm\disk\` 下的 64 GiB 檔案。
2. 在 Windows 上執行一次 `setup-vm.ps1`（2.4 節）。它會安裝/檢查 QEMU 與 edk2 韌體，寫入 `build\vm\vm-config.json`
   （預設 8 GiB 記憶體、8 vCPU、64 GiB 磁碟），建立 `build\vm\disk\macos-vm.img`，執行主機檢查，並新增 **macOS VM**
   捷徑。若 WHPX 未啟用，請自行用管理員許可權開啟 Windows 可選功能"Windows Hypervisor Platform"並重啟以獲得
   硬體加速；指令碼不會修改 Windows 功能，並會回退到 TCG。
3. 寫入客戶機啟動包：在 Linux/WSL 上用 `create-guest-disk.py` 寫入 `build/vm/esp` 與 `mac.img`（7.3 節），
   或用其他工具把相同檔案寫入 ESP。磁碟必須包含帶 `EFI/UniXNU/...` 的 ESP 以及來自 `mac.img` 的 APFS + iSC 分割槽。
4. 從桌面上的 **macOS VM** 捷徑（或 `macos-vm.ps1`）開啟視窗，點選 **Start VM**。選擇 UniXNU 選單中的
   `macos-vm`（virtio-gpu；失敗時試 `macos-vm-safe`，僅 ramfb）。顯示視窗即 QEMU 視窗；串列埠日誌在
   `build\vm\serial.log`。
5. 儘量在 macOS 內關機；必要時點選 **Stop VM**（或 `launch-vm.ps1 -Action stop`）。
6. **預期限制**：軟體渲染、無 Adreno/Metal 加速、無 Wi-Fi 射頻（僅 virtio-net NAT）、無藍芽/音訊/攝影機/NPU。
   由於上游儲存庫沒有 virtio k27 KC 建置目標，只有該產物存在後第 4 步才可能成功；在此之前請把虛擬機器啟動視為工程任務。

### 8.3 macOS 安裝介質

儲存庫不附帶 macOS 二進位制或 Apple 韌體。請自行從 Apple 獲取 UniversalMac 27.3（26C60）IPSW
（`ipsw download ipsw --macos --version 27.3 --urls`），用 `tools/build-trustcache.py` 生成信任快取，並按上游安裝指南
在你自己的 Apple Silicon Mac 上製作 `mac.img`。不要從第三方下載 IPSW 或映象。

## 9. 故障排查

| 現象 | 可能原因 | 處理 |
| --- | --- | --- |
| `unknown board profile` | `X1E_BOARD`/`--board` 拼寫錯誤 | 從 `config/boards/` 選擇 id |
| `X1E_CPUS does not match` | 設定的 CPU 數與 SoC 設定不符 | 修正設定；16 GB X1E 為 12 核 |
| 缺少 `.../ASUSTeK/vivobook-s15/qcdxkmsuc8380.mbn` | 未準備 ASUS 韌體 | `tools/asus/fetch-asus-firmware.sh --windows <掛載點>` 並安裝 ZAP |
| 建置提示 `hosted xnu.ko is currently running` | DroidVM 託管核心在執行 | 先停止它再建置 |
| ASUS 部署後裝成了 Lenovo 選單 | 未設定 `X1E_BOOT_CFG` | `sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh` |
| ASUS 首次啟動黑畫面僅見游標 | 面板/WindowServer 不匹配（與 Lenovo sRGB 問題類似） | 啟動 `macos-asus-safe`；採集 eDP 時序；嘗試 `X1E_ADT_GAMUT=sRGB` 重建 |
| ASUS 無 90/120 Hz 選項 | 預期：ASUS 時序切換失敗關閉 | 先採集面板時序（5.4 節） |
| 無聲/揚聲器不響 | ASUS 音訊未移植，音訊引數關閉 | 不要啟用 Lenovo 音訊引數；按 ASUS DT 移植 SoundWire 對映 |
| EC 實驗後數分鐘內復位 | ASUS EC 溫度上報被停止且未待機 | 重啟；僅在帶 `23 01` 待機握手與回復方案時測試 EC |
| VM：找不到 `qemu-system-aarch64.exe` | 未安裝 QEMU | `install-deps.ps1` 或 `-QemuPath` |
| VM：找不到 edk2 AArch64 韌體 | QEMU 共享目錄無韌體 | 用 `-Firmware <路徑>` 指定 |
| VM：`WHPX requested but ... not enabled` | 未開啟 Hypervisor Platform | 開啟可選功能（管理員+重啟）或用 `-Accel tcg` |
| VM：客戶機很慢 | 回退到 TCG | 開啟 WHPX；檢視 `check-host.ps1` |
| VM：早期 panic 或無顯示 | 客戶機 KC 缺 virtio/`AppleVirtualPlatform`，或 ADT 不匹配 | 確認 virtio k27 KC、8 CPU 的 VM ADT 與 VM 選單 |
| VM：`guest memory ... leaves less than 5 GiB` | 16 GB 主機上客戶機記憶體過高 | `gen-vm-config.py --memory-gib 8`（最大 11） |
| 桌面沒有 "macOS VM" 捷徑 | 未執行 `setup-vm.ps1`，或捷徑建立失敗 | 執行 `setup-vm.ps1`（或直接執行 `macos-vm.ps1`）；無需管理員 |
| `setup-vm.ps1` 提示客戶機啟動包未準備好 | 磁碟上還沒有客戶機 KC/ADT/EFI | 準備啟動包並寫入磁碟（2.3、7.3 節）；視窗本身無法解決 |
| VirtualBox 沒有 macOS 64-bit Arm 選項 | VirtualBox Arm 主機只支援 Windows 11 與 Linux 客戶機 | 預期；請使用 QEMU 虛擬機器 |
| VM：`boot entry ... Snapdragon hardware flag` | VM 選單含物理機標誌 | 移除 `x1e-*` 硬體標誌 |
| 診斷顯示 DRAM/I2C 與設定不同 | 主機板 JSON 為推斷值 | 更新 `asus-vivobook-s15-s5507qa.json` 並重跑測試 |
| Lenovo 迴歸測試失敗 | 預設主機板的 ADT 輸出變了 | 執行 `python3 tools/asus/test_profiles.py`；保持 Lenovo 數值精確 |

## 10. 待完成的硬體測試

ASUS Vivobook S 15 S5507QA 實機——以下全部**尚未進行**：

1. UEFI：出現 UniXNU 選單；一次性 BootNext 後回到 Windows；ESP 備份可恢復。
2. 記憶體：DarwinBoot 視窗分配成功；`hw.memsize_usable`；高區記憶體為 0x880000000 + 14 GiB；頁面採用計數。
3. CPU：12 核上線、8P+4E 排程、頻率取樣、TSENS 讀數。
4. 顯示：GOP 幀緩衝 2880×1620；背光/環境光；抓取 60 與 120 Hz 的 eDP 時序；加入驗證後的時序設定再測重新整理率
   切換；外接 USB-C 顯示（未實現）。
5. GPU：從 `ASUSTeK/vivobook-s15` 載入 ZAP、GMU/CP 初始化、Metal 桌面、4 GiB GPU VA、16 GB 下的視訊記憶體壓力。
6. 輸入：鍵盤、精確觸控板手勢、Fn 熱鍵（熱鍵需要 ASUS EC 工作）。
7. 儲存：內建 Micron NVMe 採用、APFS 讀寫白名單範圍、日誌環。
8. USB：Type-A、Type-C 的 USB2/USB3 模式、HDMI（未移植）、USB4（未移植）。
9. Wi-Fi / 藍芽：board data、WPA2/WPA3、藍芽配對。
10. 音訊：移植 AudioReach 資料後的揚聲器、麥克風、耳機孔。
11. 電池：充電、健康度、80% 限制、充電上限 sysctl；ADSP 韌體選擇（Windows 副本 vs 打包副本）。
12. 溫控/風扇：ASUS EC 上報與待機握手——僅在準備好復位恢復後進行。
13. 睡眠/喚醒：僅 s2idle；確認不復位；檢查 EC 待機。
14. 攝影機 OV02C10；NPU/CDSP；VPU 影片編解碼。
15. Windows 11 ARM64 上的虛擬機器：`setup-vm.ps1`（依賴、磁碟、捷徑）、`macos-vm.ps1` 視窗（啟動/停止/狀態）、
    `check-host.ps1`、QEMU 以 WHPX 與 TCG 啟動、edk2 引導至 UniXNU，然後在 virtio k27 KC 存在後驗證 macOS 啟動、
    virtio-gpu 桌面、磁碟 I/O、關機、主機穩定性與記憶體壓力。

## 11. 回復與恢復

### 11.1 ASUS 實機安裝

- **動手前**：`sudo tools/backup-boot.sh`（ESP + GPT + UEFI 項 + `RESTORE.md`）；把資料夾複製到筆記型電腦之外；
  暫停 BitLocker；保持 Windows 可啟動。
- **啟動保護**：`deploy-esp.sh` 只設定一次性 `BootNext`，從不修改 `BootOrder`。macOS 不能啟動時關機重啟或在
  韌體啟動選單（F12）選擇 Windows，下次啟動即回到 Windows。
- **ESP 回復**：`deploy-esp.sh` 每次寫入前把 `EFI/UniXNU` 備份到 `build/esp-backup/`。恢復命令：
  `sudo python3 tools/update.py rollback esp --config config/unixnu.asus.toml --esp <ESP> --execute`
  （去掉 `--execute` 為預覽），或手動把 `build/esp-backup/UniXNU-*` 複製回 `<ESP>/EFI/UniXNU`。沒有 Linux 時可從
  Windows 或 live USB 掛載 ESP 後複製。
- **分割槽回復**：macOS 只位於新增的 APFS 與 iSC 分割槽。在 Windows 磁碟管理中刪除這兩個分割槽即可把空間還給 Windows；
  Windows 分割槽、ESP 與 GPT 項不會被本專案改動。
- **韌體**：本儲存庫指令碼不寫韌體分割槽，也不寫 `BootNext`/`BootOrder` 以外的 NVRAM 變數。若懷疑韌體設定，請在 ASUS
  韌體設定中恢復預設值後啟動 Windows。
- **切勿**在沒有 live Linux USB 與備份資料夾的情況下在 ASUS 上做 EC 實驗。

### 11.2 虛擬機器

- 停止虛擬機器（視窗中的 **Stop VM** 或 `launch-vm.ps1 -Action stop`），刪除 `build\vm\`（或僅
  `build\vm\disk\macos-vm.img`）。Windows、啟動項與系統檔案均未改動；如不再需要，刪除桌面與開始選單的兩個
  "macOS VM" 捷徑並解除安裝 QEMU。除此之外沒有解除安裝步驟。
- 若開啟 WHPX 後主機不穩定，用 `-Accel tcg` 啟動，或關閉你自己開啟的"Windows Hypervisor Platform"功能。
- 刪除前保留 `build\vm\vm-config.json` 與 `serial.log`；它們是唯一的狀態。

## 12. 工程日誌

- **2026-12-24 — 審計。** 克隆上游（`eaa3489`，623 個檔案），閱讀 README、架構、安裝指南、ADT 生成器、KC 建置
  指令碼與 kext 標頭檔案；整理 Lenovo 假設（3.1 節）與虛擬化方案（第 2 節）。
- **2026-12-24 — 迴歸基線。** 用固定 `os.urandom` 替換捕獲 Lenovo ADT 確定性雜湊（預設 `5322c278…`，KC `009e9002…`）。
- **2026-12-24 — 主機板層。** 新增主機板 JSON、設定檔、`board_profiles.py`、`--board`/`--soc` 與 `x1e-78-100-16g`；
  HID、藍芽、根 compatible 與面板字串改為資料驅動。複核 Lenovo ADT：逐位元組一致。
- **2026-12-24 — kext 板級宏。** 新增 `X1EBoardConfig.h`；替換六處硬編碼 Lenovo 韌體路徑；新增 `X1E_ASUS_PANEL`
  失敗關閉門控；`build-kc-x1e.sh` 接入板級宏與 ZAP 路徑；Lenovo 預設不變。
- **2026-12-24 — 選單與工具。** 新增 `config/unixnu.asus.toml`（每個選單項 ≤750 位元組，`x1e-gpu-va-gib=4`）與
  `config/unixnu.vm.toml`（無硬體標誌）、設定校驗器、ASUS 建置入口、韌體提取、Linux 診斷、回復說明。
- **2026-12-24 — 虛擬機器工具。** 新增帶記憶體/CPU/標誌保護的設定生成器、VM ADT 建置、啟動包組裝、客戶機磁碟寫入，
  以及 Windows PowerShell 指令碼（install-deps、check-host、create-vm-disk、launch-vm、collect-diagnostics）。
- **2026-12-24 — 靜態驗證。** `tools/asus/test_profiles.py`：15/15 透過（Lenovo 迴歸、ASUS/VM ADT、設定檢查、
  啟動引數長度、VM 記憶體預算與標誌保護、啟動包組裝、標頭檔案編譯檢查）。所有新指令碼 `bash -n` 與 `py_compile` 透過。
  未執行：完整 kext 建置、QEMU、PowerShell、客戶機磁碟寫入、ASUS 實機。
- **2026-12-24 — 文件。** 本指南的英文、簡體中文與繁體中文版本。

- **2026-12-24 — VirtualBox 調研與虛擬機器桌面應用。** 核查 VirtualBox 7.2（Arm64 Windows 主機為實驗性；arm64 客戶機
  僅限 Windows 11 與 Linux，不支援 macOS arm64——手冊與 issue #442）、VMware Workstation（無 Windows arm64 版本）、
  reims-vgpu/reims-ctl 與 Reims-Go（開箱即用的 QEMU `vmapple` + Ambrosia + 虛擬 GPU macOS 虛擬機器管理器；支援
  Apple 晶片、arm64 Linux 與 x86-64 Windows，不支援 Windows arm64）。結論：本機仍只有 QEMU 一條路。新增
  `config/vm-config.default.json`（`host.vm_dir` 改為相對路徑）、`tools/vm/windows/setup-vm.ps1` 與
  `tools/vm/windows/macos-vm.ps1`。用 pwsh 做了 PowerShell 語法檢查（並修復了 `check-host.ps1` 中 `$build:` 的
  字串錯誤）；此處無 Windows 主機，安裝指令碼與視窗未實際執行。測試：18/18 透過（無 pwsh 時跳過語法測試）。

**後續步驟（按順序）：**

1. 在 ASUS 筆記型電腦上執行 `collect-diagnostics.sh`；更新主機板/SoC 數值；重跑測試。
2. 在 ASUS Linux 上建置，用你的 IPSW 生成 26C60 信任快取，部署並啟動 `macos-asus-safe`，記錄串列埠/ADT 日誌
   （第 10 節第 1–4、7、15 項）。
3. 抓取 ASUS 面板時序並實現驗證過的時序設定；之後再報告顯示/GPU 進展。
4. 用 DroidVM/xnulinux 工具鏈產出帶 virtio 的 k27 核心集合（缺失的虛擬機器產物），用 WHPX 測試 QEMU 啟動。
   備選：當 reims-vgpu/Ambrosia 方案（自有韌體 + 虛擬 GPU）支援 Windows arm64 主機時採用它。
5. 移植 ASUS 音訊與 EC 資料（需恢復方案），必要時再處理 USB4/HDMI。

## 13. 資料來源

- 上游：<https://github.com/sqlsec/Snapdragon-Hackintosh>（README、docs/en/architecture.md、docs/en/install.md、
  tools/*）。致謝與許可證保持不變（`NOTICE`、`LICENSE`）。
- QEMU WHPX 文件（arm64 支援與 Windows 11 24H2 最低更新）：<https://www.qemu.org/docs/master/system/whpx.html>
- QEMU 建置平臺/加速器：<https://www.qemu.org/docs/master/about/build-platforms.html>
- VirtualBox 7.2 手冊（Windows 11 Arm 實驗性主機、Arm 主機限制、主機/客戶機矩陣）：
  <https://www.virtualbox.org/manual/topics/installation.html>、
  <https://virtualbox.org/manual/topics/Introduction.html#host-guest-matrix>；
  VirtualBox 7.2 發行說明（Windows on Arm 主機）：
  <https://docs.oracle.com/en/virtualization/virtualbox/7.2/relnotes/relnotes-rn-features.html>；
  "can't run macOS on non-Apple hardware"（issue #442）：<https://github.com/VirtualBox/virtualbox/issues/442>
- reims-vgpu（QEMU `vmapple` + Ambrosia 韌體 + Vulkan 虛擬 GPU 的 macOS 客戶機；主機清單見 `crates/reims-ctl/src/host.rs`）：
  <https://github.com/steelbrain/reims-vgpu>
- Reims-Go（reims-vgpu 的 Windows x86-64 桌面應用）：<https://github.com/Nwflower/Reims-Go>
- HackintARM（在 QEMU virt 上啟動 VMApple 核心集合；顯示裝置仍未完成）：<https://github.com/HackSucks/HackintARM>
- Arm 上的 Hyper-V 安裝指南（Windows 11 22H2+）：<https://learn.arm.com/install-guides/hyper-v>
- Hyper-V DDA/GPU-P 適用範圍（Windows Server 主機、Windows 客戶機）：
  <https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/plan/plan-for-gpu-acceleration-in-windows-server>
- ASUS Vivobook S 15（S5507）規格：<https://www.asus.com/laptops/for-home/vivobook/asus-vivobook-s-15-s5507/techspec/>
- Linux 主線 ASUS 裝置樹（v7.3.6）：`x1e80100-asus-vivobook-s15.dts`、`x1-asus-vivobook-s15.dtsi`、`hamoa.dtsi`
- ASUS S5507QA Linux 硬體記錄與修復：<https://github.com/omacom/omarchy/issues/17473>
- 面板識別：<https://www.notebookcheck.net/Asus-Vivobook-S-15-OLED-review-A-new-age-of-laptops-with-the-new-Snapdragon-X-Elite.849575.0.html>
