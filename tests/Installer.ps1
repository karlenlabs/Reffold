#requires -Version 7.0
# Compile a separate installer. Its paths, application ID, login value and shortcuts
# are all private to one run. Never invoke the public setup on a personal profile.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Build,
    [string]$PreviousExe,
    [string]$Stage = (Join-Path $PSScriptRoot '../dist')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = (Resolve-Path -LiteralPath $Build).Path
$iscc = "$build/compiler/tools/ISCC.exe"
if ((Get-AuthenticodeSignature -LiteralPath $iscc).Status -ne 'Valid') { throw 'Invalid compiler.' }
$id = [guid]::NewGuid().ToString('N')
$test = (New-Item -ItemType Directory -Path "$root/work/setup73/test-$id").FullName
$app = Join-Path $test 'Programs\Reffold'
$exe = Join-Path $app 'Reffold.exe'
$remove = Join-Path $app 'unins000.exe'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Reffold.Test." + $id + '_is1'
$run = "HKCU:\Software\ReffoldTests\$id"
$menu = Join-Path $test 'Start Menu\Reffold.lnk'
$desktop = Join-Path $test 'Desktop\Reffold.lnk'
$payload = (Resolve-Path -LiteralPath "$Stage/Reffold/Reffold.exe").Path
$hash = (Get-FileHash -LiteralPath $payload).Hash
if ((Get-Content -LiteralPath "$Stage/SHA256SUMS.txt") -notcontains "$hash  Reffold/Reffold.exe") {
    throw 'Test payload checksum mismatch.'
}
$shell = New-Object -ComObject WScript.Shell
function Assert-Setup([bool]$Pass, [string]$Name) {
    if (!$Pass) { throw "FAIL: $Name" }
    "PASS: $Name"
}
function Build-Trial([string]$InputFile, [string]$Label) {
    & $iscc '--no-ide-signtools' "--define=Payload=$InputFile" "--define=Panel=$build\Panel.png" "--define=TestId=$id" "--define=TestRoot=$test" "--output-dir=$test" "--output-filename=$Label" '--quiet' "$root/installer/Reffold.iss"
    if ($LASTEXITCODE) { throw 'Trial build failed.' }
}
function Invoke-Trial([string]$Path, [string]$Label, [string]$Options = '/SP-', [switch]$Reject) {
    $log = Join-Path $test "$Label.log"
    $p = Start-Process -FilePath $Path -WindowStyle Hidden -PassThru -ArgumentList @('/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES',('/LOG="' + $log + '"'),$Options)
    if (!$p.WaitForExit(60000)) { throw "Timeout for $Label" }
    if ($Reject) {
        Assert-Setup ($p.ExitCode -ne 0) "$Label blocked"
    } else {
        Assert-Setup ($p.ExitCode -eq 0) "$Label returned success"
    }
}
function Wait-Removal {
    for ($i=0; $i -lt 100 -and (Test-Path -LiteralPath $remove); $i++) { Start-Sleep -Milliseconds 100 }
    Assert-Setup (!(Test-Path $remove) -and !(Test-Path $exe) -and !(Test-Path $key)) 'EXE, uninstaller and temporary registration gone'
}
if ((Test-Path $key) -or (Test-Path $run)) { throw 'Existing test registration' }
"Test ID $id"
Build-Trial $payload 'Update'
$update = Join-Path $test 'Update.exe'
$first = $update
$original = $hash
if ($PreviousExe) {
    $prior = (Resolve-Path -LiteralPath $PreviousExe).Path
    if ((Get-Item $prior).VersionInfo.ProductName -ne 'Reffold') { throw 'Expected a previous Reffold build.' }
    $original = (Get-FileHash -LiteralPath $prior).Hash
    Build-Trial $prior 'Previous'
    $first = Join-Path $test 'Previous.exe'
}
$sentinel = New-Item -ItemType Directory -Path "$test\ReferencePocket\Library"
Copy-Item -LiteralPath "$root/prototypes/reffold-pocket/png/3A-classic.png" -Destination "$sentinel\image.png"
$png = (Get-FileHash "$sentinel\image.png").Hash
'manual Aurora' | Set-Content "$test\ReferencePocket\icon.txt"
New-Item -ItemType Directory -Path $app | Out-Null
'Unrelated file' | Set-Content $exe
Invoke-Trial $update 'Unowned' -Reject
Assert-Setup ((Get-Content $exe) -eq 'Unrelated file' -and !(Test-Path $key)) 'Unregistered file left untouched'
Move-Item -LiteralPath $exe -Destination "$test\unrelated.txt"
try {
    Invoke-Trial $first 'Install'
    Assert-Setup ((Get-FileHash $exe).Hash -eq $original) 'First installed executable matches payload'
    Assert-Setup ((Get-ItemProperty $key).InstallLocation.TrimEnd('\') -eq $app) 'Per-user uninstall entry matches path'
    Assert-Setup ($shell.CreateShortcut($menu).TargetPath -eq $exe -and !(Test-Path $desktop)) 'Start menu only by default'
    New-Item -Path $run -Force | Out-Null
    $command = '"' + $exe + '"'
    Set-ItemProperty $run -Name ReferencePocket -Value $command
    $lock = [IO.File]::Open($exe, 'Open', 'Read', 'Read')
    try {
        Invoke-Trial $update 'BusyUpdate' -Reject
        Invoke-Trial $remove 'BusyUninstall' -Reject
    } finally { $lock.Dispose() }
    Assert-Setup ((Get-FileHash $exe).Hash -eq $original -and (Test-Path $menu)) 'Locked copy intact'
    Invoke-Trial $update 'Upgrade' '/DESKTOP=1'
    Assert-Setup ((Get-FileHash $exe).Hash -eq $hash) 'Upgraded copy matches release byte-for-byte'
    Assert-Setup ($shell.CreateShortcut($desktop).TargetPath -eq $exe) 'Desktop link points to upgraded EXE'
    Assert-Setup ((Get-ItemProperty $run).ReferencePocket -eq $command) 'Login command retained on upgrade'
    Invoke-Trial $update 'Repair'
    Assert-Setup ((Get-ChildItem $app -Filter 'unins*.exe').Count -eq 1) 'Only one uninstaller after repair'
    Invoke-Trial $remove 'Remove'
    Wait-Removal
    Assert-Setup (!(Test-Path $menu) -and !(Test-Path $desktop)) 'Both shortcuts removed'
    Assert-Setup ($null -eq (Get-ItemProperty $run).ReferencePocket) 'Matching login command removed'
    Invoke-Trial $update 'Reinstall' '/DESKTOP=1'
    $foreign = "$test\unrelated.txt"
    $link = $shell.CreateShortcut($desktop)
    $link.TargetPath = $foreign
    $link.Save()
    Set-ItemProperty $run -Name ReferencePocket -Value 'Other copy'
    Invoke-Trial $remove 'RemoveAgain'
    Wait-Removal
    Assert-Setup ($shell.CreateShortcut($desktop).TargetPath -eq $foreign) 'Retargeted shortcut retained'
    Assert-Setup ((Get-ItemProperty $run).ReferencePocket -eq 'Other copy') 'Other login command retained'
    Assert-Setup ((Get-FileHash "$sentinel\image.png").Hash -eq $png -and (Get-Content "$test\ReferencePocket\icon.txt") -eq 'manual Aurora') 'Synthetic image and preference preserved'
} finally {
    if ((Test-Path $remove) -and (Test-Path $key)) { Invoke-Trial $remove 'Cleanup' }
    if (Test-Path $run) { Remove-Item -LiteralPath $run }
}
