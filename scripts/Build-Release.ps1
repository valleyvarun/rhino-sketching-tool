# Run with Windows PowerShell, the .NET 10 SDK and Rhino 8's Yak for the Mac package.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
& (Join-Path $root 'wizard/scripts/Build.ps1')
& (Join-Path $root 'mac/scripts/Build.ps1')
& (Join-Path $root 'tests/verify-release.ps1')
