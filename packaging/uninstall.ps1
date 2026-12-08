<#
.SYNOPSIS
  Removes the Rumble Bridge setup: stops/deletes the Windows Service,
  removes the notification agent task, unhides the pad via HidHide
  (so it is usable as a plain generic USB gamepad again), and stops
  any running bridge/agent processes. This script self-elevates.

  The signed ViGEmBus/HidHide drivers themselves are left installed
  (other apps may use them). To remove them completely, uninstall
  "ViGEmBus" and "HidHide" from Windows Settings > Apps afterwards,
  then reboot.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    $proc = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList $argList
    exit $proc.ExitCode
}

# Service + agent task.
$svc = Get-Service 'RumbleBridge' -ErrorAction SilentlyContinue
if ($svc) {
    Stop-Service 'RumbleBridge' -Force -ErrorAction SilentlyContinue
    & sc.exe delete RumbleBridge 2>&1 | Out-Null
    Write-Host "Windows Service removed."
}
Stop-ScheduledTask -TaskName 'Rumble Bridge Notifications' -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'Rumble Bridge Notifications' -Confirm:$false -ErrorAction SilentlyContinue
# Legacy task name from pre-service installs.
Stop-ScheduledTask -TaskName 'USB Gamepad Rumble Bridge' -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'USB Gamepad Rumble Bridge' -Confirm:$false -ErrorAction SilentlyContinue
Get-Process RumbleBridge, 'RumbleBridge.Notifications' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Write-Host "Notification agent + auto-start removed, bridge stopped."

$hidhideCli = 'C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe'
if (Test-Path $hidhideCli) {
    $hidden = & $hidhideCli --dev-list 2>&1 | Out-String
    foreach ($m in [regex]::Matches($hidden, 'HID\\VID_0810&PID_0001\\[^"]+')) {
        & $hidhideCli --dev-unhide $m.Value | Out-Null
        Write-Host "Unhidden: $($m.Value)"
        pnputil /restart-device $m.Value 2>&1 | Out-Null
    }
    $Exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'publish\RumbleBridge.exe'
    & $hidhideCli --app-unreg $Exe | Out-Null
    & $hidhideCli --cloak-off | Out-Null
    Write-Host "HidHide cloaking disabled for this pad (pad usable standalone again)."
} else {
    Write-Host "HidHide not found - nothing to unhide."
}
Write-Host "Done. ViGEmBus/HidHide drivers left installed (see header for full removal)."
