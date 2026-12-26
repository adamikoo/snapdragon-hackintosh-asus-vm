# install-deps.ps1 - install or verify the two VM dependencies on Windows ARM64:
#   1. QEMU for Windows (aarch64)      2. edk2 AArch64 UEFI firmware
# Uses winget for QEMU. Does not enable Windows features, change boot settings or touch system files.
#Requires -Version 5.1
[CmdletBinding()]
param([switch]$SkipInstall)

$ErrorActionPreference = "Continue"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
Write-Host "Snapdragon Hackintosh ASUS VM - dependency setup"

if ($env:PROCESSOR_ARCHITECTURE -ne "ARM64") {
    Write-Host "WARNING: this host is $env:PROCESSOR_ARCHITECTURE, not ARM64. The VM targets Windows 11 ARM64."
}

function Find-Qemu {
    $c = Get-Command "qemu-system-aarch64.exe" -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }
    $local = Join-Path $repoRoot "build\vm\qemu\qemu-system-aarch64.exe"
    if (Test-Path $local) { return $local }
    $p = "C:\Program Files\qemu\qemu-system-aarch64.exe"
    if (Test-Path $p) { return $p }
    return $null
}
function Find-Firmware {
    $list = @(
        (Join-Path $repoRoot "build\vm\qemu\share\edk2-aarch64-code.fd"),
        (Join-Path $repoRoot "build\vm\qemu\share\QEMU_EFI.fd"),
        "C:\Program Files\qemu\share\edk2-aarch64-code.fd",
        "C:\Program Files\qemu\share\QEMU_EFI.fd",
        (Join-Path $repoRoot "build\vm\firmware\edk2-aarch64-code.fd")
    )
    foreach ($p in $list) { if (Test-Path $p) { return $p } }
    return $null
}

$qemu = Find-Qemu
if (-not $qemu) {
    if ($SkipInstall) {
        Write-Host "FAIL: QEMU is not installed and -SkipInstall was given."
        exit 1
    }
    $winget = Get-Command "winget.exe" -ErrorAction SilentlyContinue
    if (-not $winget) {
        Write-Host "FAIL: winget is not available. Install QEMU for Windows ARM64 manually and add qemu-system-aarch64.exe to PATH."
        Write-Host "      https://www.qemu.org/download/#windows"
        exit 1
    }
    Write-Host "Installing QEMU with winget (SoftwareFreedomConservancy.QEMU)..."
    & winget install --id SoftwareFreedomConservancy.QEMU -e --accept-source-agreements --accept-package-agreements
    if ($LASTEXITCODE -ne 0) {
        Write-Host "FAIL: winget install returned $LASTEXITCODE. Install QEMU for Windows manually, then re-run this script."
        exit 1
    }
    $env:Path = [Environment]::GetEnvironmentVariable("Path", "Machine") + ";" + [Environment]::GetEnvironmentVariable("Path", "User") + ";" + $env:Path
    $qemu = Find-Qemu
}
if (-not $qemu) {
    Write-Host "FAIL: QEMU installed but qemu-system-aarch64.exe was not found. Open a new terminal, or pass -QemuPath to launch-vm.ps1."
    exit 1
}
Write-Host "OK: QEMU: $qemu"
try { & $qemu --version | Select-Object -First 1 | ForEach-Object { Write-Host "    $_" } } catch { }

$fw = Find-Firmware
if (-not $fw) {
    Write-Host "WARN: edk2 AArch64 firmware not found."
    Write-Host "      The QEMU Windows package normally ships it as share\edk2-aarch64-code.fd."
    Write-Host "      If it is missing, copy edk2-aarch64-code.fd (or QEMU_EFI.fd) from a QEMU/AAVMF install"
    Write-Host "      or build the edk2 ArmVirtQemu firmware, then place it in build\vm\firmware\ and"
    Write-Host "      pass -Firmware <path> to launch-vm.ps1 (or regenerate the VM config)."
} else {
    Write-Host "OK: firmware: $fw"
}

Write-Host ""
Write-Host "Next steps:"
Write-Host "  powershell -ExecutionPolicy Bypass -File tools/vm/windows/check-host.ps1"
Write-Host "  powershell -ExecutionPolicy Bypass -File tools/vm/windows/create-vm-disk.ps1"
exit 0
