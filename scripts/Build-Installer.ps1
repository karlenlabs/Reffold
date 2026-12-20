#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Stage = (Join-Path $PSScriptRoot '../dist'),
    [switch]$FetchCompiler
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use x64 PowerShell 7 on Windows.' }
$project = Split-Path -Parent $PSScriptRoot
$stage = (Resolve-Path -LiteralPath $Stage).Path
$payload = Join-Path $stage 'Reffold/Reffold.exe'
$hash = (Get-FileHash -LiteralPath $payload).Hash
$sums = Get-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt')
if ($sums -notcontains "$hash  Reffold/Reffold.exe") { throw 'Reffold.exe does not match the release checksums.' }
$meta = (Get-Item -LiteralPath $payload).VersionInfo
if ($meta.ProductName -cne 'Reffold' -or $meta.ProductVersion -notmatch '^\d+\.\d+\.\d+(\+[a-fA-F0-9]+)?$') {
    throw 'Unexpected release metadata.'
}

$version = '7.1.1'
$package = "tools.innosetup.$version.nupkg"
$expected = '116CC1548C861F2F9BB9AEF9B3017ED834E49804B6435853A8B6BA2E8F76BA67'
$cache = New-Item -ItemType Directory -Force -Path "$project/work/setup73"
$archive = Join-Path $cache $package
if (!(Test-Path -LiteralPath $archive)) {
    if (!$FetchCompiler) { throw 'First build requires -FetchCompiler for the pinned NuGet package.' }
    $temp = Join-Path $cache ([guid]::NewGuid().ToString('N') + '.nupkg')
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$version/$package" -OutFile $temp
    if ((Get-FileHash -LiteralPath $temp).Hash -ne $expected) { throw 'Unexpected compiler package.' }
    Move-Item -LiteralPath $temp -Destination $archive
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $expected) { throw 'Compiler package checksum mismatch.' }
$build = New-Item -ItemType Directory -Path (Join-Path $cache ([guid]::NewGuid().ToString('N')))
Expand-Archive -LiteralPath $archive -DestinationPath "$build/compiler"
$iscc = "$build/compiler/tools/ISCC.exe"
if ((Get-AuthenticodeSignature -LiteralPath $iscc).Status -ne 'Valid') { throw 'Invalid ISCC signature.' }

$panel = "$build/Panel.png"
& "$project/installer/Render-Panel.ps1" -Destination $panel
$out = New-Item -ItemType Directory -Path "$build/artifacts"
$versionNumber = $meta.ProductVersion.Split('+')[0]
$filename = "Reffold-Setup-$versionNumber-x64"
& $iscc "--define=Payload=$payload" "--define=Panel=$panel" "--output-dir=$out" "--output-filename=$filename" '--no-ide-signtools' "$project/installer/Reffold.iss" | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed.' }
if ((Get-FileHash -LiteralPath $payload).Hash -ne $hash) { throw 'EXE changed while packaging.' }
$setup = Join-Path $out "$filename.exe"
$setupHash = (Get-FileHash -LiteralPath $setup).Hash
"$setupHash  $filename.exe" | Set-Content -LiteralPath "$setup.sha256" -Encoding ascii
Write-Host "Reffold $versionNumber. Payload SHA-256 $hash"
$setup
