#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Baseline)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$old = (Resolve-Path -LiteralPath $Baseline).Path
$project = 'tests/CollectionCompatibility'
$app = 'src/ReferencePocket'
if (([xml](Get-Content "$old/$app/ReferencePocket.csproj" -Raw)).Project.PropertyGroup.Version -ne '1.1.2') {
    throw 'Expected the extracted Reffold 1.1.2 project backup.'
}
$job = (New-Item -ItemType Directory -Path "$root/work/compat-$([guid]::NewGuid().ToString('N'))").FullName
Write-Host "Workspace $job"

# Compile the restored sources in a disposable tree. No writes to the original backup.
$legacy = "$job/legacy"
New-Item -ItemType Directory -Path "$legacy/$app", "$legacy/$project" | Out-Null
Copy-Item "$old/global.json", "$old/Directory.Build.targets" $legacy
Copy-Item "$old/$app/*.cs", "$old/$app/*.xaml" "$legacy/$app"
Copy-Item "$old/$app/Icons" "$legacy/$app" -Recurse
Copy-Item "$PSScriptRoot/Program.cs" "$legacy/$project"
(Get-Content "$old/tests/LibraryIntegrity/LibraryIntegrity.csproj" -Raw).Replace('LibraryIntegrity','CollectionCompatibility') |
    Set-Content "$legacy/$project/CollectionCompatibility.csproj"

function Build-CompatibilityClient($source, $feed, $major) {
    Push-Location $source
    try {
        $sdk = dotnet --version
        if ($LASTEXITCODE -or $sdk -notlike "$major.*") { throw "Expected .NET $major SDK" }
        Write-Host "Building with SDK $sdk"
        dotnet build "$project/CollectionCompatibility.csproj" -c Release -o "$job/net$major" --source "$feed/work/offline" -p:NuGetAudit=false -warnaserror -v:q
        if ($LASTEXITCODE) { throw "Build failed on SDK $sdk" }
    } finally { Pop-Location }
}

Build-CompatibilityClient $legacy $old 8
Build-CompatibilityClient $root $root 10
$host10 = if (Test-Path "$root/work/dotnet/dotnet.exe") { "$root/work/dotnet/dotnet.exe" } else { 'dotnet' }
Push-Location $job
try {
    dotnet net8/CollectionCompatibility.dll seed
    if ($LASTEXITCODE) { throw 'Seed failed' }
    Copy-Item seed working -Recurse
    & $host10 net10/CollectionCompatibility.dll upgrade
    if ($LASTEXITCODE) { throw 'Upgrade failed' }
    dotnet net8/CollectionCompatibility.dll rollback
    if ($LASTEXITCODE) { throw 'Rollback failed' }
} finally { Pop-Location }
