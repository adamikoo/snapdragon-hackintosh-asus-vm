# create-vm-disk.ps1 - create the empty guest disk file for the VM (a normal file under build\vm\disk).
# No VHDX, no Hyper-V switch, no host changes. Uses qemu-img when available, else a sparse NTFS file.
# The macOS guest image (mac.img from the install guide) is written into this file separately;
# see tools/vm/create-guest-disk.sh and docs/en/asus-s5507qa-vm.md section 5.
#Requires -Version 5.1
[CmdletBinding()]
param(
    [int]$SizeGB = 64,
    [string]$Path = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
if (-not $Path) { $Path = Join-Path $repoRoot "build\vm\disk\macos-vm.img" }
if ($SizeGB -lt 32) { throw "SizeGB must be at least 32 (macOS 27 plus apps). 64 is the default." }
if ($SizeGB -gt 400) { throw "SizeGB $SizeGB is too large for a typical laptop SSD." }

$dir = Split-Path -Parent $Path
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

if (Test-Path $Path) {
    if (-not $Force) {
        $len = (Get-Item $Path).Length
        Write-Host "Guest disk already exists: $Path ($([math]::Round($len / 1GB, 2)) GiB). Use -Force to recreate it (this destroys the guest)."
        exit 0
    }
    Remove-Item -Force $Path
}

$qemuImg = $null
$cmd = Get-Command "qemu-img.exe" -ErrorAction SilentlyContinue
$localImg = Join-Path $repoRoot "build\vm\qemu\qemu-img.exe"
if ($cmd) { $qemuImg = $cmd.Source }
elseif (Test-Path $localImg) { $qemuImg = $localImg }
elseif (Test-Path "C:\Program Files\qemu\qemu-img.exe") { $qemuImg = "C:\Program Files\qemu\qemu-img.exe" }

if ($qemuImg) {
    & $qemuImg create -f raw $Path "${SizeGB}G"
    if ($LASTEXITCODE -ne 0) { throw "qemu-img create failed with exit code $LASTEXITCODE" }
} else {
    # Logical-length file. NTFS does not allocate clusters for unwritten data, so this is sparse in practice.
    $bytes = [int64]$SizeGB * 1GB
    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try { $fs.SetLength($bytes) } finally { $fs.Close() }
}

$fi = Get-Item $Path
Write-Host ("OK: created guest disk {0} ({1} GiB)" -f $fi.FullName, [math]::Round($fi.Length / 1GB, 2))
Write-Host ""
Write-Host "Next: put the guest boot bundle and macOS partitions on this disk."
Write-Host "  Linux/WSL: tools/vm/create-guest-disk.sh --mac-image <mac.img> --esp build/vm/esp --disk <this file> --force"
Write-Host "  Then start the VM: tools/vm/windows/launch-vm.ps1"
exit 0
