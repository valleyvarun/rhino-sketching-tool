# Check the downloads directly, without rebuilding them or running setup.
# Uses Windows PowerShell's reflection-only assembly reader and Windows bsdtar.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
. (Join-Path $root 'scripts/CrayonRelease.ps1')
$version = Get-CrayonVersion
$windows = Get-Item -LiteralPath (Join-Path $root 'wizard/dist/CrayonSetup.exe')
$mac = Get-Item -LiteralPath (Join-Path $root 'mac/dist/CrayonSetup.pkg')

foreach ($file in $windows, $mac) {
    $checksum = Get-Content -LiteralPath (Join-Path $file.DirectoryName 'CrayonSetup.sha256') -Raw
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    if ($checksum.Trim() -ne "$hash  $($file.Name)") {
        throw "Checksum mismatch for $($file.Name). Regenerate its SHA-256 file."
    }
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Read-PackageText($zip, $name) {
    $entry = $zip.GetEntry($name)
    if (!$entry) { throw "Missing $name. Rebuild the installer." }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Test-CrayonPackage([IO.Stream]$stream, $platform, $major, $expectedHash) {
    if (!$stream) { throw "Missing Rhino $major package for $platform." }
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
    $plugin = [IO.Path]::GetTempFileName()
    try {
        $manifest = (Read-PackageText $zip 'manifest.yml') -split '\r?\n'
        if ($manifest -notcontains 'name: crayon-rhino' -or $manifest -notcontains "version: $version" -or
            $manifest -notcontains "platform: $platform") {
            throw "Wrong Yak package for Crayon $version (Rhino $major, $platform)."
        }
        if ((Read-PackageText $zip 'crayon-source.sha256') -ne (Get-CrayonSourceHash $platform)) {
            throw "The $platform installer is out of date with the source code. Rebuild it before publishing."
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('RhinoSketchingTool.rhp'), $plugin, $true)
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo($plugin).ProductVersion -ne $version -or
            (Get-FileHash -LiteralPath $plugin).Hash -ne $expectedHash) {
            throw "The $platform installer contains a Rhino $major plug-in with the wrong version or checksum."
        }
    } finally {
        $zip.Dispose()
        [IO.File]::Delete($plugin)
    }
}

$setup = [Reflection.Assembly]::ReflectionOnlyLoad([IO.File]::ReadAllBytes($windows.FullName))
$info = [IO.StreamReader]::new($setup.GetManifestResourceStream('CrayonSetup.package-info.txt'))
try {
    $bundled = $info.ReadLine()
    $pluginHashes = @{ 8 = $info.ReadLine(); 9 = $info.ReadLine() }
} finally { $info.Dispose() }
if ($windows.VersionInfo.ProductVersion -ne $version -or $bundled -ne $version) {
    throw "The site advertises $version but Windows setup is $($windows.VersionInfo.ProductVersion) and bundles $bundled. Run wizard/scripts/Build.ps1."
}
foreach ($major in 8, 9) {
    Test-CrayonPackage $setup.GetManifestResourceStream("CrayonSetup.plugin$major.yak") win $major $pluginHashes[$major]
}

$tar = "$env:SystemRoot/System32/tar.exe"
$distribution = [xml](& $tar -xOf $mac.FullName Distribution)
if ($LASTEXITCODE -ne 0 -or $distribution.DocumentElement.product.version -ne $version) {
    throw "The site advertises $version but the Mac installer is $($distribution.DocumentElement.product.version). Run mac/scripts/Build.ps1."
}
$scratch = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
New-Item -ItemType Directory -Path $scratch | Out-Null
try {
    & $tar -xf $mac.FullName -C $scratch Crayon.pkg/Scripts
    if ($LASTEXITCODE) { throw 'Missing Mac installer scripts.' }
    $yak = "crayon-rhino-$version-rh8_0-mac.yak"
    & $tar -xf "$scratch/Crayon.pkg/Scripts" -C $scratch 'engine.sh' $yak
    if ($LASTEXITCODE) { throw "Missing Mac package for Crayon $version." }
    $engine = Get-Content -LiteralPath "$scratch/engine.sh" -Raw
    if ($engine -notmatch ('(?m)^VERSION="' + [Regex]::Escape($version) + '"$') -or
        $engine -notmatch '(?m)^PLUGIN_SHA256="([A-F0-9]{64})"$') { throw 'Mac setup metadata does not match the release.' }
    Test-CrayonPackage ([IO.File]::OpenRead("$scratch/$yak")) mac 8 $Matches[1]
} finally {
    if ([IO.Path]::GetDirectoryName($scratch) -eq [IO.Path]::GetTempPath().TrimEnd('\')) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
Write-Output "Both Crayon $version downloads match the current sources, plug-in versions and checksums."
