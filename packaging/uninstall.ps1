<# Removes the auto-start task and stops the bridge. The ViGEmBus driver
   itself is left installed (other apps may use it); remove it via
   "ViGEmBus" in Apps settings if you want it gone completely. #>
$ErrorActionPreference = 'SilentlyContinue'
Stop-ScheduledTask -TaskName 'USB Gamepad Rumble Bridge'
Unregister-ScheduledTask -TaskName 'USB Gamepad Rumble Bridge' -Confirm:$false
Get-Process RumbleBridge -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host "Rumble Bridge auto-start removed."
