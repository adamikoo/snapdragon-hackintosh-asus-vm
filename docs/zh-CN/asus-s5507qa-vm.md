# ASUS Vivobook S 15（S5507QA）移植与 Windows 11 ARM64 虚拟机

[English](../en/asus-s5507qa-vm.md) · **简体中文** · [繁體中文](../zh-TW/asus-s5507qa-vm.md)

本文说明 Snapdragon Hackintosh 的 ASUS Vivobook S 15 移植以及运行在 Windows 11 ARM64 上的传统虚拟机。
请先阅读 `install.md` 与 `architecture.md`：上游启动链、内核补丁和驱动仍然适用。

> **一句话状态。** 上游项目只在 Lenovo Yoga Slim 7x（83ED，32 GB）上验证过。本次移植新增了 ASUS 主板配置、
> 16 GB X1E-78-100 配置、数据驱动的 ADT 生成器、固件路径与屏幕的板级宏、ASUS/VM 启动菜单、构建、诊断、回滚与
> 虚拟机工具；Lenovo 默认输出逐字节不变（有单元测试）。**本次移植尚未在 ASUS 实机上启动过。** 虚拟机使用
> QEMU virt，仅软件渲染；客户机启动需要上游裸机构建无法产出的带 virtio 的 k27 内核集合，因此**虚拟机引导同样
> 未验证**。Windows 安装脚本与一个小型桌面窗口（`setup-vm.ps1`、`macos-vm.ps1`）让 QEMU 虚拟机像普通虚拟机
> 应用一样使用：一个快捷方式、启动/停止、磁盘与诊断按钮。这些脚本只通过语法检查，未在 Windows 上运行。

最后更新：2026-12-24。

## 1. 交付物与实际验证范围

| 项目 | 位置 | 状态 |
| --- | --- | --- |
| ASUS 主板配置（屏幕、I2C HID、固件路径、显示） | `config/boards/asus-vivobook-s15-s5507qa.json` | 已实现；来自公开资料，标注为推断 |
| Lenovo 主板配置（上游数值，未改动） | `config/boards/lenovo-yoga-slim-7x-83ed.json` | 已实现；ADT 与上游逐字节一致 |
| 虚拟机主板配置（QEMU virt，无 Snapdragon MMIO） | `config/boards/vm-aarch64-virt.json` | 已实现；客户机未验证 |
| 16 GB SoC 配置（X1E-78-100，12 核，14 GiB 高区内存） | `tools/stage1-kernel/build_x1e_adt.py`（`x1e-78-100-16g`） | 已实现；内存映射为推断 |
| 数据驱动 ADT 生成器（`--board`、`--soc`） | `build_x1e_adt.py`、`board_profiles.py` | 已测试（Lenovo 回归 + ASUS + VM） |
| 板级编译宏（固件子目录、屏幕门控） | `native-board/X1EBoardConfig.h`、`X1EDpuTiming.h` 及 6 处固件路径 | 已实现；头文件编译测试通过；**未运行完整 kext 构建** |
| ASUS / VM 启动菜单 | `config/unixnu.asus.toml`、`config/unixnu.vm.toml` | 启动参数长度与标志检查通过 |
| 配置校验 | `tools/asus/validate-profile.py` | Lenovo、ASUS、VM 三套配置均通过 |
| 单一构建入口 | `tools/asus/build-asus.sh`（`--target native|vm|all`、`--dry-run`） | 已通过 dry-run 与语法检查 |
| 从自有 Windows/Linux 提取固件 | `tools/asus/fetch-asus-firmware.sh` | 语法检查通过；未实际运行 |
| ASUS 诊断采集（Linux） | `tools/asus/collect-diagnostics.sh` | 语法检查通过；未在 ASUS 上运行 |
| Windows 主机诊断采集 | `tools/vm/windows/collect-diagnostics.ps1` | 已编写；**未执行** |
| 虚拟机配置生成器 | `tools/vm/gen-vm-config.py` | 已测试：8 vCPU / 8 GiB / 64 GiB、内存预算保护、禁用标志保护 |
| 虚拟机 ADT 与启动包组装 | `tools/vm/build-vm-adt.sh`、`tools/vm/assemble-vm-bundle.sh` | 已用占位文件测试 |
| Windows ARM64 虚拟机脚本 | `tools/vm/windows/{install-deps,check-host,create-vm-disk,launch-vm,collect-diagnostics}.ps1` | 已编写；**未执行**（此处无 Windows 主机；已用 pwsh 做语法检查） |
| Windows 虚拟机桌面应用（安装、窗口、快捷方式、默认配置） | `tools/vm/windows/setup-vm.ps1`、`macos-vm.ps1`、`config/vm-config.default.json` | 已编写；PowerShell 语法检查通过；**未在 Windows 上执行** |
| 客户机磁盘写入 | `tools/vm/create-guest-disk.py` | 语法检查通过；**未执行**（缺 sgdisk/mtools） |
| 静态测试 | `tools/asus/test_profiles.py` | **18/18 通过**（无 pwsh 时跳过 PowerShell 语法测试） |
| 本文档、兼容性矩阵、故障排查、回滚、待测清单、工程日志 | 本文件 | 已完成 |

**未验证：** 完整 `build-kc-x1e.sh` 编译（需要 macOS-DroidVM 工具链与 Apple 内核缓存）、任何 QEMU 启动（需要
ARM64 QEMU 主机、edk2 固件与 macOS 系统镜像）、PowerShell 脚本执行、客户机磁盘创建，以及 ASUS 实机行为。
不对 ASUS 或虚拟机的启动、GPU 或 Metal 作任何成功声明。

## 2. 虚拟化架构决策

### 2.1 可选方案

| 方案 | Windows 11 ARM64 上的情况 | 结论 |
| --- | --- | --- |
| **Hyper-V**（第 2 代 UEFI 虚拟机） | Windows 11 ARM64 22H2+ 提供。设备为 Hyper-V 合成设备（VMBus、Hyper-V 视频）；XNU 没有 Hyper-V 驱动，UniXNU/DarwinBoot 使用的 Apple 设备树交接也不是 Hyper-V 的启动目标。微软只为 Windows Server 主机与 Windows 客户机记录 GPU 直通（DDA）与 GPU-P，没有任何将 Adreno 直通给 macOS 客户机的支持。 | **不可用**：无 virtio、无有据可查的 GPU 直通、无 macOS 支持。 |
| **QEMU `qemu-system-aarch64`** | 有 Windows 原生 ARM64 版本。`-M virt` + edk2 AArch64 固件可引导任意 AArch64 EFI 加载器（UniXNU.efi + DarwinBoot.efi）。加速器：据 QEMU 文档，**WHPX** 在 ARM64 Windows 11 24H2 并安装 2025 年 4/5 月更新、开启"Windows Hypervisor Platform"功能后可用；否则可用 **TCG** 软件模拟（较慢）。设备：virtio-blk、virtio-gpu、ramfb、virtio-net、virtio-input。 | **选定**：磁盘为单个文件，不改主机 UEFI、不改 BootOrder、不双系统。 |
| **VirtualBox 7.2**（Windows 11 Arm64 主机，实验性） | Arm64 主机只能运行 Arm64 客户机，且受支持的客户机只有 Windows 11 与 Linux。macOS arm64 不是受支持的客户机：VirtualBox 没有 Apple Virtualization platform，也没有 ADT/DarwinBoot 交接；VirtualBox 维护者表示 macOS arm64 客户机需要 Apple 自己的 Virtualization.framework（issue #442）。 | **不能用于** macOS 客户机。 |
| **VMware Workstation** | 没有 Windows on Arm64 版本；macOS 客户机只在 Apple 芯片的 Fusion 中受支持。 | 本机**不可用**。 |
| **reims-vgpu / reims-ctl**（QEMU `vmapple` + Ambrosia 固件 + 自带虚拟 GPU） | 开箱即用的 QEMU macOS 虚拟机管理器：从 IPSW 恢复 macOS 14–27 arm64，并用自有固件与 Vulkan 虚拟 GPU 启动。受支持的 arm64 主机为 Apple 芯片（HVF）与 arm64 Linux（KVM）；Windows 仅在 x86-64 上受支持（arm64 客户机用 TCG，x86-64 客户机用 WHPX），并需要独立 Vulkan GPU。Windows 11 arm64 主机不在其主机列表中（`reims-ctl` 的 `host.rs`）。Reims-Go 是其 Windows x86-64 桌面应用。 | 本机**未选用**。它是最接近“普通虚拟机应用”的路径，也是替代缺失 virtio KC 的正确方向（自有固件 + 虚拟 GPU），但目前不支持 Windows arm64 主机。 |

### 2.2 虚拟机里能运行什么、不能运行什么

上游内核与 kext 直接访问 Snapdragon MMIO、SCM/PAS（经 EL2 Gunyah/TrustZone 的固件认证）、SMMU、RPMh、
SMEM/GLINK 与 Adreno GMU/CP。**QEMU virt 中不存在这些硬件。** 把裸机 ADT 或裸机内核集合直接拿进虚拟机无法
工作；因此虚拟机使用独立主板配置（`vm-aarch64-virt`，无 Snapdragon 设备）和独立启动菜单
（`config/unixnu.vm.toml`，不含 `x1e-*` 硬件标志）。`gen-vm-config.py` 会拒绝任何含此类标志的菜单项。

虚拟机中的图形：

| 层次 | ASUS 实机 | 虚拟机客户机 |
| --- | --- | --- |
| **原生 GPU 加速**（`X1EAdreno*` kext + `NativeAdrenoMetalV2.bundle`） | 已按主板配置移植（固件路径、ASUS ZAP、`x1e-gpu-va-gib=4`）；**ASUS 上未验证**。需要真实 Adreno、SMMU、GMU 与已签名 ZAP。 | **不可用**：虚拟机无法把 Adreno、SMMU 或 TrustZone ZAP 加载暴露给客户机。 |
| **虚拟化 GPU 加速**（主机 GPU 共享给客户机，如 virtio-gpu virgl/Venus） | 不适用 | **实际不可用**：XNU 没有 virtio-gpu 3D 提交路径，客户机跑 CPU Metal；QEMU 也无法把主机的 Adreno Windows 驱动暴露给客户机。 |
| **软件渲染** | CPU Metal 后备项（`macos-asus-safe`） | **支持的路径**：virtio-gpu/ramfb 帧缓冲 + CPU 渲染的 Metal，桌面会较慢。 |

### 2.3 虚拟机客户机软件栈与尚未补齐的环节

- **启动链**：QEMU 固件 → `EFI/UniXNU/UniXNU.efi` → `DarwinBoot.efi` → XNU。复用现有 EFI 二进制与菜单格式。
- **设备树**：`tools/vm/build-vm-adt.sh` 生成 VM ADT（`vm,aarch64-virt`，GICv3 `0x08000000`，GICR `0x080a0000`，
  PSCI `hvc`，62.5 MHz 时基，8 CPU，内存 `0x40000000`，`vmm-present=1`，无 Snapdragon 节点）。该 ADT 为**新增且未验证**。
- **内核**：`build-kc-x1e.sh` 产出的裸机 `kc-x1e.macho` 不含 virtio 或 `AppleVirtualPlatform` 驱动。虚拟机需要带
  虚拟平台与 virtio 驱动的 k27 内核集合（上游通过 `AppleVirtIOStorage`、`AppleVirtualPlatform`、`DroidVMVirtioGpu.h`
  引用的 DroidVM/xnulinux 托管/virtio 路径），**上游仓库没有构建它的目标**。`assemble-vm-bundle.sh` 不会假装存在：
  它要求 `--kc <virtio KC>` 并校验 ADT、PE 与 Mach-O 结构。这是端到端虚拟机启动的主要缺口。
- **客户机磁盘**：单个 raw 文件 `build/vm/disk/macos-vm.img`，GPT：p1 ESP（FAT32）、p2 APFS（取自 `mac.img` p2）、
  p3 iSC（取自 `mac.img` p1）。由 `tools/vm/create-guest-disk.py` 用上游指南（4.2 节）在 Mac 上制作的同一份
  `mac.img` 生成；仓库不附带任何 Apple 文件。

### 2.4 QEMU 虚拟机的桌面应用（像普通虚拟机一样使用）

VirtualBox、VMware 与 Hyper-V 都无法运行这个客户机（2.1 节），因此给 QEMU 虚拟机配上与普通虚拟机应用相同的日常形态：

- `tools/vm/windows/setup-vm.ps1`（运行一次）：检查/安装 QEMU 与 edk2 固件，把 `config/vm-config.default.json`
  复制为 `build/vm/vm-config.json`（8 GiB 内存、8 vCPU、64 GiB 磁盘），创建客户机磁盘，运行主机检查，并在桌面与
  开始菜单添加 **macOS VM** 快捷方式。它从不请求管理员权限，也从不开启 Windows 功能。支持 `-SkipInstall`、
  `-NoShortcuts`、`-NoLaunch`、`-ForceDisk`。
- `tools/vm/windows/macos-vm.ps1`：一个小窗口，包含 **Start VM**、**Stop VM**、**Refresh status**、
  **Open VM folder**、**Setup...**、**Check host**、**Create disk**、**Diagnostics**。虚拟机在独立的 QEMU 显示
  窗口中运行；磁盘仍是 `build\vm\disk\` 下的单个文件。
- `config/vm-config.default.json`：提交到仓库的默认虚拟机描述（内容与 `gen-vm-config.py` 输出相同，有单元测试）。
  Windows 安装不需要 Python。

它做不到的事：在带 virtio 的 k27 内核集合存在之前启动 macOS（2.3 节）。窗口可以打开、检查并准备虚拟机，并在缺少
客户机启动包时明确提示。

## 3. 第一阶段——仓库审计

上游启动链：出厂 Insyde UEFI → UniXNU.efi → DarwinBoot.efi → XNU（EL1，Gunyah 在 EL2）→ 原生 kext + Apple kext。
上游只在 Lenovo Yoga Slim 7x（83ED，X1E-78-100，32 GB）验证，另有 10 核 X1P-64-100 / 16 GB 的可选配置。

### 3.1 发现的 Lenovo 专属假设

| 领域 | 文件 | 假设 | ASUS 实际情况 | 处理方式 |
| --- | --- | --- | --- | --- |
| 根节点 compatible | `build_x1e_adt.py` | `lenovo,yoga-slim7x` | 内核 DTS：`asus,vivobook-s15` | 主板 JSON `root_compatible` |
| HID 键盘/触控板 | `build_x1e_adt.py` | 同在 I2C1 `0xB80000`：键盘 `0x3A`（GPIO 67）、触控板 `0x2C`（GPIO 3）、描述符寄存器 `0x20` | 键盘在 i2c5 `0xB94000` `0x3A` GPIO 67 寄存器 `0x01`；触控板在 i2c0 `0xB80000` `0x15` GPIO 3 寄存器 `0x01` | 主板 JSON `i2c_hid` |
| 触摸屏 | `build_x1e_adt.py`、`native-input` | Goodix `0x14` 在 I2C9 `0xA80000`，GPIO 51 | S5507QA 无触摸屏 | `touchscreen: null`，`x1e-touch-native=0` |
| 显示面板 | `X1EDpuTiming.h`、`X1EGopDisplay.cpp`、`X1EBacklight.h` | Samsung ATNA45DC02-0，2944×1840，60↔90 Hz 时序切换，严格 hsync/vpw 指纹 | Samsung ATNA56AC03-0，2880×1620，mdss_dp3 上 60/120 Hz | `X1E_ASUS_PANEL=1`：2880×1620 指纹，仅公布启动刷新率，切换时序直接失败关闭 |
| 固件目录 | `X1EAdspPas.h`、`X1EFastRpcStd.h`、`X1EFastRpcCore.c`、`X1ECdspService.cpp`、`X1ECdspPas.h`、`X1EVpu33Engine.h`、`build-kc-x1e.sh` | `/private/var/firmware/qcom/x1e80100/LENOVO/83ED` 及 `/lib/firmware/.../LENOVO/83ED` | Linux 使用 `ASUSTeK/vivobook-s15`；优先 Windows miTaray 的 ADSP（Linux 备注） | `X1E_FW_BOARD_REL` 宏，取自主板 JSON |
| 音频 | `X1EAudioEngine.h`、`native-audio` | 四扬声器、Yoga SoundWire/端口映射、Yoga DT 的麦克风偏置、Yoga 拓扑文件 | 2× WSA8845（swr0）+ WCD9385（swr1/swr2），DMIC 在 MIC BIAS3，拓扑 `X1E80100-ASUS-Vivobook-S15-tplg.bin` | **未移植**；ASUS 菜单保持音频关闭 |
| EC / 温控 / 风扇 | `X1EGopDisplay.cpp` 中的 `X1EYogaEC.h` | 通过 I2C5 读取 Lenovo EC 风扇 | ASUS EC 在 `0xB94000` 地址 `0x76`，`hid-asus-ec` / `0x20` 温度上报，`0x23` 待机；停止上报会复位 | **未移植**；Lenovo EC 代码仅在对应启动参数下生效，ASUS 上不要启用 |
| USB4 / Type-C | `native-usb4`、`X1ETypecDp.h` | 3 个 USB4 口及 Lenovo retimer/端口映射 | 2 个 USB4（usb_1_ss0/ss1）、HDMI 经 Parade PS185（usb_1_ss2）、PS8830 retimer 在 i2c3/i2c7 | **未移植**；`X1E_USB4=0`，ASUS 菜单无 USB4 参数 |
| Wi-Fi / 蓝牙 | `X1EWifi`、`native-bt`、`stage5-wifi` | WCN7850 + Lenovo board data / GPIO 使能 | 同为 WCN7850（PCI `17cb:1107`，UART14 3.15 Mbaud）；board 文件与 GPIO 使能不同（TLMM 117/116，i2c5 EC） | 基本通用；**推断**，需实机测试 |
| NVMe | `native-nvme` | 标签 "WD PC SN740"；白名单来自 machine.env | Micron 2400（`1344:5413`） | 控制器流程通用；标签仅显示；需实机测试 |
| GPU | `native-gpu`、`build-kc-x1e.sh` | ZAP 取自 Lenovo 目录；32 GB 使用 `x1e-gpu-va-gib=7` | ZAP `qcdxkmsuc8380.mbn` 取自 ASUS 目录；16 GB 用 `x1e-gpu-va-gib=4` | 主板 JSON + ASUS 配置 |
| 内存 | `SOC_PROFILES`、DarwinBoot 窗口 | 32 GiB 高区内存；8 GiB 窗口；2 GiB `<4 GiB` 保留给 Wi-Fi DMA | 16 GiB 总量，假定 14 GiB 高区内存 | `x1e-78-100-16g` 配置 |
| SoC 标识字符串 | `build_x1e_adt.py` | Lenovo 产品名、DRAM 厂商 "Samsung" | — | 实机板保留（仅显示）；VM 使用 QEMU/`RAM` |

### 3.2 通用 Snapdragon X Elite 组件（原样复用）

XNU 补丁（`patches/xnu-x1e/` 与 `ArmCpu`/`ArmDTPlatform`）、UniXNU/DarwinBoot 启动链、GPU 初始化流程（GMU、CP ring、
SMMU、页表）、ADSP/CDSP/VPU PAS 流程、GENI I2C HID 框架、DWC3 xHCI、WCN7850 数据通路、PCIe/NVMe 流程、
RPMh/SMEM/GLINK/QRTR 辅助代码、`ml_get_cpu_number()` CPU 拓扑检测以及 macOS 27 兼容补丁。

### 3.3 硬件依赖映射

| 依赖 | Lenovo 83ED（上游） | ASUS S5507QA（本次移植） | 虚拟机（QEMU virt） |
| --- | --- | --- | --- |
| ACPI 表/方法 | 出厂 Insyde UEFI、Lenovo 表；kext 使用 DT 事实而非 ACPI | ASUS Insyde UEFI；用 `collect-diagnostics.sh` 采集 | 由 QEMU + edk2 提供；客户机 ADT 单独生成 |
| UEFI 启动配置 | 出厂 UEFI，一次性 `BootNext`，ESP `EFI/UniXNU` | 相同流程；通过 `X1E_BOOT_CFG` 安装 `unixnu.asus.toml` | edk2 AArch64 固件 `-bios`，引导客户机磁盘上的 ESP |
| 内存布局 | 高区 30 GiB @ `0x880000000`，8 GiB 窗口，2 GiB 低区保留 | 高区 14 GiB @ `0x880000000`（推断），4 GiB 窗口，2 GiB 低区保留 | 内存 @ `0x40000000`，8 GiB，4 GiB 窗口，`vmm-present=1` |
| PCIe 枚举 | pcie6a 上的 NVMe，pcie4 上的 WCN7850 | Linux DT 中为相同控制器；地址/PERST 不同 | 无 PCIe 直通；virtio-blk/net |
| GPU 固件/初始化 | linux-firmware 的 GMU/SQE，ZAP 取自 `LENOVO/83ED` | ZAP 取自 `ASUSTeK/vivobook-s15`，流程相同 | **不可用**；仅 CPU 渲染 |
| 显示面板 / EDID | ATNA45DC02 2944×1840 60/90 Hz，DPU 时序切换 | ATNA56AC03 2880×1620 60/120 Hz，**时序未采集** | virtio-gpu / ramfb，CPU Metal |
| 音频编解码 / DSP | Yoga WSA 布局、拓扑、四扬声器 | 2× WSA8845 + WCD9385，DMIC bias3；ASUS 拓扑 | **不可用**；VM 配置无音频设备 |
| Wi-Fi / 蓝牙 | WCN7850，Lenovo board data | WCN7850，ASUS board data | 无物理射频；仅 `virtio-net` 用户态 NAT |
| USB 控制器 | DWC3 xHCI + 3 个 USB4 口 | DWC3 + 2 个 USB4 口 + HDMI 桥 | QEMU xHCI + USB HID；无 USB4 |
| 存储 | WD SN740 NVMe | Micron 2400 NVMe | 磁盘文件上的 virtio-blk |
| 电源管理 | DVFS、经 ADSP 读电池、S2Idle 补丁 | 相同路径；仅 S2Idle（Linux 上深度睡眠会复位 ASUS） | 无电池/ADSP；由 QEMU 提供 ACPI 睡眠 |
| 温度传感器 | TSENS、Lenovo EC 风扇 | TSENS 通用；**ASUS EC 风扇上报未实现** | QEMU `virt` 温度占位 |
| 睡眠/唤醒/关机 | 上游睡眠未验证 | ASUS 上需要 EC 待机握手；未验证 | QEMU 关机可用；macOS 睡眠未测 |

## 4. 兼容性矩阵

图例：✅ 上游仅在 Lenovo 验证 · 🔧 本次移植已实现，ASUS 实机未测 · ⏳ 推断/需实机采集 · ❌ 虚拟机不可用。

### 4.1 ASUS S5507QA 实机

| 组件 | 状态 | 依据/限制 |
| --- | :---: | --- |
| CPU（12 个 Oryon 核心、3 簇） | 🔧 | 复用上游 CPU 支持；`x1e-78-100-16g` 配置，8P+4E |
| 内存映射（16 GB） | ⏳ | 14 GiB 高区内存取自上游 16 GB 配置的假设；用 `/proc/iomem` 与 ADT 日志核对 |
| UEFI 启动（UniXNU/DarwinBoot） | 🔧 | 启动菜单已生成并检查；ASUS UEFI 启动仅在 Lenovo 验证过 |
| ADT / 主板标识 | 🔧 | ADT 已生成并检查：ASUS compatible、HID、蓝牙节点 |
| 键盘 / 触控板 | ⏳ | I2C HID 拓扑来自主线 Linux DTS；无 macOS 测试 |
| 触摸屏 | ❌ | 该型号没有；已禁用 |
| 显示（2880×1620，60 Hz 启动模式） | ⏳ | 帧缓冲预计使用 GOP 尺寸；**在采集时序前不支持切换、不支持 120 Hz** |
| 亮度 / 环境光 / 原彩 | ⏳ | Lenovo 面板假设，可能与 ASUS 不符 |
| GPU / Metal（Adreno X1-85） | ⏳ | 复用上游 GPU 驱动与 `x1e-gpu-va-gib=4`、ASUS ZAP 路径；**未验证**，且无 ASUS 面板时序支持 |
| NVMe / APFS | ⏳ | NVMe 流程通用；Micron 2400 未在 macOS 上测试 |
| USB 2/3（Type-A） | ⏳ | 上游 xHCI；端口映射与 Lenovo 不同 |
| USB4 / 雷电 / HDMI | ❌ | 未移植（ASUS 使用不同 retimer 与 HDMI 桥） |
| Wi-Fi（WCN7850） | ⏳ | 同型号芯片；ASUS board data/GPIO 未测；默认 ASUS 菜单关闭 |
| 蓝牙 | ⏳ | 同 WCN7850 UART；默认 ASUS 菜单关闭 |
| 音频（扬声器、麦克风、耳机） | ❌ | ASUS SoundWire/编解码布局未移植；保持音频参数关闭 |
| 电池 / 充电上限 | ⏳ | 经 ADSP；取决于 ASUS ADSP 固件加载 |
| 温控 / 风扇 | ❌ | ASUS EC 协议未实现；**不要**运行 Lenovo EC 代码 |
| 摄像头（OV02C10） | ⏳ | ASUS 有该摄像头；驱动需 ASUS DT 采集 |
| NPU / CDSP | ⏳ | CDSP 流程通用，固件目录已移植；仅 26C60 |
| 睡眠 / 唤醒 | ⏳ | 需要 ASUS EC 待机握手；Linux 上深度睡眠会导致复位 |
| Apple 服务 / App Store | ⏳ | 与上游限制相同 |

### 4.2 Windows 11 ARM64 虚拟机

| 组件 | 状态 | 说明 |
| --- | :---: | --- |
| QEMU 机器/配置生成 | ✅（仅配置） | `gen-vm-config.py` 已测试；启动脚本在此未执行 |
| WHPX 加速 | ⏳ | 需要 Windows 11 24H2 build 26100 + 2025 年 4/5 月更新 + "Windows Hypervisor Platform" 功能 |
| TCG 后备 | ⏳ | 始终可用；CPU 为慢速软件模拟 |
| edk2 UEFI 固件启动 | ⏳ | 标准 QEMU `-bios edk2-aarch64-code.fd`；此处未运行 |
| 虚拟机中的 UniXNU/DarwinBoot | 🔧 | 启动包布局与检查已实现；未启动过 |
| macOS 客户机内核（virtio k27 KC） | ❌ / 未完成 | **缺少产物**：上游裸机构建无法产出 |
| 显示 | ⏳ | virtio-gpu / ramfb，软件渲染 |
| 原生 Adreno GPU / Metal 加速 | ❌ | 本虚拟机设计下不可能 |
| 虚拟化 GPU 加速 | ❌ | XNU virtio 路径与 QEMU/主机驱动均不支持 |
| 存储 | ⏳ | virtio-blk raw 磁盘文件 |
| 网络 | ⏳ | `virtio-net` 用户态 NAT（主机回环 SSH 转发 2222→22） |
| 音频 / 蓝牙 / Wi-Fi 射频 / 摄像头 / NPU | ❌ | 本配置未模拟这些设备 |

## 5. ASUS 移植实现

### 5.1 主板与配置档案

- `config/boards/*.json`：每个主板一个文件。`lenovo-yoga-slim-7x-83ed.json` 精确复现上游数值；
  `asus-vivobook-s15-s5507qa.json` 保存 ASUS 数值，每个推断字段带 `source` 说明；`vm-aarch64-virt.json` 描述 QEMU virt。
- `config/profiles/*.env`：机器级默认值。ASUS 配置设置 `X1E_SOC=x1e-78-100-16g`、`X1E_GPU_VA_GIB=4`、
  `X1E_BOOT_CFG=config/unixnu.asus.toml`、`X1E_PANEL_VARIANT=asus-atna56ac03`。
- Lenovo 默认保持不变：不设置 `X1E_BOARD` / `X1E_PROFILE` 时，所有脚本使用 Lenovo 配置与 `config/unixnu.toml`。
- `tools/stage1-kernel/build_x1e_adt.py --board <id> --soc <id>` 生成 ADT；旧参数（`--soc x1e80100-83ed`、
  `--soc x1p-64-100-16g`、各类覆盖值）仍可用。

### 5.2 ASUS 专属数值（来源）

- 根节点 compatible `asus,vivobook-s15`：Linux v7.3.6 `x1e80100-asus-vivobook-s15.dts` / `x1-asus-vivobook-s15.dtsi`。
- 面板：Samsung ATNA56AC03-0，2880×1620，60/120 Hz（ASUS 规格页、notebookcheck 评测、Linux DTS
  `samsung,atna56ac03` / `atna33xc20`）。
- 键盘：i2c5 `0xB94000`，地址 `0x3A`，HID 描述符寄存器 `0x01`，GPIO 67，HID ID `0B05:4543`（DTS + omarchy issue #17473）。
- 触控板：i2c0 `0xB80000`，地址 `0x15`，描述符寄存器 `0x01`，GPIO 3（DTS）。
- 固件目录：`ASUSTeK/vivobook-s15`（Linux DTS 固件名 + Linux 维护者备注；Linux 接受的是 Windows ADSP 副本）。
- EC：i2c5 `0xB94000` 地址 `0x76`，`hid-asus-ec` 特性报告，温度上报 `0x20`，待机 `0x23`（Linux 社区成果；**未在 kext 中实现**）。

### 5.3 kext 改动（小范围、按主板门控）

- `tools/stage1-kc/native-board/X1EBoardConfig.h`：`X1E_FW_BOARD_REL`、派生的 `X1E_FW_MACOS_ROOT` /
  `X1E_FW_DSP_DIR`、`X1E_ASUS_PANEL`、面板尺寸。默认值即 Lenovo 数值。
- 六处固件路径改用 `X1E_FW_MACOS_ROOT`，不再写死 `LENOVO/83ED`；`build-kc-x1e.sh` 从 `$X1E_GPU_ZAP_LINUX` 读取
  ZAP，并传入板级宏（`X1E_KEXT_DEFINES_BOARD`）与 `-I tools/stage1-kc/native-board`。
- `X1EDpuTiming.h`：`X1E_ASUS_PANEL=1` 时预期有效尺寸 2880×1620，刷新率列表只公布固件启动模式，切换时序以
  `panel-profile-timings-unverified` 失败关闭。Lenovo 路径不变（`X1E_ASUS_PANEL=0`）。
- **未改动：** GPU 初始化、CPU 初始化、XNU 补丁、ADT 格式、UniXNU/DarwinBoot。没有重写 CPU 或 GPU。

### 5.4 仍需在 ASUS 上完成的工作

1. ASUS 面板时序（60/120 Hz 的 hsync/vsync/blanking、背光路径、PCC）：在 Linux 下抓取 eDP 寄存器后替换失败关闭检查。
2. AudioReach 板级数据（2× WSA8845 + WCD9385、SoundWire 映射、DMIC bias3、ASUS 拓扑）：从 ASUS Linux DT 移植。
3. ASUS EC（风扇上报、待机握手、热键、键盘背光）。**安全提醒：** Linux 上停止温度上报 2–3 分钟且未待机会使
   该笔记本复位。没有恢复方案不要在 macOS 中尝试 EC 写入。
4. ASUS I2C HID 描述符细节、触控板精度设置、Fn 热键。
5. USB4/HDMI（Parade PS185 桥、PS8830 retimer）——暂不处理。
6. 经 ADSP 的电池/充电上限；Wi-Fi board data 与蓝牙共存。

## 6. 16 GB 内存方案

| 项目 | 数值 | 原因 |
| --- | --- | --- |
| 实机采用的高区内存 | 14 GiB @ `0x880000000`（`dram_size 0x380000000`） | 与上游 16 GB X1P 配置一致；低区 2 GiB 不采用，留给 32 位 Wi-Fi DMA 池与固件（ASUS 上为推断，需核对） |
| DarwinBoot 窗口 | 4 GiB（ASUS 菜单项 / `X1E_WINDOW_GIB`），Lenovo 的 KC 默认 8 GiB 保持 | 更小窗口提高在 16 GB 上获得连续高区内存分配的机会 |
| GPU 每客户端 VA 配额 | `x1e-gpu-va-gib=4` | 与上游 16 GB 指引一致；`>=6` 会启用面向 32 GB 的 2 GiB 缓冲上限 |
| GPU 共享内存 | 通过正常 iOSurface/BO 路径使用系统内存；本次移植不请求额外固定预留 | 避免固定预留挤占 16 GB 系统 |
| 虚拟机客户机内存 | 默认 8 GiB（允许 4–11 GiB） | 在 16 GB 笔记本上给 Windows 11 与 QEMU 留 ≥5 GiB；生成器拒绝 12 GiB |
| 虚拟机 vCPU | 8 | 给主机留出核心；必须与 VM ADT（8 个 MPIDR）一致 |
| 虚拟机磁盘 | 64 GiB raw 文件 | NTFS 上稀疏，写入后才占空间；容纳 macOS 27 与应用 |
| 交换空间建议 | 保持 macOS 默认，不要关闭 | 未增加 GPU VA 或额外预留时，内存压力接近 16 GB 实机 |

原则：不要为"省内存"低于以上默认值；先在实机上用 `vm_stat`、`sysctl hw.memsize_usable`、`memory_pressure` 测量。

## 7. 构建与自动化

### 7.1 ASUS 实机构建（笔记本上的 Linux 或其他 aarch64 Linux）

前置条件与上游相同（`install.md` 第 1 节）：保留 Windows、aarch64 Linux（Limine/systemd-boot/GRUB）、约 60 GB
构建空间、`DVM_DIR` 中的 macOS-DroidVM、你在 Apple Silicon Mac 上按上游 4.2 节制作的 `mac.img`，以及自己从
Apple 下载的 macOS 27.3 IPSW。仓库不附带任何 Apple 文件。

```bash
# 0) 一次性生成身份与磁盘布局（仓库不保存这些信息）
tools/gen-identity.py
sudo tools/detect-disk-layout.py /dev/nvme0n1 --write

# 1) 采集 ASUS 硬件信息（Linux，可选 root），据此更新推断字段
tools/asus/collect-diagnostics.sh

# 2) 从自有 Windows 只读挂载提取 ASUS 固件，并把 ZAP 放到构建读取的位置
tools/asus/fetch-asus-firmware.sh --windows /mnt/windows-ro
sudo install -Dm644 build/fw/asus-vivobook-s15/qcdxkmsuc8380.mbn \
  /lib/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/qcdxkmsuc8380.mbn

# 3) 校验配置
python3 tools/asus/validate-profile.py --profile asus-vivobook-s15-s5507qa-x1e78-16g

# 4) 构建全部产物（UniXNU、DarwinBoot、补丁 XNU、KC、ADT、add-on）
export X1E_IPSW=/path/to/UniversalMac_27.3_26C60_Restore.ipsw
tools/asus/build-asus.sh --target native

# 5) 检查后用一次性 BootNext 部署（不改 BootOrder）
sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh
```

`build-asus.sh` 依次执行 `fetch-refs.sh`、`build-unixnu-efi.sh`、`prepare-tree.sh`、`prepare-ath12k.sh`、信任缓存，
再以 `X1E_PROFILE` 和 `X1E_BOARD` 调用 `build-kc-x1e.sh`；`--dry-run` 只打印命令。也可直接运行
`X1E_PROFILE=... tools/stage1-kc/build-kc-x1e.sh`。

### 7.2 虚拟机产物

```bash
# Linux/macOS/WSL（Python 3.11+）：VM 配置、VM ADT、可选启动包
tools/asus/build-asus.sh --target vm
# 或分步：
python3 tools/vm/gen-vm-config.py --out build/vm
tools/vm/build-vm-adt.sh --out build/vm/esp/Payloads/kc-x1e.macho.adt
X1E_VM_KC=/path/to/kc-virt.macho tools/vm/assemble-vm-bundle.sh --kc "$X1E_VM_KC"
```

Windows 11 ARM64 端（PowerShell 5.1+）。一次性安装（推荐）：

```powershell
powershell -ExecutionPolicy Bypass -File tools\vm\windows\setup-vm.ps1
# 然后打开桌面上的 "macOS VM" 快捷方式，或直接运行窗口：
powershell -STA -ExecutionPolicy Bypass -File tools\vm\windows\macos-vm.ps1
```

手动步骤（同样的脚本，逐条执行）：

```powershell
powershell -ExecutionPolicy Bypass -File tools\vm\windows\install-deps.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\check-host.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\create-vm-disk.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\launch-vm.ps1
powershell -ExecutionPolicy Bypass -File tools\vm\windows\launch-vm.ps1 -Action status
powershell -ExecutionPolicy Bypass -File tools\vm\windows\launch-vm.ps1 -Action stop
```

启动器在开启"Windows Hypervisor Platform"可选功能时使用 WHPX，否则回退到 TCG 并明确提示。支持
`-Accel whpx|tcg`、`-Display sdl|gtk|none`、`-MemoryGB`、`-QemuPath`、`-Firmware`。不修改主机 UEFI、BootOrder、
Windows 系统文件或 Windows 安装。

### 7.3 把客户机启动包写入虚拟机磁盘（Linux/WSL）

```bash
python3 tools/vm/create-guest-disk.py --mac-image /path/to/mac.img \
  --esp build/vm/esp --disk build/vm/disk/macos-vm.img --force
```

需要 `sgdisk`、GNU `dd`、`mkfs.vfat`、`mtools`。脚本先校验暂存的菜单是 VM 菜单、ADT 是 VM ADT，然后写入
p1 ESP（FAT32）、p2 APFS（mac.img 分区 2）、p3 iSC（mac.img 分区 1）。该脚本在构建环境中**未执行**
（缺少工具）；请在你的 Linux/WSL 上运行，并保留原始 `mac.img`。

## 8. 安装指南

### 8.1 ASUS 实机（Windows 11 ARM64 已就绪）

1. **准备 macOS 介质**：按 `install.md` 第 2–5 节备份（`tools/backup-boot.sh`）、缩小 Windows 留出 ≥100 GB、
   在你自己的 Apple Silicon Mac 上用 tart + xnulinux `mk-macvm-disk.sh` 制作 `mac.img`、运行 `tools/gen-identity.py`
   和 `sudo tools/detect-disk-layout.py`。信任缓存使用 **26C60** IPSW。
2. **采集 ASUS 机器信息**：在 ASUS Linux 启动中运行 `tools/asus/collect-diagnostics.sh`，把 `summary.txt`、
   `memory-cpu.txt`、`acpi/`、`device-tree.dts`、`i2c.txt`、`drm-edid.txt`、`firmware/list.txt` 与
   `config/boards/asus-vivobook-s15-s5507qa.json` 及 16 GB SoC 配置的推断值对照；如有不同，修改 JSON 并重跑测试。
3. **准备固件**（7.1 节第 2 步）。切勿提交到仓库。
4. **构建**：`tools/asus/build-asus.sh --target native`（可先 `--dry-run`）。
5. **部署**：`sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh`。会先备份 ESP、校验 SHA-256，并设置
   一次性 `BootNext`；`BootOrder` 不变。
6. **首次启动**：选择 **`macOS 27 (ASUS safe: CPU graphics, 60 Hz)`**（CPU 图形、`cpus=12`、`x1e-gpu-va-gib=4`，
   无音频/Wi-Fi/蓝牙/USB4）。预期为 verbose 日志。
7. **进入桌面后**：准备匹配的信任缓存；仅在确认不依赖 Lenovo 硬件后才安装上游指南中的用户态组件；把 ASUS 固件
   目录复制到 `/private/var/firmware/qcom/x1e80100/ASUSTeK/vivobook-s15/`；关闭 macOS 自动更新以保持与 26C60
   驱动/信任缓存匹配。
8. **第二阶段**：safe 项稳定后，先采集面板时序（Linux eDP 寄存器转储）并加入经过验证的 ASUS 时序配置，再尝试
   `macOS 27 (ASUS native GPU, 60 Hz)`。逐项验证前不要启用音频、USB4、EC 风扇或 Wi-Fi 参数。

### 8.2 Windows 11 ARM64 虚拟机（与 Windows 并存，不双系统）

1. Windows 11 ARM64 仍是唯一主机系统；在磁盘文件增长前不需要为虚拟机缩小分区。客户机磁盘是
   `build\vm\disk\` 下的 64 GiB 文件。
2. 在 Windows 上运行一次 `setup-vm.ps1`（2.4 节）。它会安装/检查 QEMU 与 edk2 固件，写入 `build\vm\vm-config.json`
   （默认 8 GiB 内存、8 vCPU、64 GiB 磁盘），创建 `build\vm\disk\macos-vm.img`，运行主机检查，并添加 **macOS VM**
   快捷方式。若 WHPX 未启用，请自行用管理员权限开启 Windows 可选功能"Windows Hypervisor Platform"并重启以获得
   硬件加速；脚本不会修改 Windows 功能，并会回退到 TCG。
3. 写入客户机启动包：在 Linux/WSL 上用 `create-guest-disk.py` 写入 `build/vm/esp` 与 `mac.img`（7.3 节），
   或用其他工具把相同文件写入 ESP。磁盘必须包含带 `EFI/UniXNU/...` 的 ESP 以及来自 `mac.img` 的 APFS + iSC 分区。
4. 从桌面上的 **macOS VM** 快捷方式（或 `macos-vm.ps1`）打开窗口，点击 **Start VM**。选择 UniXNU 菜单中的
   `macos-vm`（virtio-gpu；失败时试 `macos-vm-safe`，仅 ramfb）。显示窗口即 QEMU 窗口；串口日志在
   `build\vm\serial.log`。
5. 尽量在 macOS 内关机；必要时点击 **Stop VM**（或 `launch-vm.ps1 -Action stop`）。
6. **预期限制**：软件渲染、无 Adreno/Metal 加速、无 Wi-Fi 射频（仅 virtio-net NAT）、无蓝牙/音频/摄像头/NPU。
   由于上游仓库没有 virtio k27 KC 构建目标，只有该产物存在后第 4 步才可能成功；在此之前请把虚拟机启动视为工程任务。

### 8.3 macOS 安装介质

仓库不附带 macOS 二进制或 Apple 固件。请自行从 Apple 获取 UniversalMac 27.3（26C60）IPSW
（`ipsw download ipsw --macos --version 27.3 --urls`），用 `tools/build-trustcache.py` 生成信任缓存，并按上游安装指南
在你自己的 Apple Silicon Mac 上制作 `mac.img`。不要从第三方下载 IPSW 或镜像。

## 9. 故障排查

| 现象 | 可能原因 | 处理 |
| --- | --- | --- |
| `unknown board profile` | `X1E_BOARD`/`--board` 拼写错误 | 从 `config/boards/` 选择 id |
| `X1E_CPUS does not match` | 配置的 CPU 数与 SoC 配置不符 | 修正配置；16 GB X1E 为 12 核 |
| 缺少 `.../ASUSTeK/vivobook-s15/qcdxkmsuc8380.mbn` | 未准备 ASUS 固件 | `tools/asus/fetch-asus-firmware.sh --windows <挂载点>` 并安装 ZAP |
| 构建提示 `hosted xnu.ko is currently running` | DroidVM 托管内核在运行 | 先停止它再构建 |
| ASUS 部署后装成了 Lenovo 菜单 | 未设置 `X1E_BOOT_CFG` | `sudo X1E_BOOT_CFG=config/unixnu.asus.toml tools/deploy-esp.sh` |
| ASUS 首次启动黑屏仅见光标 | 面板/WindowServer 不匹配（与 Lenovo sRGB 问题类似） | 启动 `macos-asus-safe`；采集 eDP 时序；尝试 `X1E_ADT_GAMUT=sRGB` 重建 |
| ASUS 无 90/120 Hz 选项 | 预期：ASUS 时序切换失败关闭 | 先采集面板时序（5.4 节） |
| 无声/扬声器不响 | ASUS 音频未移植，音频参数关闭 | 不要启用 Lenovo 音频参数；按 ASUS DT 移植 SoundWire 映射 |
| EC 实验后数分钟内复位 | ASUS EC 温度上报被停止且未待机 | 重启；仅在带 `23 01` 待机握手与回滚方案时测试 EC |
| VM：找不到 `qemu-system-aarch64.exe` | 未安装 QEMU | `install-deps.ps1` 或 `-QemuPath` |
| VM：找不到 edk2 AArch64 固件 | QEMU 共享目录无固件 | 用 `-Firmware <路径>` 指定 |
| VM：`WHPX requested but ... not enabled` | 未开启 Hypervisor Platform | 开启可选功能（管理员+重启）或用 `-Accel tcg` |
| VM：客户机很慢 | 回退到 TCG | 开启 WHPX；查看 `check-host.ps1` |
| VM：早期 panic 或无显示 | 客户机 KC 缺 virtio/`AppleVirtualPlatform`，或 ADT 不匹配 | 确认 virtio k27 KC、8 CPU 的 VM ADT 与 VM 菜单 |
| VM：`guest memory ... leaves less than 5 GiB` | 16 GB 主机上客户机内存过高 | `gen-vm-config.py --memory-gib 8`（最大 11） |
| 桌面没有 "macOS VM" 快捷方式 | 未运行 `setup-vm.ps1`，或快捷方式创建失败 | 运行 `setup-vm.ps1`（或直接运行 `macos-vm.ps1`）；无需管理员 |
| `setup-vm.ps1` 提示客户机启动包未准备好 | 磁盘上还没有客户机 KC/ADT/EFI | 准备启动包并写入磁盘（2.3、7.3 节）；窗口本身无法解决 |
| VirtualBox 没有 macOS 64-bit Arm 选项 | VirtualBox Arm 主机只支持 Windows 11 与 Linux 客户机 | 预期；请使用 QEMU 虚拟机 |
| VM：`boot entry ... Snapdragon hardware flag` | VM 菜单含物理机标志 | 移除 `x1e-*` 硬件标志 |
| 诊断显示 DRAM/I2C 与配置不同 | 主板 JSON 为推断值 | 更新 `asus-vivobook-s15-s5507qa.json` 并重跑测试 |
| Lenovo 回归测试失败 | 默认主板的 ADT 输出变了 | 运行 `python3 tools/asus/test_profiles.py`；保持 Lenovo 数值精确 |

## 10. 待完成的硬件测试

ASUS Vivobook S 15 S5507QA 实机——以下全部**尚未进行**：

1. UEFI：出现 UniXNU 菜单；一次性 BootNext 后回到 Windows；ESP 备份可恢复。
2. 内存：DarwinBoot 窗口分配成功；`hw.memsize_usable`；高区内存为 0x880000000 + 14 GiB；页面采用计数。
3. CPU：12 核上线、8P+4E 调度、频率采样、TSENS 读数。
4. 显示：GOP 帧缓冲 2880×1620；背光/环境光；抓取 60 与 120 Hz 的 eDP 时序；加入验证后的时序配置再测刷新率
   切换；外接 USB-C 显示（未实现）。
5. GPU：从 `ASUSTeK/vivobook-s15` 加载 ZAP、GMU/CP 初始化、Metal 桌面、4 GiB GPU VA、16 GB 下的显存压力。
6. 输入：键盘、精确触控板手势、Fn 热键（热键需要 ASUS EC 工作）。
7. 存储：内置 Micron NVMe 采用、APFS 读写白名单范围、日志环。
8. USB：Type-A、Type-C 的 USB2/USB3 模式、HDMI（未移植）、USB4（未移植）。
9. Wi-Fi / 蓝牙：board data、WPA2/WPA3、蓝牙配对。
10. 音频：移植 AudioReach 数据后的扬声器、麦克风、耳机孔。
11. 电池：充电、健康度、80% 限制、充电上限 sysctl；ADSP 固件选择（Windows 副本 vs 打包副本）。
12. 温控/风扇：ASUS EC 上报与待机握手——仅在准备好复位恢复后进行。
13. 睡眠/唤醒：仅 s2idle；确认不复位；检查 EC 待机。
14. 摄像头 OV02C10；NPU/CDSP；VPU 视频编解码。
15. Windows 11 ARM64 上的虚拟机：`setup-vm.ps1`（依赖、磁盘、快捷方式）、`macos-vm.ps1` 窗口（启动/停止/状态）、
    `check-host.ps1`、QEMU 以 WHPX 与 TCG 启动、edk2 引导至 UniXNU，然后在 virtio k27 KC 存在后验证 macOS 启动、
    virtio-gpu 桌面、磁盘 I/O、关机、主机稳定性与内存压力。

## 11. 回滚与恢复

### 11.1 ASUS 实机安装

- **动手前**：`sudo tools/backup-boot.sh`（ESP + GPT + UEFI 项 + `RESTORE.md`）；把文件夹复制到笔记本之外；
  暂停 BitLocker；保持 Windows 可启动。
- **启动保护**：`deploy-esp.sh` 只设置一次性 `BootNext`，从不修改 `BootOrder`。macOS 不能启动时关机重启或在
  固件启动菜单（F12）选择 Windows，下次启动即回到 Windows。
- **ESP 回滚**：`deploy-esp.sh` 每次写入前把 `EFI/UniXNU` 备份到 `build/esp-backup/`。恢复命令：
  `sudo python3 tools/update.py rollback esp --config config/unixnu.asus.toml --esp <ESP> --execute`
  （去掉 `--execute` 为预览），或手动把 `build/esp-backup/UniXNU-*` 复制回 `<ESP>/EFI/UniXNU`。没有 Linux 时可从
  Windows 或 live USB 挂载 ESP 后复制。
- **分区回滚**：macOS 只位于新增的 APFS 与 iSC 分区。在 Windows 磁盘管理中删除这两个分区即可把空间还给 Windows；
  Windows 分区、ESP 与 GPT 项不会被本项目改动。
- **固件**：本仓库脚本不写固件分区，也不写 `BootNext`/`BootOrder` 以外的 NVRAM 变量。若怀疑固件设置，请在 ASUS
  固件设置中恢复默认值后启动 Windows。
- **切勿**在没有 live Linux USB 与备份文件夹的情况下在 ASUS 上做 EC 实验。

### 11.2 虚拟机

- 停止虚拟机（窗口中的 **Stop VM** 或 `launch-vm.ps1 -Action stop`），删除 `build\vm\`（或仅
  `build\vm\disk\macos-vm.img`）。Windows、启动项与系统文件均未改动；如不再需要，删除桌面与开始菜单的两个
  "macOS VM" 快捷方式并卸载 QEMU。除此之外没有卸载步骤。
- 若开启 WHPX 后主机不稳定，用 `-Accel tcg` 启动，或关闭你自己开启的"Windows Hypervisor Platform"功能。
- 删除前保留 `build\vm\vm-config.json` 与 `serial.log`；它们是唯一的状态。

## 12. 工程日志

- **2026-12-24 — 审计。** 克隆上游（`eaa3489`，623 个文件），阅读 README、架构、安装指南、ADT 生成器、KC 构建
  脚本与 kext 头文件；整理 Lenovo 假设（3.1 节）与虚拟化方案（第 2 节）。
- **2026-12-24 — 回归基线。** 用固定 `os.urandom` 替换捕获 Lenovo ADT 确定性哈希（默认 `5322c278…`，KC `009e9002…`）。
- **2026-12-24 — 主板层。** 新增主板 JSON、配置档案、`board_profiles.py`、`--board`/`--soc` 与 `x1e-78-100-16g`；
  HID、蓝牙、根 compatible 与面板字符串改为数据驱动。复核 Lenovo ADT：逐字节一致。
- **2026-12-24 — kext 板级宏。** 新增 `X1EBoardConfig.h`；替换六处硬编码 Lenovo 固件路径；新增 `X1E_ASUS_PANEL`
  失败关闭门控；`build-kc-x1e.sh` 接入板级宏与 ZAP 路径；Lenovo 默认不变。
- **2026-12-24 — 菜单与工具。** 新增 `config/unixnu.asus.toml`（每个菜单项 ≤750 字节，`x1e-gpu-va-gib=4`）与
  `config/unixnu.vm.toml`（无硬件标志）、配置校验器、ASUS 构建入口、固件提取、Linux 诊断、回滚说明。
- **2026-12-24 — 虚拟机工具。** 新增带内存/CPU/标志保护的配置生成器、VM ADT 构建、启动包组装、客户机磁盘写入，
  以及 Windows PowerShell 脚本（install-deps、check-host、create-vm-disk、launch-vm、collect-diagnostics）。
- **2026-12-24 — 静态验证。** `tools/asus/test_profiles.py`：15/15 通过（Lenovo 回归、ASUS/VM ADT、配置检查、
  启动参数长度、VM 内存预算与标志保护、启动包组装、头文件编译检查）。所有新脚本 `bash -n` 与 `py_compile` 通过。
  未运行：完整 kext 构建、QEMU、PowerShell、客户机磁盘写入、ASUS 实机。
- **2026-12-24 — 文档。** 本指南的英文、简体中文与繁体中文版本。

- **2026-12-24 — VirtualBox 调研与虚拟机桌面应用。** 核查 VirtualBox 7.2（Arm64 Windows 主机为实验性；arm64 客户机
  仅限 Windows 11 与 Linux，不支持 macOS arm64——手册与 issue #442）、VMware Workstation（无 Windows arm64 版本）、
  reims-vgpu/reims-ctl 与 Reims-Go（开箱即用的 QEMU `vmapple` + Ambrosia + 虚拟 GPU macOS 虚拟机管理器；支持
  Apple 芯片、arm64 Linux 与 x86-64 Windows，不支持 Windows arm64）。结论：本机仍只有 QEMU 一条路。新增
  `config/vm-config.default.json`（`host.vm_dir` 改为相对路径）、`tools/vm/windows/setup-vm.ps1` 与
  `tools/vm/windows/macos-vm.ps1`。用 pwsh 做了 PowerShell 语法检查（并修复了 `check-host.ps1` 中 `$build:` 的
  字符串错误）；此处无 Windows 主机，安装脚本与窗口未实际执行。测试：18/18 通过（无 pwsh 时跳过语法测试）。

**后续步骤（按顺序）：**

1. 在 ASUS 笔记本上运行 `collect-diagnostics.sh`；更新主板/SoC 数值；重跑测试。
2. 在 ASUS Linux 上构建，用你的 IPSW 生成 26C60 信任缓存，部署并启动 `macos-asus-safe`，记录串口/ADT 日志
   （第 10 节第 1–4、7、15 项）。
3. 抓取 ASUS 面板时序并实现验证过的时序配置；之后再报告显示/GPU 进展。
4. 用 DroidVM/xnulinux 工具链产出带 virtio 的 k27 内核集合（缺失的虚拟机产物），用 WHPX 测试 QEMU 启动。
   备选：当 reims-vgpu/Ambrosia 方案（自有固件 + 虚拟 GPU）支持 Windows arm64 主机时采用它。
5. 移植 ASUS 音频与 EC 数据（需恢复方案），必要时再处理 USB4/HDMI。

## 13. 资料来源

- 上游：<https://github.com/sqlsec/Snapdragon-Hackintosh>（README、docs/en/architecture.md、docs/en/install.md、
  tools/*）。致谢与许可证保持不变（`NOTICE`、`LICENSE`）。
- QEMU WHPX 文档（arm64 支持与 Windows 11 24H2 最低更新）：<https://www.qemu.org/docs/master/system/whpx.html>
- QEMU 构建平台/加速器：<https://www.qemu.org/docs/master/about/build-platforms.html>
- VirtualBox 7.2 手册（Windows 11 Arm 实验性主机、Arm 主机限制、主机/客户机矩阵）：
  <https://www.virtualbox.org/manual/topics/installation.html>、
  <https://virtualbox.org/manual/topics/Introduction.html#host-guest-matrix>；
  VirtualBox 7.2 发行说明（Windows on Arm 主机）：
  <https://docs.oracle.com/en/virtualization/virtualbox/7.2/relnotes/relnotes-rn-features.html>；
  "can't run macOS on non-Apple hardware"（issue #442）：<https://github.com/VirtualBox/virtualbox/issues/442>
- reims-vgpu（QEMU `vmapple` + Ambrosia 固件 + Vulkan 虚拟 GPU 的 macOS 客户机；主机列表见 `crates/reims-ctl/src/host.rs`）：
  <https://github.com/steelbrain/reims-vgpu>
- Reims-Go（reims-vgpu 的 Windows x86-64 桌面应用）：<https://github.com/Nwflower/Reims-Go>
- HackintARM（在 QEMU virt 上启动 VMApple 内核集合；显示设备仍未完成）：<https://github.com/HackSucks/HackintARM>
- Arm 上的 Hyper-V 安装指南（Windows 11 22H2+）：<https://learn.arm.com/install-guides/hyper-v>
- Hyper-V DDA/GPU-P 适用范围（Windows Server 主机、Windows 客户机）：
  <https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/plan/plan-for-gpu-acceleration-in-windows-server>
- ASUS Vivobook S 15（S5507）规格：<https://www.asus.com/laptops/for-home/vivobook/asus-vivobook-s-15-s5507/techspec/>
- Linux 主线 ASUS 设备树（v7.3.6）：`x1e80100-asus-vivobook-s15.dts`、`x1-asus-vivobook-s15.dtsi`、`hamoa.dtsi`
- ASUS S5507QA Linux 硬件记录与修复：<https://github.com/omacom/omarchy/issues/17473>
- 面板识别：<https://www.notebookcheck.net/Asus-Vivobook-S-15-OLED-review-A-new-age-of-laptops-with-the-new-Snapdragon-X-Elite.849575.0.html>
