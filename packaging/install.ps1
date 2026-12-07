<#
.SYNOPSIS
  One-time setup for the Windows USB gamepad rumble bridge.

.DESCRIPTION
  1. Downloads and installs the ViGEmBus driver (the actual kernel driver
     that creates virtual Xbox 360 controllers; signed by Nefarius).
     Requires administrator approval (UAC prompt).
  2. Downloads and installs the HidHide driver (signed by Nefarius) and
     configures it to HIDE the physical gamepad from every application
     except RumbleBridge.exe itself — the Windows equivalent of
     EVIOCGRAB + unlink in the Android bridge. Games then only ever see
     the virtual Xbox controller.
  3. Builds RumbleBridge.exe (Release, single folder publish).
  4. Optionally registers a logon Scheduled Task so the bridge starts
     automatically every time you log in — then plugging the pad in at
     any moment makes it appear as an Xbox 360 controller.

.PARAMETER NoAutoStart
  Skip the Scheduled Task registration.
#>
[CmdletBinding()]
param([switch]$NoAutoStart)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root 'src\RumbleBridge\RumbleBridge.csproj'
$PublishDir = Join-Path $Root 'publish'

Write-Host "==> Checking ViGEmBus driver..."
$vigemBus = Get-CimInstance Win32_SystemDriver -Filter "Name='ViGEmBus'" -ErrorAction SilentlyContinue
if (-not $vigemBus) {
    $installer = Join-Path $env:TEMP 'ViGEmBus_1.22.0_x64_x86_arm64.exe'
    Write-Host "    Downloading ViGEmBus 1.22.0..."
    Invoke-WebRequest -Uri 'https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe' -OutFile $installer
    Write-Host "    Running installer (approve the UAC prompt; reboot if it asks)..."
    Start-Process -FilePath $installer -Verb RunAs -Wait
    Write-Host "    ViGEmBus install finished."
} else {
    Write-Host "    ViGEmBus already installed."
}

Write-Host "==> Building RumbleBridge..."
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    throw "dotnet SDK 8 was not found on PATH. Install it with:  winget install Microsoft.DotNet.SDK.8"
}
# Self-contained: end users do not need a machine-wide .NET runtime installed.
& $dotnet.Source publish $Project -c Release -r win-x64 --self-contained true -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

$Exe = Join-Path $PublishDir 'RumbleBridge.exe'
Write-Host "    Built: $Exe"

Write-Host "==> Checking HidHide driver (hides the physical pad from games)..."
$hidhideCli = 'C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe'
if (-not (Test-Path $hidhideCli)) {
    $hhInstaller = Join-Path $env:TEMP 'HidHide_1.5.230_x64.exe'
    Write-Host "    Downloading HidHide 1.5.230..."
    Invoke-WebRequest -Uri 'https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe' -OutFile $hhInstaller
    Write-Host "    Running installer (approve the UAC prompt; reboot if it asks)..."
    Start-Process -FilePath $hhInstaller -Verb RunAs -Wait
}
if (Test-Path $hidhideCli) {
    # Find this pad's current device instance path (depends on USB port).
    $gaming = & $hidhideCli --dev-gaming 2>&1 | Out-String
    $match = [regex]::Match($gaming, 'HID\\VID_0810&PID_0001\\[^"]+')
    if ($match.Success) {
        $instancePath = $match.Value
        Write-Host "    Hiding $instancePath (whitelisting only RumbleBridge.exe)..."
        & $hidhideCli --app-reg $Exe --dev-hide $instancePath --cloak-on | Out-Null
        # Takes effect on (re)enumeration: restart the node if we can
        # (needs elevation); otherwise tell the user to replug once.
        try { pnputil /restart-device $instancePath 2>&1 | Out-Null } catch { }
        Write-Host "    If the pad still shows in joy.cpl, unplug and replug it once."
        Write-Host "    NOTE: HidHide keys on the instance path, so use the same USB port"
        Write-Host "    every time, or re-run this installer after moving ports."
    } else {
        Write-Host "    WARNING: gamepad 0810:0001 not found while configuring HidHide."
        Write-Host "    Plug it in (same port you will use) and re-run this installer."
    }
} else {
    Write-Host "    WARNING: HidHide CLI not found; physical pad will remain visible."
}

if (-not $NoAutoStart) {
    Write-Host "==> Registering auto-start Scheduled Task (at logon)..."
    $action  = New-ScheduledTaskAction -Execute $Exe
    # Hidden console window is NOT used: the bridge logs to stderr, and a
    # visible small window makes it obvious the bridge is running. Use
    # -WindowStyle Hidden via a shortcut if you prefer it fully silent.
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero)
    Register-ScheduledTask -TaskName 'USB Gamepad Rumble Bridge' -Action $action -Trigger $trigger `
        -Settings $settings -Description 'Makes generic USB gamepad 0810:0001 appear as Xbox 360 controller with rumble.' -Force | Out-Null
    Write-Host "    Task installed. Starting it now..."
    Start-ScheduledTask -TaskName 'USB Gamepad Rumble Bridge'
}

Write-Host ""
Write-Host "Done. Plug in your gamepad: it should appear as 'Xbox 360 Controller' in joy.cpl"
Write-Host "and in games (XInput, Player 1). Test rumble any time with:"
Write-Host "  $Exe --test-rumble"
