# macos-vm.ps1 - desktop window for the Snapdragon Hackintosh ASUS VM (QEMU on Windows 11 ARM64).
# One window to start, stop, prepare and check the VM. It only calls the scripts in this folder;
# it needs no administrator rights and changes no Windows settings.
#Requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$winDir = Join-Path $repoRoot "tools\vm\windows"
$vmDir = Join-Path $repoRoot "build\vm"
$pidFile = Join-Path $vmDir "vm.pid"
$defaultConfig = Join-Path $repoRoot "config\vm-config.default.json"
$configPath = Join-Path $vmDir "vm-config.json"
$script:logBox = $null

# WinForms needs an STA thread (PowerShell 7 defaults to MTA). Restart once, hidden, when needed.
if ([System.Threading.Thread]::CurrentThread.GetApartmentState() -ne [System.Threading.ApartmentState]::STA) {
    $restartArgs = '-NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $PSCommandPath + '"'
    Start-Process -FilePath "powershell.exe" -ArgumentList $restartArgs | Out-Null
    exit 0
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

function Add-Log {
    param([string]$Text)
    if ($null -eq $script:logBox) { return }
    $stamp = Get-Date -Format "HH:mm:ss"
    $script:logBox.AppendText("[$stamp] $Text`r`n")
}

function Get-VmProcess {
    if (-not (Test-Path $pidFile)) { return $null }
    try {
        $vmId = [int](Get-Content $pidFile -Raw).Trim()
        $p = Get-Process -Id $vmId -ErrorAction SilentlyContinue
        if ($p -and $p.ProcessName -like "qemu-system-aarch64*") { return $p }
    } catch { }
    return $null
}

function Get-Config {
    if (-not (Test-Path $configPath)) {
        if (-not (Test-Path $defaultConfig)) { throw "Missing $defaultConfig" }
        New-Item -ItemType Directory -Force -Path $vmDir | Out-Null
        Copy-Item -Force $defaultConfig $configPath
        Add-Log "Copied default VM config to $configPath"
    }
    return (Get-Content $configPath -Raw | ConvertFrom-Json)
}

function Invoke-VmScript {
    param([string]$Name, [string[]]$ScriptArgs = @())
    $path = Join-Path $winDir $Name
    if (-not (Test-Path $path)) {
        Add-Log "Missing script: $path"
        return 1
    }
    $shown = $Name
    if ($ScriptArgs.Count -gt 0) { $shown = $shown + " " + ($ScriptArgs -join " ") }
    Add-Log ("> " + $shown)
    $output = ""
    $code = 1
    try {
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $path @ScriptArgs 2>&1 | Out-String
        $code = $LASTEXITCODE
        if ($null -eq $code) { $code = 0 }
    } catch {
        $output = $_.Exception.Message
        $code = 1
    }
    if ($output.Trim().Length -gt 0) { Add-Log $output.TrimEnd() }
    if ($code -ne 0) { Add-Log "Exit code $code." }
    return $code
}

function Update-Status {
    $p = Get-VmProcess
    if ($p) {
        $statusLabel.Text = "VM running (QEMU PID " + $p.Id + ")"
        $statusLabel.ForeColor = [System.Drawing.Color]::DarkGreen
    } else {
        $statusLabel.Text = "VM stopped"
        $statusLabel.ForeColor = [System.Drawing.Color]::DimGray
    }
}

function Start-Vm {
    $cfg = Get-Config
    $disk = Join-Path $vmDir ($cfg.qemu.disk.path -replace "/", "\")
    if (-not (Test-Path $disk)) {
        Add-Log "No guest disk yet. Click 'Create disk' first (Setup does this for you)."
        return
    }
    [void](Invoke-VmScript -Name "launch-vm.ps1" -ScriptArgs @("-Action", "start"))
    Update-Status
}

function Stop-Vm {
    [void](Invoke-VmScript -Name "launch-vm.ps1" -ScriptArgs @("-Action", "stop"))
    Update-Status
}

function Create-Disk {
    $sizeGb = 64
    try {
        $cfg = Get-Config
        $sizeGb = [int]$cfg.qemu.disk.size_gib
    } catch { }
    [void](Invoke-VmScript -Name "create-vm-disk.ps1" -ScriptArgs @("-SizeGB", [string]$sizeGb))
    Update-Status
}

function Check-Host {
    [void](Invoke-VmScript -Name "check-host.ps1")
}

function Run-Diagnostics {
    [void](Invoke-VmScript -Name "collect-diagnostics.ps1")
}

function Refresh-Status {
    [void](Invoke-VmScript -Name "launch-vm.ps1" -ScriptArgs @("-Action", "status"))
    Update-Status
}

function Open-VmFolder {
    if (-not (Test-Path $vmDir)) { New-Item -ItemType Directory -Force -Path $vmDir | Out-Null }
    Start-Process -FilePath "explorer.exe" -ArgumentList ('"' + $vmDir + '"') | Out-Null
}

function Run-Setup {
    $setup = Join-Path $winDir "setup-vm.ps1"
    if (-not (Test-Path $setup)) {
        Add-Log "Missing script: $setup"
        return
    }
    $setupArgs = '-NoProfile -ExecutionPolicy Bypass -File "' + $setup + '"'
    Start-Process -FilePath "powershell.exe" -ArgumentList $setupArgs | Out-Null
    Add-Log "Setup opened in a separate window. It installs QEMU if needed and creates the disk and shortcuts."
}

# ---- window ----------------------------------------------------------------------
$form = New-Object System.Windows.Forms.Form
$form.Text = "macOS VM (QEMU) - Snapdragon Hackintosh ASUS VM"
$form.ClientSize = New-Object System.Drawing.Size(680, 450)
$form.StartPosition = "CenterScreen"
$form.MinimumSize = New-Object System.Drawing.Size(620, 380)
$form.Font = New-Object System.Drawing.Font("Segoe UI", 9)

function Add-Button {
    param([string]$Text, [int]$X, [int]$Y, [int]$W = 104, [scriptblock]$OnClick)
    $b = New-Object System.Windows.Forms.Button
    $b.Text = $Text
    $b.Location = New-Object System.Drawing.Point($X, $Y)
    $b.Size = New-Object System.Drawing.Size($W, 30)
    $b.Add_Click($OnClick)
    $form.Controls.Add($b)
}

$statusLabel = New-Object System.Windows.Forms.Label
$statusLabel.Location = New-Object System.Drawing.Point(14, 92)
$statusLabel.Size = New-Object System.Drawing.Size(640, 22)
$statusLabel.Text = "Checking..."
$form.Controls.Add($statusLabel)

$script:logBox = New-Object System.Windows.Forms.TextBox
$script:logBox.Multiline = $true
$script:logBox.ReadOnly = $true
$script:logBox.ScrollBars = [System.Windows.Forms.ScrollBars]::Vertical
$script:logBox.Location = New-Object System.Drawing.Point(12, 122)
$script:logBox.Size = New-Object System.Drawing.Size(656, 316)
$script:logBox.Anchor = [System.Windows.Forms.AnchorStyles]::Top -bor [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right -bor [System.Windows.Forms.AnchorStyles]::Bottom
$script:logBox.BackColor = [System.Drawing.Color]::White
$script:logBox.Font = New-Object System.Drawing.Font("Consolas", 9)
$form.Controls.Add($script:logBox)

Add-Button -Text "Start VM" -X 12 -Y 12 -W 112 -OnClick { Start-Vm }
Add-Button -Text "Stop VM" -X 130 -Y 12 -W 96 -OnClick { Stop-Vm }
Add-Button -Text "Refresh status" -X 232 -Y 12 -W 112 -OnClick { Refresh-Status }
Add-Button -Text "Open VM folder" -X 350 -Y 12 -W 118 -OnClick { Open-VmFolder }
Add-Button -Text "Setup..." -X 12 -Y 48 -W 96 -OnClick { Run-Setup }
Add-Button -Text "Check host" -X 114 -Y 48 -W 96 -OnClick { Check-Host }
Add-Button -Text "Create disk" -X 216 -Y 48 -W 100 -OnClick { Create-Disk }
Add-Button -Text "Diagnostics" -X 322 -Y 48 -W 100 -OnClick { Run-Diagnostics }

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 2000
$timer.Add_Tick({ Update-Status })
$form.Add_Shown({ $timer.Start() })
$form.Add_FormClosed({ $timer.Stop() })

Update-Status
Add-Log "VM folder: $vmDir"
try {
    [void](Get-Config)
} catch {
    Add-Log ("Config: " + $_.Exception.Message)
}
Add-Log "Use Setup for a one-time install (QEMU, disk, shortcut). Start opens the QEMU window."
$kc = Join-Path $vmDir "esp\EFI\UniXNU\Payloads\kc-x1e.macho"
if (-not (Test-Path $kc)) {
    Add-Log "NOTE: the guest boot bundle is not staged in build\vm\esp yet. The VM window can start, but macOS cannot boot until the virtio k27 Kernel Collection is on the disk (docs section 2.3)."
}

[void]$form.ShowDialog()
