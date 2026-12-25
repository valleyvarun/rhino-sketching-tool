[CmdletBinding()]
param([switch]$Stage)
$ErrorActionPreference = 'Stop'
$wizardRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$repoRoot = Split-Path $wizardRoot
. (Join-Path $repoRoot 'scripts/CrayonRelease.ps1')
$Version = Get-CrayonVersion
$sourceHash = Get-CrayonSourceHash win
# Either Yak can package both builds. It reads the RhinoCommon version from the assembly.
foreach ($major in 9, 8) {
    $yakPath = Join-Path $env:ProgramFiles "Rhino $major/System/Yak.exe"
    if (Test-Path -LiteralPath $yakPath -PathType Leaf) { break }
    $rhinoInstall = Get-ItemProperty "HKLM:\SOFTWARE\McNeel\Rhinoceros\$major.0\Install" -ErrorAction SilentlyContinue
    if ($rhinoInstall.Path) {
        $yakPath = Join-Path $rhinoInstall.Path 'Yak.exe'
        if (Test-Path -LiteralPath $yakPath -PathType Leaf) { break }
    }
}
if (!(Test-Path -LiteralPath $yakPath -PathType Leaf)) { throw 'Install Rhino 8 or 9 with Yak to build Windows setup.' }

$payloadRoot = Join-Path $wizardRoot 'bin/payload'
New-Item -ItemType Directory -Force -Path $payloadRoot | Out-Null
$metadata = @($Version)
foreach ($major in 8, 9) {
    $pluginRoot = Join-Path $repoRoot "rhino-$major-plugin"
    & (Join-Path $pluginRoot 'scripts/Build.ps1') -Stage
    if ($LASTEXITCODE) { throw "Rhino $major plug-in build failed." }

    # Use a fresh directory for each package so only its own assembly is included.
    $buildRoot = Join-Path $wizardRoot ('bin/package-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $buildRoot | Out-Null
    Copy-Item -LiteralPath (Join-Path $pluginRoot 'bin/Validation/RhinoSketchingTool.rhp') -Destination $buildRoot
    Copy-Item -LiteralPath (Join-Path $wizardRoot 'Assets/crayon-mark.png') -Destination $buildRoot
    [IO.File]::WriteAllText((Join-Path $buildRoot 'crayon-source.sha256'), $sourceHash)
    @"
name: crayon-rhino
version: $Version
authors:
  - Crayon
description: Sketch, comment and work with agents inside Rhino $major.
icon: crayon-mark.png
"@ | Set-Content -LiteralPath (Join-Path $buildRoot 'manifest.yml') -Encoding UTF8
    Push-Location $buildRoot
    try {
        & $yakPath build --platform win
        if ($LASTEXITCODE) { throw "Rhino $major Yak package build failed." }
    } finally { Pop-Location }
    $package = Join-Path $buildRoot "crayon-rhino-$Version-rh${major}_0-win.yak"
    Copy-Item -LiteralPath $package -Destination (Join-Path $payloadRoot "crayon$major.yak") -Force
    $metadata += (Get-FileHash -LiteralPath (Join-Path $buildRoot 'RhinoSketchingTool.rhp')).Hash
}
[IO.File]::WriteAllLines((Join-Path $payloadRoot 'package-info.txt'), $metadata)
$sdkPath = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/'
& dotnet build (Join-Path $wizardRoot 'CrayonSetup.csproj') -c Release --no-incremental "-p:RestoreConfigFile=$(Join-Path $repoRoot 'rhino-8-plugin/NuGet.Config')" "-p:TargetPlatformSdkPath=$sdkPath" '-p:TargetPlatformDisplayName=Windows'
if ($LASTEXITCODE -ne 0) { throw 'Wizard build failed.' }
$built = Join-Path $wizardRoot 'bin/Release/net48/CrayonSetup.exe'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($built).ProductVersion -ne $Version) { throw 'Setup does not match release.version.txt.' }
if ($Stage) { return }
$dist = Join-Path $wizardRoot 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item -LiteralPath $built -Destination $dist -Force
$exe = Join-Path $dist 'CrayonSetup.exe'
[IO.File]::WriteAllText((Join-Path $dist 'CrayonSetup.sha256'), (Get-FileHash -LiteralPath $exe).Hash + '  CrayonSetup.exe' + [Environment]::NewLine)
Write-Output "Website download ready: $exe"
