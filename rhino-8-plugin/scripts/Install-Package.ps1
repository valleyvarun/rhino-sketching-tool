# Build and install the wizard's bundled package without installing any dependencies.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if (Get-Process Rhino -ErrorAction SilentlyContinue) { throw 'Save your work and close Rhino, then run this again.' }
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $repoRoot 'scripts/CrayonRelease.ps1')
& (Join-Path $repoRoot 'wizard/scripts/Build.ps1') -Stage
$setup = Join-Path $repoRoot 'wizard/bin/Release/net48/CrayonSetup.exe'
$run = Start-Process -FilePath $setup -ArgumentList '--install-plugin' -WindowStyle Hidden -PassThru -Wait
if ($run.ExitCode -ne 0) { throw "Crayon installation failed. Close Rhino and setup, then check $env:LOCALAPPDATA\Crayon\Setup\Logs." }
Write-Output "Crayon $(Get-CrayonVersion) installed and verified."
