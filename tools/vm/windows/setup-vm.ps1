# setup-vm.ps1 - one-time setup of the macOS VM on Windows 11 ARM64, like installing a normal VM app.
# It installs/verifies QEMU + edk2 firmware (install-deps.ps1), seeds build\vm\vm-config.json from
# config\vm-config.default.json, creates the guest disk (create-vm-disk.ps1), runs the host check,
# and adds a "macOS VM" shortcut to the Desktop and the Start Menu that opens macos-vm.ps1.
# It does not enable Windows features, change boot settings or modify Windows system files.
#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$SkipInstall,
    [switch]$NoShortcuts,
    [switch]$NoLaunch,
    [int]$SizeGB = 64,
    [switch]$ForceDisk
)

$ErrorActionPreference = "Continue"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$winDir = $PSScriptRoot
$vmDir = Join-Path $repoRoot "build\vm"
$gui = Join-Path $winDir "macos-vm.ps1"

function Fail {
    param([string]$Message)
    Write-Host ("FAIL: " + $Message)
    exit 1
}
function Step {
    param([string]$Title)
    Write-Host ""
    Write-Host ("== " + $Title + " ==")
}

Write-Host "macOS VM setup (QEMU on Windows 11 ARM64)"
Write-Host "Repository: $repoRoot"
if ($env:PROCESSOR_ARCHITECTURE -ne "ARM64") {
    Write-Host "WARN: this host is $env:PROCESSOR_ARCHITECTURE, not ARM64. The VM targets Windows 11 ARM64."
}

# ---- 1. QEMU + firmware ---------------------------------------------------------
Step "1/5 QEMU and UEFI firmware"
$deps = Join-Path $winDir "install-deps.ps1"
if (-not (Test-Path $deps)) { Fail "missing $deps" }
$depsArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $deps)
if ($SkipInstall) { $depsArgs += "-SkipInstall" }
& powershell.exe @depsArgs | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { Fail "QEMU or edk2 firmware is missing. Fix the problem above and run setup again." }

# ---- 2. VM config ----------------------------------------------------------------
Step "2/5 VM configuration"
$cfgPath = Join-Path $vmDir "vm-config.json"
$defaultCfg = Join-Path $repoRoot "config\vm-config.default.json"
New-Item -ItemType Directory -Force -Path $vmDir | Out-Null
if (-not (Test-Path $cfgPath)) {
    if (-not (Test-Path $defaultCfg)) { Fail "missing $defaultCfg" }
    Copy-Item -Force $defaultCfg $cfgPath
    Write-Host "OK: wrote default VM config: $cfgPath (8 GiB RAM, 8 vCPUs, 64 GiB disk)"
} else {
    Write-Host "OK: existing VM config kept: $cfgPath"
}

# ---- 3. Guest disk ---------------------------------------------------------------
Step "3/5 Guest disk"
$diskScript = Join-Path $winDir "create-vm-disk.ps1"
if (-not (Test-Path $diskScript)) { Fail "missing $diskScript" }
$diskArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $diskScript, "-SizeGB", [string]$SizeGB)
if ($ForceDisk) { $diskArgs += "-Force" }
& powershell.exe @diskArgs | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { Fail "could not create the guest disk." }

# ---- 4. Host check ---------------------------------------------------------------
Step "4/5 Host check"
$checkScript = Join-Path $winDir "check-host.ps1"
if (Test-Path $checkScript) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $checkScript | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        Write-Host "WARN: the host check reported a problem (see above). The VM window will show the same text."
    }
} else {
    Write-Host "WARN: missing $checkScript; skipped host check."
}

# ---- 5. Shortcuts ----------------------------------------------------------------
Step "5/5 Desktop and Start Menu shortcut"
if ($NoShortcuts) {
    Write-Host "Skipped shortcuts (-NoShortcuts)."
} else {
    try {
        $ps = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
        if (-not (Test-Path $ps)) { $ps = "powershell.exe" }
        $shortcutArgs = '-NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $gui + '"'
        $shell = New-Object -ComObject WScript.Shell
        $targets = @()
        $desktop = [Environment]::GetFolderPath("Desktop")
        if ($desktop) { $targets += (Join-Path $desktop "macOS VM.lnk") }
        $programs = [Environment]::GetFolderPath("Programs")
        if ($programs) { $targets += (Join-Path $programs "macOS VM.lnk") }
        foreach ($lnk in $targets) {
            $sc = $shell.CreateShortcut($lnk)
            $sc.TargetPath = $ps
            $sc.Arguments = $shortcutArgs
            $sc.WorkingDirectory = $repoRoot
            $sc.IconLocation = "$env:SystemRoot\System32\shell32.dll,0"
            $sc.Description = "Start the macOS VM (QEMU)"
            $sc.Save()
            Write-Host "OK: shortcut: $lnk"
        }
        $shell = $null
    } catch {
        Write-Host ("WARN: could not create shortcuts: " + $_.Exception.Message)
        Write-Host ("      Start the window directly: powershell -STA -ExecutionPolicy Bypass -File `"" + $gui + "`"")
    }
}

# ---- Guest boot bundle note ------------------------------------------------------
Write-Host ""
$kc = Join-Path $vmDir "esp\EFI\UniXNU\Payloads\kc-x1e.macho"
if (Test-Path $kc) {
    Write-Host "OK: guest boot bundle is staged in build\vm\esp."
} else {
    Write-Host "WARN: the guest boot bundle is not staged in build\vm\esp yet."
    Write-Host "      The QEMU window can start, but macOS will not boot until a virtio-capable k27"
    Write-Host "      Kernel Collection is built and written to the disk (docs section 2.3)."
}

Write-Host ""
Write-Host "Setup finished. Start the VM from the 'macOS VM' desktop shortcut, or run:"
Write-Host ('  powershell -STA -ExecutionPolicy Bypass -File "' + $gui + '"')
if (-not $NoLaunch -and (Test-Path $gui)) {
    $launchArgs = '-NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $gui + '"'
    Start-Process -FilePath "powershell.exe" -ArgumentList $launchArgs | Out-Null
}
exit 0
