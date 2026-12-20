#requires -Version 7.0
# A fresh staging directory keeps the installed/running copy intact.
[CmdletBinding()]
param([switch]$Offline)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root ('work/release-' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'Reffold'
$project = 'src/ReferencePocket/ReferencePocket.csproj'
Push-Location $root
try {
    if (!$IsWindows) { throw 'Build on Windows with .NET 10 SDK.' }
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notlike '10.0.*') { throw 'Expected .NET 10 SDK.' }
    New-Item -ItemType Directory -Path $publish | Out-Null
    $restore = @()
    if ($Offline) {
        $feed = Join-Path $root 'work/offline'
        if (!(Test-Path -LiteralPath $feed -PathType Container)) { throw 'No offline feed. Restore the project backup first.' }
        $restore = @('--source', $feed, '-p:NuGetAudit=false')
    }
    dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish -warnaserror `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableSingleFileAnalyzer=true -p:EnableCompressionInSingleFile=false `
        -p:RestorePackagesPath="$root/work/nuget" @restore | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Release publish failed.' }

    $binary = Join-Path $publish 'Reffold.exe'
    if (@(Get-ChildItem -LiteralPath $publish -Force).Count -ne 1 -or
        !(Test-Path -LiteralPath $binary -PathType Leaf)) { throw 'Expected only Reffold.exe.' }
    $info = (Get-Item -LiteralPath $binary).VersionInfo
    $version = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup.Version
    if ($info.ProductName -cne 'Reffold' -or $info.FileDescription -cne 'Reffold' -or
        $info.ProductVersion.Split('+')[0] -cne $version) { throw 'Unexpected release metadata.' }

    $zip = Join-Path $stage "Reffold-$version-win-x64.zip"
    Compress-Archive -LiteralPath $binary -DestinationPath $zip -CompressionLevel Optimal
    $hash = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        if ($archive.Entries.Count -ne 1 -or $archive.Entries[0].FullName -cne 'Reffold.exe') {
            throw 'Unexpected ZIP contents.'
        }
        $entry = $archive.Entries[0].Open()
        try {
            if ((Get-FileHash -InputStream $entry -Algorithm SHA256).Hash -ne $hash) {
                throw 'Archived EXE does not match the published file.'
            }
        } finally { $entry.Dispose() }
    } finally { $archive.Dispose() }
    @(
        "$hash  Reffold/Reffold.exe"
        "$((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash)  $(Split-Path $zip -Leaf)"
    ) | Set-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt') -Encoding ascii
    Write-Host "Verified Reffold $version / win-x64 / SDK $sdk"
    $stage
} finally {
    Pop-Location
}
