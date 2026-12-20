#requires -Version 7.0
# Assemble the tested binaries without rebuilding or modifying them.
[CmdletBinding()]
param([string]$Destination)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$version = ([xml](Get-Content -Raw -LiteralPath "$root/src/ReferencePocket/ReferencePocket.csproj")).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
if (!$Destination) { $Destination = "$root/releases/Reffold-$version" }
if (Test-Path -LiteralPath $Destination) { throw "Destination already exists: $Destination" }
$zip = "Reffold-$version-win-x64.zip"
$setup = "Reffold-Setup-$version-x64.exe"
$files = [ordered]@{
    'Reffold/Reffold.exe' = 'Reffold.exe'
    $zip = $zip
    $setup = "Optional/$setup"
}
$expected = @{}
foreach ($line in Get-Content -LiteralPath "$dist/SHA256SUMS.txt") {
    if ($line -cnotmatch '^([A-Fa-f0-9]{64})  (.+)$') { throw 'Invalid SHA256SUMS.txt' }
    $key = $Matches[2]
    if ($key -cnotin $files.Keys -or $expected.ContainsKey($key)) { throw "Unexpected entry: $key" }
    $expected[$key] = $Matches[1]
}
foreach ($key in $files.Keys) {
    if ((Get-FileHash -LiteralPath "$dist/$key").Hash -ne $expected[$key]) { throw "Unverified file: $key" }
}
foreach ($name in 'Reffold/Reffold.exe', $setup) {
    $meta = (Get-Item -LiteralPath "$dist/$name").VersionInfo
    # Inno Setup pads its fixed-length version strings with spaces.
    if ($meta.ProductName.TrimEnd() -cne 'Reffold' -or $meta.ProductVersion.TrimEnd().Split('+')[0] -ne $version) { throw "Metadata mismatch: $name" }
}
$archive = [IO.Compression.ZipFile]::OpenRead("$dist/$zip")
try {
    if ($archive.Entries.Count -ne 1 -or $archive.Entries[0].FullName -cne 'Reffold.exe') { throw 'Unexpected ZIP contents.' }
    $entry = $archive.Entries[0].Open()
    try {
        if ((Get-FileHash -InputStream $entry).Hash -ne $expected['Reffold/Reffold.exe']) { throw 'ZIP payload mismatch.' }
    } finally { $entry.Dispose() }
} finally { $archive.Dispose() }

$guide = "$root/docs/START.txt"
if (!(Get-Content -LiteralPath $guide -First 1).StartsWith("Reffold $version ")) { throw 'Check guide version.' }
$stage = (New-Item -ItemType Directory -Path "$root/work/package-$([guid]::NewGuid().ToString('N'))").FullName
New-Item -ItemType Directory -Path "$stage/Optional" | Out-Null
$checks = foreach ($key in $files.Keys) {
    $to = $files[$key]
    Copy-Item -LiteralPath "$dist/$key" -Destination "$stage/$to"
    $hash = (Get-FileHash -LiteralPath "$stage/$to").Hash
    if ($hash -ne $expected[$key]) { throw "Copy failed: $to" }
    "$hash  $to"
}
Copy-Item -LiteralPath $guide -Destination "$stage/START.txt"
$checks += "$((Get-FileHash -LiteralPath "$stage/START.txt").Hash)  START.txt"
$checks | Set-Content -LiteralPath "$stage/SHA256SUMS.txt" -Encoding ascii
$parent = Split-Path -Parent $Destination
if ($parent -and !(Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent | Out-Null }
# Refuse to merge with a previous version, including during simultaneous runs.
[IO.Directory]::Move($stage, $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination))
(Resolve-Path -LiteralPath $Destination).Path
