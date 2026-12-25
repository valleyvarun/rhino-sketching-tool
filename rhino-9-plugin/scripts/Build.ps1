[CmdletBinding()]
param(
    [ValidateSet('win','mac')][string]$Platform = $(if ($env:OS -eq 'Windows_NT') { 'win' } else { 'mac' }),
    [switch]$Stage,
    [switch]$Package,
    [string]$YakPath
)
$ErrorActionPreference = 'Stop'
$pluginRoot = Split-Path $PSScriptRoot
$repoRoot = Split-Path $pluginRoot
. (Join-Path $repoRoot 'scripts/CrayonRelease.ps1')
$version = Get-CrayonVersion
$output = if ($Stage) { 'bin/Validation' } else { 'bin/Release' }
if ($Platform -eq 'mac') { $output += '/mac' }
$project = Join-Path $pluginRoot 'RhinoSketchingTool.csproj'
& dotnet build $project -c Release "-p:RhinoPlatform=$Platform" "-p:OutputPath=$output/" | Out-Host
if ($LASTEXITCODE) { throw 'Rhino 9 build failed.' }
$folder = Join-Path $pluginRoot $output
$plugin = Join-Path $folder 'RhinoSketchingTool.rhp'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($plugin).ProductVersion -ne $version) {
    throw 'The Rhino 9 plug-in version differs from release.version.txt.'
}
if (!$Package) { return }

if (!$YakPath) {
    $YakPath = if ($env:OS -eq 'Windows_NT') { Join-Path $env:ProgramFiles 'Rhino 9/System/Yak.exe' }
               else { '/Applications/Rhino 9.app/Contents/Resources/bin/yak' }
}
$YakPath = (Resolve-Path -LiteralPath $YakPath).Path
# Give Yak only the package contents, without debug symbols or previous builds.
$work = Join-Path $pluginRoot ('bin/package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Copy-Item -LiteralPath $plugin -Destination $work
Copy-Item -LiteralPath (Join-Path $repoRoot 'wizard/Assets/crayon-mark.png') -Destination $work
@"
name: crayon-rhino
version: $version
authors:
  - Crayon
description: Sketch, comment and work with agents inside Rhino 9.
icon: crayon-mark.png
"@ | Set-Content -LiteralPath (Join-Path $work 'manifest.yml') -Encoding UTF8
Push-Location $work
try {
    & $YakPath build --platform $Platform | Out-Host
    if ($LASTEXITCODE) { throw 'Rhino 9 package build failed.' }
} finally { Pop-Location }
# Yak derives the target Rhino version from the plug-in's RhinoCommon reference.
$name = "crayon-rhino-$version-rh9_0-$Platform.yak"
$artifact = Copy-Item -LiteralPath (Join-Path $work $name) -Destination $folder -Force -PassThru
[PSCustomObject]@{ Package = $artifact.FullName; Yak = $YakPath }
