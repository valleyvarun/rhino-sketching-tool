# Check the downloads directly, without rebuilding them or running setup.
# Uses Windows PowerShell's reflection-only assembly reader and Windows bsdtar.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = (Get-Content -LiteralPath (Join-Path $root 'release.version.txt') -Raw).Trim()
$windows = Get-Item -LiteralPath (Join-Path $root 'wizard/dist/CrayonSetup.exe')
$mac = Get-Item -LiteralPath (Join-Path $root 'mac/dist/CrayonSetup.pkg')

foreach ($file in $windows, $mac) {
    $checksum = Get-Content -LiteralPath (Join-Path $file.DirectoryName 'CrayonSetup.sha256') -Raw
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    if ($checksum.Trim() -ne "$hash  $($file.Name)") {
        throw "Checksum mismatch for $($file.Name). Regenerate its SHA-256 file."
    }
}

$setup = [Reflection.Assembly]::ReflectionOnlyLoad([IO.File]::ReadAllBytes($windows.FullName))
$info = [IO.StreamReader]::new($setup.GetManifestResourceStream('CrayonSetup.package-info.txt'))
try { $bundled = $info.ReadLine() } finally { $info.Dispose() }
if ($windows.VersionInfo.ProductVersion -ne $version -or $bundled -ne $version) {
    throw "The site advertises $version but Windows setup is $($windows.VersionInfo.ProductVersion) and bundles $bundled. Run wizard/scripts/Build.ps1."
}

$distribution = [xml](& "$env:SystemRoot/System32/tar.exe" -xOf $mac.FullName Distribution)
if ($LASTEXITCODE -ne 0 -or $distribution.DocumentElement.product.version -ne $version) {
    throw "The site advertises $version but the Mac installer is $($distribution.DocumentElement.product.version). Run mac/scripts/Build.ps1."
}
Write-Output "Both Crayon $version downloads match release.version.txt and their SHA-256 files."
