<# Entry point: right-click > Run with PowerShell. See packaging\uninstall.ps1. #>
& (Join-Path $PSScriptRoot 'packaging\uninstall.ps1') @args
