#requires -Version 7.0
# Private project backup. Does not read the user's Reffold library or profile.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw -LiteralPath "$root/src/ReferencePocket/ReferencePocket.csproj")).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
$release = "releases/Reffold-$version"
$job = (New-Item -ItemType Directory -Path "$root/work/backup-$([guid]::NewGuid().ToString('N'))").FullName
$snapshot = (New-Item -ItemType Directory -Path "$job/project").FullName
$hashes = [ordered]@{}
function Copy-SnapshotFile([string]$Path, [string]$As) {
    $source = Get-Item -Force -LiteralPath $Path
    if ($source.PSIsContainer -or ($source.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected source: $Path"
    }
    if (!$As) { $As = [IO.Path]::GetRelativePath($root, $source.FullName).Replace('\','/') }
    if ($hashes.Contains($As) -or $As.StartsWith('..')) { throw "Unexpected path: $As" }
    $target = Join-Path $snapshot $As
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
    $hashes[$As] = (Get-FileHash -LiteralPath $source.FullName).Hash
    Copy-Item -LiteralPath $source.FullName -Destination $target
}
foreach ($file in '.gitignore','Directory.Build.targets','global.json','README.md',
          'work/smoke/PocketSmoke.cs','work/smoke/ReferencePocket.Smoke.csproj',
          'work/setup73/tools.innosetup.7.1.1.nupkg','dist/SHA256SUMS.txt',
          'dist/Reffold/Reffold.exe',"dist/Reffold-$version-win-x64.zip","dist/Reffold-Setup-$version-x64.exe") {
    Copy-SnapshotFile "$root/$file"
}
foreach ($dir in 'src','installer','scripts','tests','prototypes','docs',$release) {
    foreach ($item in Get-ChildItem -LiteralPath "$root/$dir" -File -Recurse -Force) {
        if ($item.FullName -match '\\(bin|obj|\.git|node_modules)\\|\.user$') { continue }
        Copy-SnapshotFile $item.FullName
    }
}
foreach ($item in Get-ChildItem -LiteralPath "$root/dist" -File) {
    if ($item.Extension -in '.png','.gif') { Copy-SnapshotFile $item.FullName }
}
# Include only the exact SDK packs used by the build in a flat offline feed.
$assets = Get-Content -LiteralPath "$root/src/ReferencePocket/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$packages = @($assets.libraries.Keys | Where-Object { $_ -like 'Microsoft.NET.ILLink.Tasks/*' })
foreach ($dep in $assets.project.frameworks.Values.downloadDependencies) {
    if ($dep.version -notmatch '^\[([^,]+), \1\]$') { throw "Expected fixed SDK pack version: $($dep.name)" }
    $packages += "$($dep.name)/$($Matches[1])"
}
if ($packages.Count -lt 5) { throw 'Run Build-Release.ps1 to prepare the win-x64 packs.' }
foreach ($pkg in $packages | Sort-Object -Unique) {
    $folder = $pkg.ToLowerInvariant()
    $name = $folder.Replace('/','.') + '.nupkg'
    Copy-SnapshotFile "$root/work/nuget/$folder/$name" "work/offline/$name"
}
$manifest = 'PROJECT-SHA256.txt'
$hashes.GetEnumerator() | ForEach-Object { "$($_.Value)  $($_.Key)" } |
    Set-Content -LiteralPath "$snapshot/$manifest" -Encoding utf8
$hashes[$manifest] = (Get-FileHash "$snapshot/$manifest").Hash
$zip = "$job/Reffold-$version-project.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($snapshot, $zip, [IO.Compression.CompressionLevel]::Fastest, $false)
$restore = "$job/restored"
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $restore)
if (@(Get-ChildItem -LiteralPath $restore -File -Recurse -Force).Count -ne $hashes.Count) { throw 'File count mismatch' }
foreach ($pair in $hashes.GetEnumerator()) {
    if ((Get-FileHash -LiteralPath "$restore/$($pair.Key)").Hash -ne $pair.Value) { throw "Mismatch: $($pair.Key)" }
}
"$((Get-FileHash $zip).Hash)  $(Split-Path $zip -Leaf)" | Set-Content "$zip.sha256" -Encoding ascii
Write-Host "Restored and verified $($hashes.Count) files."
$zip
