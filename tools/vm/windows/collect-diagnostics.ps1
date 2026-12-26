# collect-diagnostics.ps1 - read-only collection of Windows 11 ARM64 host and device facts.
# The main use is to support the ASUS Vivobook S 15 port and the VM setup. No admin needed for most parts.
# Output: build\diagnostics\windows-host-<timestamp>.txt and .json (contains no serial numbers or keys).
#Requires -Version 5.1
[CmdletBinding()]
param([string]$OutDir = "")

$ErrorActionPreference = "Continue"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
if (-not $OutDir) { $OutDir = Join-Path $repoRoot "build\diagnostics" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$txtPath = Join-Path $OutDir "windows-host-$stamp.txt"
$jsonPath = Join-Path $OutDir "windows-host-$stamp.json"

$data = [ordered]@{ collected_at = (Get-Date -Format s); sections = [ordered]@{} }
$lines = New-Object System.Collections.Generic.List[string]
function Add-Section {
    param([string]$Name, [scriptblock]$Body)
    $lines.Add("") | Out-Null
    $lines.Add("===== $Name =====") | Out-Null
    try {
        $result = & $Body 2>&1 | Out-String
        $data.sections[$Name] = ($result.Trim())
        $lines.Add($result.Trim()) | Out-Null
    } catch {
        $data.sections[$Name] = "ERROR: $($_.Exception.Message)"
        $lines.Add("ERROR: $($_.Exception.Message)") | Out-Null
    }
}

$lines.Add("Snapdragon Hackintosh ASUS - Windows host diagnostics")
$lines.Add("Collected: $(Get-Date -Format s)")

Add-Section "os" {
    $os = Get-CimInstance Win32_OperatingSystem
    "Caption: $($os.Caption)"
    "Version: $($os.Version)  Build: $($os.BuildNumber)  Arch: $($os.OSArchitecture)"
    "ProcessArch: $env:PROCESSOR_ARCHITECTURE"
    "SystemDrive: $env:SystemDrive"
    (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion" | Select-Object ProductName, DisplayVersion, CurrentBuild, UBR | Format-List | Out-String).Trim()
}
Add-Section "computer" {
    Get-CimInstance Win32_ComputerSystem | Select-Object Manufacturer, Model, SystemFamily, TotalPhysicalMemory, NumberOfLogicalProcessors | Format-List | Out-String
    Get-CimInstance Win32_BIOS | Select-Object Manufacturer, SMBIOSBIOSVersion, ReleaseDate | Format-List | Out-String
    Get-CimInstance Win32_BaseBoard | Select-Object Manufacturer, Product, Version | Format-List | Out-String
}
Add-Section "cpu" {
    Get-CimInstance Win32_Processor | Select-Object Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, Architecture | Format-List | Out-String
}
Add-Section "memory" {
    $os = Get-CimInstance Win32_OperatingSystem
    "TotalVisibleMemory: {0:N0} MiB  FreePhysical: {1:N0} MiB  TotalVirtual: {2:N0} MiB" -f ($os.TotalVisibleMemorySize / 1KB), ($os.FreePhysicalMemory / 1KB), ($os.TotalVirtualMemorySize / 1KB)
}
Add-Section "virtualization-features" {
    foreach ($n in @("HypervisorPlatform", "Microsoft-Hyper-V-All", "VirtualMachinePlatform", "Containers-DisposableClientVM")) {
        try {
            $f = Get-CimInstance Win32_OptionalFeature -Filter "Name='$n'" -ErrorAction Stop
            "{0}: {1}" -f $n, $(if ($f.InstallState -eq 1) { "Enabled" } else { "Disabled" })
        } catch { "{0}: Unknown" -f $n }
    }
}
Add-Section "qemu" {
    $c = Get-Command "qemu-system-aarch64.exe" -ErrorAction SilentlyContinue
    if ($c) { "Path: $($c.Source)"; (& $c.Source --version 2>&1 | Select-Object -First 2) } else { "qemu-system-aarch64.exe not found on PATH" }
    $p = "C:\Program Files\qemu\qemu-system-aarch64.exe"
    if (Test-Path $p) { "Program Files QEMU: $p"; (& $p --version 2>&1 | Select-Object -First 2) }
}
Add-Section "firmware-files" {
    foreach ($p in @("C:\Program Files\qemu\share\edk2-aarch64-code.fd", "C:\Program Files\qemu\share\QEMU_EFI.fd", (Join-Path $repoRoot "build\vm\firmware\edk2-aarch64-code.fd"))) {
        if (Test-Path $p) { $i = Get-Item $p; "FOUND $($i.FullName) ($($i.Length) bytes)" } else { "missing $p" }
    }
}
Add-Section "gpu-display" {
    Get-CimInstance Win32_VideoController | Select-Object Name, PNPDeviceID, DriverVersion, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate | Format-List | Out-String
}
Add-Section "key-devices" {
    foreach ($cls in @("Net", "Bluetooth", "SCSIAdapter", "USB", "USB4HostRouter", "Bluetooth", "Keyboard", "HIDClass", "Mouse", "Battery", "Camera", "MEDIA", "AudioEndpoint", "System")) {
        $dev = Get-PnpDevice -Class $cls -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq "OK" } | Select-Object FriendlyName, InstanceId
        if ($dev) { "-- $cls"; $dev | Sort-Object FriendlyName | ForEach-Object { "  {0} | {1}" -f $_.FriendlyName, $_.InstanceId } }
    }
}
Add-Section "uefi-boot-entries" {
    & bcdedit.exe /enum firmware 2>&1 | Out-String
}
Add-Section "disk-space" {
    Get-PSDrive -PSProvider FileSystem | Select-Object Name, @{n = "UsedGB"; e = { [math]::Round($_.Used / 1GB, 1) } }, @{n = "FreeGB"; e = { [math]::Round($_.Free / 1GB, 1) } } | Format-Table -AutoSize | Out-String
}
Add-Section "vm-artifacts" {
    $vm = Join-Path $repoRoot "build\vm"
    if (Test-Path $vm) { Get-ChildItem -Recurse -Depth 2 $vm | Select-Object FullName, Length, LastWriteTime | Format-Table -AutoSize | Out-String } else { "build\vm does not exist yet" }
}

$lines | Set-Content -Path $txtPath -Encoding UTF8
$data | ConvertTo-Json -Depth 6 | Set-Content -Path $jsonPath -Encoding UTF8
Write-Host "Wrote $txtPath"
Write-Host "Wrote $jsonPath"
Write-Host "Review the files before sharing: the boot-entry list can contain disk and volume identifiers."
exit 0
