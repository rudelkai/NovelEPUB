$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$props = [xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)
$version = $props.Project.PropertyGroup.VersionPrefix
$out = Join-Path $root 'dist/releases'
$null = New-Item -ItemType Directory -Path $out -Force

# Only package the published binaries. A library can live next to the executable.
$files = Get-Item -LiteralPath (Join-Path $root 'dist/library-win-x64/NovelEPUB.exe'),
                              (Join-Path $root 'dist/cli-win-x64/NovelEPUB.Cli.exe')
foreach ($file in $files) {
    if ($file.VersionInfo.ProductVersion -ne $version) {
        throw "Publish $($file.Name) v$version before packaging."
    }
}
foreach ($file in $files) {
    $archive = Join-Path $out "$($file.BaseName)-v$version-win-x64.zip"
    Compress-Archive -LiteralPath $file.FullName -DestinationPath $archive
    Get-FileHash -LiteralPath $archive -Algorithm SHA256
}
