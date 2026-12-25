# Both installers, the plug-in projects (Directory.Build.props) and the site read this file.
function Get-CrayonVersion {
    $version = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../release.version.txt')).Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use major.minor.patch in release.version.txt.' }
    return $version
}

# A release number alone cannot identify a stale installer after a same-version rebuild.
# Include the shared plug-in sources and the setup sources for the selected platform.
function Get-CrayonSourceHash([ValidateSet('win','mac')][string]$Platform) {
    $root = Split-Path $PSScriptRoot
    $files = @('Directory.Build.props', 'release.version.txt', 'rhino-8-plugin/Assets/Brand/crayon-mark.svg')
    $dirs = @('rhino-8-plugin')
    if ($Platform -eq 'win') {
        $dirs += 'rhino-9-plugin', 'wizard/Setup'
        $files += 'wizard/CrayonSetup.csproj', 'wizard/app.manifest', 'wizard/scripts/Build.ps1'
    } else {
        $dirs += 'mac/installer', 'mac/package'
        $files += 'mac/plugin/RhinoSketchingTool.Mac.csproj'
    }
    foreach ($dir in $dirs) {
        $base = Join-Path $root $dir
        # Exclude build outputs, including any generated C# files.
        $children = Get-ChildItem -LiteralPath $base -Directory | Where-Object { $_.Name -notin 'bin','obj' }
        $inputs = @(Get-ChildItem -LiteralPath $base -File)
        foreach ($child in $children) { $inputs += Get-ChildItem -LiteralPath $child.FullName -Recurse -File }
        foreach ($file in $inputs) {
            if ($dir -notlike 'rhino-*-plugin' -or $file.Extension -in '.cs','.csproj','.html') {
                $files += $file.FullName.Substring($root.Length + 1).Replace('\','/')
            }
        }
    }
    # Use the same order and line endings on Windows, macOS and clean CI checkouts.
    [Array]::Sort($files, [StringComparer]::Ordinal)
    $text = foreach ($path in $files) {
        $path
        [IO.File]::ReadAllText((Join-Path $root $path)).Replace("`r`n","`n")
    }
    $stream = [IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes(($text -join "`0")))
    try { return (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
    finally { $stream.Dispose() }
}
