# Install only Crayon for the local Rhino 9 host.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if (Get-Process -Name Rhino,Rhinoceros -ErrorAction SilentlyContinue) {
    throw 'Save your work and close Rhino before installing Crayon.'
}
$build = & (Join-Path $PSScriptRoot 'Build.ps1') -Stage -Package
& $build.Yak install $build.Package
if ($LASTEXITCODE) { throw 'Rhino 9 package installation failed.' }
