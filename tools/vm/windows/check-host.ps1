# check-host.ps1 - read-only check of a Windows 11 ARM64 host for the Snapdragon Hackintosh VM.
# Checks: architecture, Windows build, virtualisation features, QEMU, edk2 firmware, RAM, free disk.
# Makes no changes. Exit code 1 when a required item is missing.
#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ConfigPath = "",
    [string]$QemuPath = "",
    [string]$FirmwarePath = ""
)

$ErrorActionPreference = "Continue"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
if (-not $ConfigPath) { $ConfigPath = Join-Path $repoRoot "build\vm\vm-config.json" }
$outDir = Join-Path $repoRoot "build\diagnostics"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$report = Join-Path $outDir "host-check.txt"

$script:Failures = New-Object System.Collections.Generic.List[string]
$script:Warnings = New-Object System.Collections.Generic.List[string]
function Write-Check {
    param([string]$Status, [string]$Message)
    Write-Host ("[{0}] {1}" -f $Status, $Message)
}
function Add-Failure { param([string]$m) $script:Failures.Add($m) | Out-Null; Write-Check "FAIL" $m }
function Add-Warning { param([string]$m) $script:Warnings.Add($m) | Out-Null; Write-Check "WARN" $m }
function Add-Ok { param([string]$m) Write-Check " OK " $m }

Write-Host "Snapdragon Hackintosh ASUS VM - host check"
Write-Host "Repository: $repoRoot"

# --- OS / architecture ---------------------------------------------------------
$os = Get-CimInstance Win32_OperatingSystem
$arch = $env:PROCESSOR_ARCHITECTURE
if ($arch -eq "ARM64") { Add-Ok "Architecture ARM64" } else { Add-Failure "Architecture is $arch, expected ARM64 (the VM uses an ARM64 guest on an ARM64 host)" }
$build = [int]$os.BuildNumber
if ($build -ge 26100) { Add-Ok "Windows build $build ($($os.Caption) $($os.Version))" }
else { Add-Warning "Windows build ${build}: QEMU WHPX on ARM64 needs Windows 11 24H2 build 26100 with the April/May 2025 updates; TCG fallback still works (slow)" }

# --- virtualisation features ----------------------------------------------------
function Get-FeatureState {
    param([string]$Name)
    try {
        $f = Get-CimInstance Win32_OptionalFeature -Filter "Name='$Name'" -ErrorAction Stop
        if ($f -and $f.InstallState -eq 1) { return "Enabled" }
        if ($f) { return "Disabled" }
    } catch { }
    return "Unknown"
}
$whpx = Get-FeatureState "HypervisorPlatform"
$hyperv = Get-FeatureState "Microsoft-Hyper-V-All"
if ($whpx -eq "Enabled") { Add-Ok "Windows Hypervisor Platform (WHPX) is enabled (hardware acceleration available to QEMU)" }
elseif ($whpx -eq "Disabled") { Add-Warning "Windows Hypervisor Platform is disabled. QEMU falls back to TCG (software CPU, slow). To enable: optional feature 'Windows Hypervisor Platform' (needs admin and a reboot)" }
else { Add-Warning "Could not read the Windows Hypervisor Platform feature state; launch-vm.ps1 will try WHPX and fall back to TCG" }
Write-Host ("     Hyper-V feature: {0}" -f $hyperv)

# --- QEMU -----------------------------------------------------------------------
$candidates = @()
if ($QemuPath) { $candidates += $QemuPath }
$cmd = Get-Command "qemu-system-aarch64.exe" -ErrorAction SilentlyContinue
if ($cmd) { $candidates += $cmd.Source }
$candidates += (Join-Path $repoRoot "build\vm\qemu\qemu-system-aarch64.exe")
$candidates += "C:\Program Files\qemu\qemu-system-aarch64.exe"
$qemu = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if ($qemu) {
    Add-Ok "QEMU found: $qemu"
    try { $ver = (& $qemu --version 2>&1 | Select-Object -First 1); Write-Host ("     {0}" -f $ver) } catch { }
} else {
    Add-Failure "qemu-system-aarch64.exe not found. Run tools/vm/windows/install-deps.ps1 or pass -QemuPath"
}

# --- firmware -------------------------------------------------------------------
$fwCandidates = @()
if ($FirmwarePath) { $fwCandidates += $FirmwarePath }
if (Test-Path $ConfigPath) {
    $cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
    foreach ($c in $cfg.qemu.firmware_candidates) { $fwCandidates += $c }
} else {
    Add-Warning "VM config not generated yet: $ConfigPath. Run: python tools/vm/gen-vm-config.py"
}
$fwCandidates += (Join-Path $repoRoot "build\vm\qemu\share\edk2-aarch64-code.fd")
$fwCandidates += (Join-Path $repoRoot "build\vm\qemu\share\QEMU_EFI.fd")
$fwCandidates += (Join-Path $repoRoot "build\vm\firmware\edk2-aarch64-code.fd")
$fwCandidates += "C:\Program Files\qemu\share\edk2-aarch64-code.fd"
$fwCandidates += "C:\Program Files\qemu\share\QEMU_EFI.fd"
$fw = $fwCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if ($fw) { Add-Ok "edk2 AArch64 firmware found: $fw" }
else { Add-Failure "edk2 AArch64 firmware (edk2-aarch64-code.fd) not found in the QEMU share directory. See docs/en/asus-s5507qa-vm.md section 4" }

# --- memory ---------------------------------------------------------------------
$ramGib = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
$freeGib = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
Write-Host ("     Host RAM: {0} GiB total, {1} GiB free" -f $ramGib, $freeGib)
$guestGib = 8
if (Test-Path $ConfigPath) {
    $cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
    $guestGib = [math]::Round($cfg.qemu.memory_mib / 1024, 1)
}
if ($ramGib -ge 15) { Add-Ok ("Host RAM {0} GiB supports a {1} GiB guest" -f $ramGib, $guestGib) }
else { Add-Warning "Host RAM is $ramGib GiB; a $guestGib GiB guest is tight. Use --memory-gib 4 for gen-vm-config.py" }
if ($freeGib -lt ($guestGib + 1)) { Add-Warning "Only $freeGib GiB RAM is free now; close apps before starting a $guestGib GiB guest" }

# --- disk -----------------------------------------------------------------------
$drive = (Split-Path -Qualifier $repoRoot)
$disk = Get-PSDrive -Name ($drive.TrimEnd(":")) -ErrorAction SilentlyContinue
if ($disk) {
    $freeDisk = [math]::Round($disk.Free / 1GB, 1)
    if ($freeDisk -ge 70) { Add-Ok "Free space on ${drive}: $freeDisk GiB" }
    elseif ($freeDisk -ge 40) { Add-Warning "Free space on ${drive}: $freeDisk GiB. A 64 GiB guest disk needs about 64 GiB" }
    else { Add-Failure "Free space on ${drive}: $freeDisk GiB. Free at least 70 GiB for a 64 GiB guest disk" }
}
$diskFile = Join-Path $repoRoot "build\vm\disk\macos-vm.img"
if (Test-Path $diskFile) { Add-Ok "Guest disk present: $diskFile" } else { Add-Warning "Guest disk not created yet: $diskFile (run tools/vm/windows/create-vm-disk.ps1)" }

# --- summary --------------------------------------------------------------------
$lines = @("Snapdragon Hackintosh ASUS VM host check", "Date: $(Get-Date -Format s)", "Result: $(if ($script:Failures.Count) { 'FAIL' } else { 'PASS' })")
$lines += $script:Failures | ForEach-Object { "FAIL: $_" }
$lines += $script:Warnings | ForEach-Object { "WARN: $_" }
$lines | Set-Content -Path $report -Encoding UTF8
Write-Host ""
Write-Host "Report: $report"
if ($script:Failures.Count -gt 0) {
    Write-Host "Host check failed with $($script:Failures.Count) problem(s)."
    exit 1
}
Write-Host "Host check passed ($($script:Warnings.Count) warning(s))."
exit 0
