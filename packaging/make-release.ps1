<#
.SYNOPSIS
  Builds the one-package release ZIP: RumbleBridge-windows-x64.zip
  containing the self-contained bridge, Install/Uninstall scripts,
  and README. End user: extract anywhere writable, run Install.ps1.
#>
[CmdletBinding()]
param([string]$OutDir = '')

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $Root 'dist' }
$Stage = Join-Path $OutDir 'RumbleBridge'
$Zip   = Join-Path $OutDir 'RumbleBridge-windows-x64.zip'

Write-Host "==> Building self-contained bridge..."
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnetPath = if ($dotnet) { $dotnet.Source }
    elseif (Test-Path (Join-Path $env:LOCALAPPDATA 'Programs\dotnet\dotnet.exe')) { Join-Path $env:LOCALAPPDATA 'Programs\dotnet\dotnet.exe' }
    elseif (Test-Path 'C:\Users\raj\AppData\Local\Temp\opencode\dotnet8\dotnet.exe') { 'C:\Users\raj\AppData\Local\Temp\opencode\dotnet8\dotnet.exe' }
    else { $null }
if (-not $dotnetPath) { throw "dotnet SDK 8 not found (winget install Microsoft.DotNet.SDK.8)." }

$PublishDir = Join-Path $Stage 'publish'
& $dotnetPath publish (Join-Path $Root 'src\RumbleBridge\RumbleBridge.csproj') `
    -c Release -r win-x64 --self-contained true -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }
& $dotnetPath publish (Join-Path $Root 'src\RumbleBridge.Notifications\RumbleBridge.Notifications.csproj') `
    -c Release -r win-x64 --self-contained true -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (notifications) failed." }

Write-Host "==> Staging installer + docs..."
New-Item -ItemType Directory -Force -Path (Join-Path $Stage 'packaging') | Out-Null
Copy-Item (Join-Path $Root 'Install.ps1'), (Join-Path $Root 'Uninstall.ps1'), (Join-Path $Root 'README.md') -Destination $Stage -Force
Copy-Item (Join-Path $PSScriptRoot 'install.ps1'), (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination (Join-Path $Stage 'packaging') -Force

if (Test-Path $Zip) { Remove-Item $Zip -Force }
Compress-Archive -Path "$Stage\*" -DestinationPath $Zip -CompressionLevel Optimal
$size = [math]::Round((Get-Item $Zip).Length / 1MB, 1)
Write-Host "Done: $Zip ($size MB)"
Write-Host "User flow: extract ZIP anywhere writable -> right-click Install.ps1 -> Run with PowerShell."
