<#
.SYNOPSIS
  Removes the Rumble Bridge setup: stops/unregisters the auto-start task,
  removes the HidHide hiding for this pad (so it is usable as a plain
  generic USB gamepad again), and stops the bridge.

  The signed ViGEmBus/HidHide drivers themselves are left installed
  (other apps may use them). To remove them completely, uninstall
  "ViGEmBus" and "HidHide" from Windows Settings > Apps afterwards,
  then reboot. This script self-elevates.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $proc = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList (
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit $proc.ExitCode
}

$TaskName = 'USB Gamepad Rumble Bridge'
Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
Get-Process RumbleBridge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Write-Host "Auto-start task removed, bridge stopped."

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
