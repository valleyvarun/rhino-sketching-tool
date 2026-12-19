[CmdletBinding()]
param([switch]$Stage)
$ErrorActionPreference = 'Stop'
$pluginRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $pluginRoot 'RhinoSketchingTool.csproj'
$arguments = @('build', $project, '-c', 'Release', '--no-incremental', "-p:RestoreConfigFile=$(Join-Path $pluginRoot 'NuGet.Config')")
. (Join-Path $pluginRoot '../scripts/CrayonRelease.ps1')
$version = Get-CrayonVersion
# Avoid probing inaccessible per-user Windows SDK registrations in restricted shells.
$windowsSdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10'
if (Test-Path -LiteralPath $windowsSdk) {
    $arguments += "-p:TargetPlatformSdkPath=$windowsSdk/"
    $arguments += '-p:TargetPlatformDisplayName=Windows'
}
$arguments += '-p:OutputPath=bin/Validation/'
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw 'Build failed. If Rhino has the plugin loaded, close Rhino or use -Stage.' }
$plugin = Join-Path $pluginRoot 'bin/Validation/RhinoSketchingTool.rhp'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($plugin).ProductVersion -ne $version) { throw 'Staged plug-in does not match release.version.txt.' }
if (!$Stage) { & (Join-Path $PSScriptRoot 'Update-Plugin.ps1') }
