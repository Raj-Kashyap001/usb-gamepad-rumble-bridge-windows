<#
.SYNOPSIS
  One-package installer for the Windows USB Gamepad Rumble Bridge.

.DESCRIPTION
  Double-click / right-click-run this once (it self-elevates). It sets up
  everything, using only signed Microsoft/Nefarius drivers:

    [1/6] ViGEmBus driver   - creates the virtual Xbox 360 controller
    [2/6] HidHide driver    - hides the physical pad from all apps
                              except the bridge (whitelist)
    [3/6] Bridge app        - builds RumbleBridge.exe +
                              RumbleBridge.Notifications.exe if needed
                              (installs .NET 8 SDK user-locally if missing,
                              or reuses bundled publish\*.exe)
    [4/6] HidHide rules     - hide VID 0810:0001, whitelist the bridge,
                              cloak ON; restarts the pad node so cloaking
                              applies immediately
    [5/6] Auto-start        - Windows Service (boot, no window ever) +
                              tray notification agent at logon (toasts on
                              pad connect/disconnect)
    [6/6] Verification      - checks service, Xbox pad, and hiding; prints
                              a PASS/WARN summary

  Afterwards: plug the pad into the SAME USB port you configured with,
  and it appears as an Xbox 360 Controller with rumble. Unplug/replug
  works automatically.

.PARAMETER NoAutoStart
  Skip installing/starting the Windows Service + notification agent.
.PARAMETER ForceBuild
  Rebuild RumbleBridge.exe even if a bundled build exists.

.NOTES
  Extract the release ZIP to a writable folder (e.g. Downloads) first;
  do not run from inside the ZIP or from Program Files.
#>
[CmdletBinding()]
param([switch]$NoAutoStart, [switch]$ForceBuild)

$ErrorActionPreference = 'Stop'

# --- Self-elevate (driver installs need admin) -------------------------------
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Requesting administrator rights (approve the UAC prompt)..."
    $extra = @()
    if ($NoAutoStart) { $extra += '-NoAutoStart' }
    if ($ForceBuild)  { $extra += '-ForceBuild' }
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"") + $extra
    $proc = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList $argList
    exit $proc.ExitCode
}

$Root       = Split-Path -Parent $PSScriptRoot
$Project    = Join-Path $Root 'src\RumbleBridge\RumbleBridge.csproj'
$PublishDir = Join-Path $Root 'publish'
$Exe        = Join-Path $PublishDir 'RumbleBridge.exe'
$AgentExe   = Join-Path $PublishDir 'RumbleBridge.Notifications.exe'
$AgentTask  = 'Rumble Bridge Notifications'
$ServiceName = 'RumbleBridge'
$results    = @()

function Step([string]$label) { Write-Host ""; Write-Host "==> $label" }
function Record([string]$name, [bool]$ok, [string]$hint = '') {
    $script:results += [pscustomobject]@{ Check = $name; OK = $ok; Hint = $hint }
    $mark = if ($ok) { 'PASS' } else { 'WARN' }
    Write-Host ("    [{0}] {1} {2}" -f $mark, $name, $hint)
}

# Stop any running bridge/agent instance first (reconfiguration-safe).
Stop-ScheduledTask -TaskName $AgentTask -ErrorAction SilentlyContinue
Get-Service $ServiceName -ErrorAction SilentlyContinue | Stop-Service -Force -ErrorAction SilentlyContinue
Get-Process RumbleBridge, 'RumbleBridge.Notifications' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

# --- [1/6] ViGEmBus ----------------------------------------------------------
Step "[1/6] ViGEmBus driver (virtual Xbox 360 controllers)"
$vigemBus = Get-CimInstance Win32_SystemDriver -Filter "Name='ViGEmBus'" -ErrorAction SilentlyContinue
if (-not $vigemBus) {
    $installer = Join-Path $env:TEMP 'ViGEmBus_1.22.0_x64_x86_arm64.exe'
    Write-Host "    Downloading ViGEmBus 1.22.0..."
    Invoke-WebRequest -Uri 'https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe' -OutFile $installer
    Write-Host "    Running installer (approve UAC; reboot only if it asks)..."
    Start-Process -FilePath $installer -Verb RunAs -Wait
} else { Write-Host "    Already installed." }
Start-Sleep -Seconds 1
$vigemBus = Get-CimInstance Win32_SystemDriver -Filter "Name='ViGEmBus'" -ErrorAction SilentlyContinue
Record 'ViGEmBus driver' ($null -ne $vigemBus)

# --- [2/6] HidHide install ----------------------------------------------------
Step "[2/6] HidHide driver (hides the physical pad from games)"
$hidhideCli = 'C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe'
if (-not (Test-Path $hidhideCli)) {
    $hhInstaller = Join-Path $env:TEMP 'HidHide_1.5.230_x64.exe'
    Write-Host "    Downloading HidHide 1.5.230..."
    Invoke-WebRequest -Uri 'https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe' -OutFile $hhInstaller
    Write-Host "    Running installer (approve UAC; reboot only if it asks)..."
    Start-Process -FilePath $hhInstaller -Verb RunAs -Wait
} else { Write-Host "    Already installed." }
Record 'HidHide driver' (Test-Path $hidhideCli)

# --- [3/6] Bridge app build (or reuse bundled exe) ---------------------------
Step "[3/6] Bridge app (RumbleBridge.exe + RumbleBridge.Notifications.exe)"
$needBuild = $ForceBuild -or -not (Test-Path $Exe) -or -not (Test-Path $AgentExe)
if (-not $needBuild -and (Test-Path $Project)) {
    $newestSrc = Get-ChildItem (Join-Path $Root 'src\*\*.cs'), (Join-Path $Root 'src\*\*.csproj') -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($newestSrc -and $newestSrc.LastWriteTime -gt (Get-Item $Exe).LastWriteTime) { $needBuild = $true }
}
if ($needBuild) {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) {
        $localDotnet = Join-Path $env:LOCALAPPDATA 'Programs\dotnet\dotnet.exe'
        if (-not (Test-Path $localDotnet)) { $localDotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
        if (Test-Path $localDotnet) {
            $dotnetPath = $localDotnet
        } else {
            Write-Host "    .NET SDK not found - installing user-local .NET 8 SDK (one-time, ~285 MB)..."
            $installScript = Join-Path $env:TEMP 'dotnet-install.ps1'
            Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installScript
            & powershell.exe -ExecutionPolicy Bypass -File $installScript -Channel 8.0 `
                -InstallDir (Join-Path $env:LOCALAPPDATA 'Programs\dotnet') | Out-Null
            $dotnetPath = $localDotnet
        }
        $env:PATH = "$(Split-Path $dotnetPath);$env:PATH"
    } else {
        $dotnetPath = $dotnet.Source
    }
    if (-not (Test-Path $dotnetPath)) { throw "dotnet SDK installation failed." }
    Write-Host "    Building (self-contained win-x64)..."
    # Self-contained: no machine-wide .NET runtime needed at run time.
    & $dotnetPath publish $Project -c Release -r win-x64 --self-contained true -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }
    & $dotnetPath publish (Join-Path $Root 'src\RumbleBridge.Notifications\RumbleBridge.Notifications.csproj') `
        -c Release -r win-x64 --self-contained true -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (notifications) failed." }
} else {
    Write-Host "    Reusing existing builds in $PublishDir (use -ForceBuild to rebuild)"
}
Record 'RumbleBridge.exe built/bundled' (Test-Path $Exe)
Record 'Notifications agent built/bundled' (Test-Path $AgentExe)

# --- [4/6] HidHide rules ------------------------------------------------------
Step "[4/6] Hiding the physical gamepad (HidHide rules)"
$instancePath = $null
if (Test-Path $hidhideCli) {
    $gaming = & $hidhideCli --dev-gaming 2>&1 | Out-String
    # --dev-gaming emits JSON with escaped (double) backslashes; match 1+ and normalize.
    $m = [regex]::Match($gaming, 'HID\\+VID_0810&PID_0001\\+[^"]+')
    if ($m.Success) { $instancePath = $m.Value -replace '\\+', '\' }
}
if ($instancePath) {
    & $hidhideCli --app-reg $Exe --dev-hide $instancePath --cloak-on | Out-Null
    Write-Host "    Hidden: $instancePath"
    Write-Host "    Whitelisted (only app that can see it): $Exe"
    # Apply cloaking to the already-enumerated device stack right away.
    pnputil /restart-device $instancePath 2>&1 | Out-Null
    Record 'HidHide cloak configured' $true
} else {
    Record 'HidHide cloak configured' $false 'pad 0810:0001 not found - plug it in (same port) and re-run installer'
}

# --- [5/6] Windows Service + notification agent ------------------------------
Step "[5/6] Windows Service (boot, no window) + tray notification agent"
if (-not $NoAutoStart) {
    # Service (re)create — New-Service avoids PS 5.1 native-quote mangling.
    $existing = Get-Service $ServiceName -ErrorAction SilentlyContinue
    if ($existing) {
        Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
        & sc.exe delete $ServiceName 2>&1 | Out-Null
        Start-Sleep -Seconds 2
    }
    $binPath = "`"$Exe`" --service"
    New-Service -Name $ServiceName -BinaryPathName $binPath `
        -DisplayName 'USB Gamepad Rumble Bridge' -StartupType Automatic | Out-Null
    & sc.exe failure $ServiceName reset= 86400 actions= restart/1000/restart/1000/restart/1000 2>&1 | Out-Null
    & sc.exe description $ServiceName "Makes generic USB gamepad 0810:0001 appear as Xbox 360 controller with rumble (pad hidden via HidHide)." 2>&1 | Out-Null
    Start-Service $ServiceName
    Start-Sleep -Seconds 5
    $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
    Record 'Windows Service running' ($svc.Status -eq 'Running')

    # Notification agent at logon (direct GUI exe, no wrapper, no window).
    $agentAction   = New-ScheduledTaskAction -Execute $AgentExe
    $agentTrigger  = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
    $agentSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero)
    Register-ScheduledTask -TaskName $AgentTask -Action $agentAction -Trigger $agentTrigger -Settings $agentSettings `
        -Description 'Shows toast when the USB gamepad connects/disconnects.' -Force | Out-Null
    Start-ScheduledTask -TaskName $AgentTask
    Start-Sleep -Seconds 3
    $agentProc = Get-Process 'RumbleBridge.Notifications' -ErrorAction SilentlyContinue
    Record 'Notification agent running' ($null -ne $agentProc)
} else {
    Write-Host "    Skipped (-NoAutoStart). Run publish\RumbleBridge.exe manually (console mode)."
}

# --- [6/6] Verification --------------------------------------------------------
Step "[6/6] Verification"
$xbox = Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
    Where-Object { $_.FriendlyName -match 'Xbox 360 Controller' }
Record 'Virtual Xbox 360 Controller present' ($null -ne $xbox) $(if ($xbox) { '' } else { '(plug the pad in, then check joy.cpl)' })
if ((Test-Path $hidhideCli) -and $instancePath) {
    $listing = (& $hidhideCli --dev-list 2>&1 | Out-String)
    Record 'Pad hidden from other apps' ($listing -like "*$instancePath*")
}

Write-Host ""
Write-Host "================ Summary ================"
foreach ($r in $results) {
    $mark = if ($r.OK) { 'PASS' } else { 'WARN' }
    Write-Host ("  [{0}] {1} {2}" -f $mark, $r.Check, $r.Hint)
}
Write-Host ""
Write-Host "Done. Plug the pad into the SAME USB port you configured with:"
Write-Host "it appears as 'Xbox 360 Controller' (Player 1, with rumble) in joy.cpl and games."
Write-Host "Unplug/replug works automatically (with a toast on each). Logs: publish\rumble-bridge.log, publish\notifications.log"
Write-Host "Test rumble anytime:  & `"$Exe`" --test-rumble"
Write-Host "Uninstall:            right-click Uninstall.ps1 > Run with PowerShell"
