<#
  Hidden launcher used by the "USB Gamepad Rumble Bridge" Scheduled Task.
  Starts RumbleBridge.exe with no visible console window, logs to
  rumble-bridge.log next to the exe, and waits so the task stays Running
  (and its RestartCount/Stop behaviour applies to this wrapper).
  Copied next to RumbleBridge.exe by packaging\install.ps1.
#>
$ErrorActionPreference = 'Continue'
$Exe = Join-Path $PSScriptRoot 'RumbleBridge.exe'
$Log = Join-Path $PSScriptRoot 'rumble-bridge.log'

$proc = Start-Process -FilePath $Exe -WindowStyle Hidden `
    -RedirectStandardError $Log -RedirectStandardOutput "$Log.out" -PassThru
$proc.WaitForExit()
exit $proc.ExitCode
