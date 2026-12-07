<#
.SYNOPSIS
  One-time setup for the Windows USB gamepad rumble bridge.

.DESCRIPTION
  1. Downloads and installs the ViGEmBus driver (the actual kernel driver
     that creates virtual Xbox 360 controllers; signed by Nefarius).
     Requires administrator approval (UAC prompt).
  2. Builds RumbleBridge.exe (Release, single folder publish).
  3. Optionally registers a logon Scheduled Task so the bridge starts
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
