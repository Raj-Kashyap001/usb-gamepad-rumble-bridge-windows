<# One-package entry point: right-click > Run with PowerShell.
   Sets up drivers, hiding, bridge, and auto-start. See packaging\install.ps1. #>
& (Join-Path $PSScriptRoot 'packaging\install.ps1') @args
