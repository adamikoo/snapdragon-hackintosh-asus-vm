# launch-vm.ps1 - start, stop or inspect the Snapdragon Hackintosh ASUS VM under QEMU on Windows 11 ARM64.
# The VM uses one disk file (build\vm\disk\macos-vm.img) and isolated devices. Nothing on the host is modified.
#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet("start", "stop", "status")]
    [string]$Action = "start",
    [string]$ConfigPath = "",
    [ValidateSet("auto", "whpx", "tcg")]
    [string]$Accel = "auto",
    [ValidateSet("sdl", "gtk", "none", "config")]
    [string]$Display = "config",
    [int]$MemoryGB = 0,
    [string]$QemuPath = "",
    [string]$FirmwarePath = "",
    [string[]]$ExtraArgs = @()
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
if (-not $ConfigPath) { $ConfigPath = Join-Path $repoRoot "build\vm\vm-config.json" }
if (-not (Test-Path $ConfigPath)) {
    throw "Missing VM config $ConfigPath. Run: python tools/vm/gen-vm-config.py"
}
$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
$vmDir = Join-Path $repoRoot "build\vm"
$pidFile = Join-Path $vmDir "vm.pid"

function Get-RunningVm {
    if (-not (Test-Path $pidFile)) { return $null }
    $id = [int](Get-Content $pidFile -Raw).Trim()
    $p = Get-Process -Id $id -ErrorAction SilentlyContinue
    if ($p -and $p.ProcessName -like "qemu-system-aarch64*") { return $p }
    return $null
}

if ($Action -eq "status") {
    $p = Get-RunningVm
    if ($p) {
        Write-Host "VM running: PID $($p.Id), started $($p.StartTime)"
        Write-Host "Serial log: $(Join-Path $vmDir $cfg.qemu.serial)"
        exit 0
    }
    Write-Host "VM is not running."
    exit 0
}

if ($Action -eq "stop") {
    $p = Get-RunningVm
    if (-not $p) { Write-Host "VM is not running."; exit 0 }
    Write-Host "Stopping VM PID $($p.Id) (guest is not shut down gracefully; use macOS Shut Down when possible)."
    Stop-Process -Id $p.Id -Force
    Remove-Item -Force $pidFile -ErrorAction SilentlyContinue
    exit 0
}

# ---- start ---------------------------------------------------------------------
$p = Get-RunningVm
if ($p) {
    Write-Host "VM is already running: PID $($p.Id). Use -Action stop first, or -Action status."
    exit 1
}

# Locate QEMU
$cands = @()
if ($QemuPath) { $cands += $QemuPath }
$c = Get-Command "qemu-system-aarch64.exe" -ErrorAction SilentlyContinue
if ($c) { $cands += $c.Source }
$cands += (Join-Path $repoRoot "build\vm\qemu\qemu-system-aarch64.exe")
$cands += "C:\Program Files\qemu\qemu-system-aarch64.exe"
$qemu = $cands | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $qemu) {
    throw "qemu-system-aarch64.exe not found. Run tools/vm/windows/install-deps.ps1 or pass -QemuPath."
}

# Locate firmware
$fwCands = @()
if ($FirmwarePath) { $fwCands += $FirmwarePath }
$fwCands += (Join-Path $repoRoot "build\vm\qemu\share\edk2-aarch64-code.fd")
$fwCands += (Join-Path $repoRoot "build\vm\qemu\share\QEMU_EFI.fd")
$fwCands += (Join-Path $repoRoot "build\vm\firmware\edk2-aarch64-code.fd")
$fwCands += $cfg.qemu.firmware_candidates
$fwCands += "C:\Program Files\qemu\share\edk2-aarch64-code.fd"
$fw = $fwCands | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $fw) {
    throw "edk2 AArch64 firmware not found. Pass -Firmware <path to edk2-aarch64-code.fd>. See docs/en/asus-s5507qa-vm.md section 4."
}

# Locate disk
$disk = Join-Path $vmDir ($cfg.qemu.disk.path -replace "/", "\")
if (-not (Test-Path $disk)) {
    throw "Guest disk missing: $disk. Run tools/vm/windows/create-vm-disk.ps1 and put the guest bundle on it."
}

# Accelerator selection
$whpxEnabled = $false
try {
    $f = Get-CimInstance Win32_OptionalFeature -Filter "Name='HypervisorPlatform'" -ErrorAction Stop
    if ($f -and $f.InstallState -eq 1) { $whpxEnabled = $true }
} catch { }
$useAccel = $Accel
if ($Accel -eq "auto") { if ($whpxEnabled) { $useAccel = "whpx" } else { $useAccel = "tcg" } }
if ($useAccel -eq "whpx" -and -not $whpxEnabled) {
    if ($Accel -eq "whpx") { throw "WHPX requested but the 'Windows Hypervisor Platform' feature is not enabled. Enable it (admin, reboot) or use -Accel tcg." }
    $useAccel = "tcg"
}
if ($useAccel -eq "tcg") {
    Write-Host "NOTE: using TCG (software CPU emulation). Expect a slow guest. Enable 'Windows Hypervisor Platform' for WHPX acceleration."
}

$memGib = if ($MemoryGB -gt 0) { $MemoryGB } else { [int]($cfg.qemu.memory_mib / 1024) }
$displayMode = if ($Display -eq "config") { $cfg.qemu.display } else { $Display }
$serialLog = Join-Path $vmDir $cfg.qemu.serial
if (Test-Path $serialLog) { Copy-Item -Force $serialLog "$serialLog.prev" }

$accelArg = if ($useAccel -eq "tcg") { "tcg,thread=multi" } else { "whpx" }
$qargs = @(
    "-M", ("virt," + $cfg.qemu.machine_options),
    "-cpu", $cfg.qemu.cpu,
    "-smp", [string]$cfg.qemu.smp,
    "-m", [string]($memGib * 1024),
    "-accel", $accelArg
)
$qargs += @(
    "-bios", $fw,
    "-drive", ("file=" + ($disk -replace "\\", "/") + ",if=none,id=blk0,format=raw,cache=writeback"),
    "-device", "virtio-blk-pci,drive=blk0,bootindex=1",
    "-device", "virtio-gpu-pci",
    "-device", "virtio-tablet-pci",
    "-device", "virtio-keyboard-pci",
    "-device", "virtio-rng-pci",
    "-netdev", "user,id=net0,hostfwd=tcp:127.0.0.1:2222-:22",
    "-device", "virtio-net-pci,netdev=net0",
    "-device", "qemu-xhci",
    "-device", "usb-kbd",
    "-device", "usb-tablet",
    "-name", $cfg.qemu.name,
    "-rtc", $cfg.qemu.rtc,
    "-serial", ("file:" + ($serialLog -replace "\\", "/")),
    "-monitor", "none",
    "-display", $displayMode
)
if ($ExtraArgs.Count -gt 0) { $qargs += $ExtraArgs }

$argLine = ($qargs | ForEach-Object { if ($_ -match "\s") { '"' + $_ + '"' } else { $_ } }) -join " "
Write-Host "Starting VM: $memGib GiB RAM, $($cfg.qemu.smp) vCPUs, accelerator $useAccel"
Write-Host "Disk: $disk"
Write-Host "QEMU: $qargs"
$proc = Start-Process -FilePath $qemu -ArgumentList $argLine -WorkingDirectory $vmDir -PassThru
Start-Sleep -Seconds 1
if ($proc.HasExited) {
    throw "QEMU exited immediately (code $($proc.ExitCode)). Check the command above and the serial log: $serialLog"
}
Set-Content -Path $pidFile -Value $proc.Id -Encoding ASCII
Write-Host "VM started: PID $($proc.Id)"
Write-Host "Serial log: $serialLog"
Write-Host "Stop with: powershell -ExecutionPolicy Bypass -File tools/vm/windows/launch-vm.ps1 -Action stop"
exit 0
