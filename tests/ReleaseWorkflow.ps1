# Run in a new PowerShell 7 process on Windows after tests/LibraryIntegrity.
# Exercise only our packaged EXE and a fresh copy of the synthetic restored files.
param(
    [string]$Binary = (Join-Path $PSScriptRoot '..\dist\Reffold\Reffold.exe'),
    [switch]$PrimaryOnly
)
$ErrorActionPreference = 'Stop'
$Project = Split-Path -Parent $PSScriptRoot
$Binary = (Resolve-Path -LiteralPath $Binary).Path
$work = Join-Path $Project 'work'
$sample = Get-ChildItem -LiteralPath $work -Directory -Filter 'library-integrity-*' |
    Where-Object { $_.Name -match '^library-integrity-[0-9a-f]{32}$' } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (!$sample) { throw 'Run tests/LibraryIntegrity first.' }
$restored = Join-Path $sample.FullName 'restored'
$entries = @(Get-ChildItem -LiteralPath $restored -Directory)
if ($entries.Count -ne 8) { throw 'Expected a restored test ZIP with eight records.' }
$library = (New-Item -ItemType Directory -Path (Join-Path $work ('workflow-' + [Guid]::NewGuid().ToString('N')))).FullName
foreach ($entry in $entries) {
    if ($entry.Name -notmatch '^[0-9a-f]{64}$') { throw 'Unexpected record name' }
    $target = New-Item -ItemType Directory -Path (Join-Path $library $entry.Name)
    foreach ($file in 'image.png','reference.json','preview.png') {
        $path = Join-Path $entry.FullName $file
        if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $target.FullName }
    }
}
function Test-Originals {
    foreach ($entry in $entries) {
        $file = Join-Path $library ($entry.Name + '\image.png')
        if ((Get-FileHash -LiteralPath $file).Hash -ne $entry.Name) { throw 'Original hash mismatch' }
    }
    'PASS: eight original PNG hashes match'
}
Test-Originals
"EXE SHA256 $((Get-FileHash -LiteralPath $Binary).Hash)"
$info = (Get-Item -LiteralPath $Binary).VersionInfo
if ($info.ProductName -cne 'Reffold' -or $info.FileDescription -cne 'Reffold') { throw 'Unexpected EXE branding' }
'PASS: Reffold product name and file description'
if(Get-Process -Name Reffold,ReferencePocket -ErrorAction SilentlyContinue){throw 'Reffold or ReferencePocket already running'}
Add-Type -AssemblyName UIAutomationClient
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PocketDockProbe {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [DllImport("user32", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr previous, string cls, string name);
    [DllImport("user32")] public static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr window, out Rect bounds);
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32")] public static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder buffer,int len);
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct Info { public int size; public Rect monitor, work; public int flags; }
    [DllImport("user32", EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref Info info);
    public static string VerifyDisplay(IntPtr bar, IntPtr icon, IntPtr gallery) {
        var old = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            var info = new Info { size = Marshal.SizeOf<Info>() };
            if (!GetMonitorInfo(MonitorFromWindow(bar, 2),ref info) || !GetWindowRect(gallery,out var g) ||
                !GetWindowRect(icon,out var i)) throw new Exception("Cannot read screen geometry");
            var w = info.work;
            if (g.Left < w.Left || g.Right > w.Right || g.Top < w.Top || g.Bottom > w.Bottom ||
                g.Right <= g.Left || g.Bottom <= g.Top || !IsWindowVisible(gallery) ||
                GetDpiForWindow(bar) != GetDpiForWindow(gallery)) throw new Exception("Gallery outside target work area");
            var hit = WindowFromPoint(new Point { X=(i.Left+i.Right)/2, Y=(i.Top+i.Bottom)/2 });
            if (GetParent(icon) != bar || hit != icon) {
                var name = new System.Text.StringBuilder(128);
                GetClassName(hit, name, name.Capacity);
                GetWindowRect(hit, out var r);
                GetWindowRect(bar, out var t);
                throw new Exception($"Taskbar strip cannot receive clicks. Hit={name} ({r.Left},{r.Top},{r.Right},{r.Bottom}), " +
                    $"icon=({i.Left},{i.Top},{i.Right},{i.Bottom}), bar=({t.Left},{t.Top},{t.Right},{t.Bottom}), " +
                    $"visible={IsWindowVisible(icon)}, correct parent={GetParent(icon)==bar}, hit sibling={GetParent(hit)==bar}");
            }
            var battery = Child(bar,IntPtr.Zero,"WirelessBatteryWidget");
            var gap = "n/a";
            if (battery != IntPtr.Zero && IsWindowVisible(battery) && GetWindowRect(battery,out var b)) {
                var distance = Math.Max(Math.Max(i.Left-b.Right,b.Left-i.Right),Math.Max(i.Top-b.Bottom,b.Top-i.Bottom));
                if (distance < Math.Round(12 * GetDpiForWindow(bar) / 96.0)) throw new Exception("Battery clearance too small");
                gap = distance.ToString();
            }
            return $"PASS: taskbar hit test, gap={gap}, gallery={g.Right-g.Left}x{g.Bottom-g.Top} inside work area at {GetDpiForWindow(bar)} DPI";
        } finally { SetThreadDpiAwarenessContext(old); }
    }
    public static IntPtr Child(IntPtr parent, IntPtr previous, string cls) => FindWindowEx(parent, previous, cls, null);
}
'@
$taskbar = [PocketDockProbe]::FindWindow('Shell_TrayWnd', $null)
$tray = if ($taskbar -ne [IntPtr]::Zero) { [PocketDockProbe]::Child($taskbar, [IntPtr]::Zero, 'TrayNotifyWnd') } else { [IntPtr]::Zero }
if ($taskbar -eq [IntPtr]::Zero -or $tray -eq [IntPtr]::Zero) {
    throw "The active Windows taskbar is unavailable to this desktop ($([Environment]::UserName))."
}
$taskbarProcess = 0
[void][PocketDockProbe]::GetWindowThreadProcessId($taskbar, [ref]$taskbarProcess)
$owner = (Get-Process -Id $taskbarProcess).ProcessName
if ($owner -ne 'explorer') { throw "Expected Explorer taskbar, found $owner." }
$barBounds = New-Object PocketDockProbe+Rect
$trayBounds = New-Object PocketDockProbe+Rect
[void][PocketDockProbe]::GetWindowRect($taskbar, [ref]$barBounds)
[void][PocketDockProbe]::GetWindowRect($tray, [ref]$trayBounds)
[pscustomobject]@{
    TaskbarOwner = $owner; Bar = "$($barBounds.Left),$($barBounds.Top),$($barBounds.Right),$($barBounds.Bottom)"
    Tray = "$($trayBounds.Left),$($trayBounds.Top),$($trayBounds.Right),$($trayBounds.Bottom)"
} | ConvertTo-Json -Compress
$marker = 'audit' + [Guid]::NewGuid().ToString('N').Substring(0,12)
$tag = 'workflow664'
$url = 'https://example.org/reference'
$env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path ($library + '-temp')).FullName
foreach ($phase in 'edit', 'restart') {
    "Phase $phase"
    if (Get-Process -Name Reffold,ReferencePocket -ErrorAction SilentlyContinue) { throw 'Reffold or ReferencePocket already running' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process -FilePath $Binary -ArgumentList @('--library', ('"' + $library + '"')) -WorkingDirectory $Project -PassThru -WindowStyle Hidden
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        do {
            Start-Sleep -Milliseconds 20
            $app.Refresh()
            $strip = [IntPtr]::Zero
            do {
                $strip = [PocketDockProbe]::Child($taskbar, $strip, 'ReferencePocket.TaskbarStrip')
                $ownerPid = 0
                if ($strip -ne [IntPtr]::Zero) { [void][PocketDockProbe]::GetWindowThreadProcessId($strip, [ref]$ownerPid) }
            } until ($strip -eq [IntPtr]::Zero -or $ownerPid -eq $app.Id)
        } until ($app.HasExited -or ($strip -ne [IntPtr]::Zero -and [PocketDockProbe]::IsWindowVisible($strip)) -or [DateTime]::UtcNow -gt $deadline)
        if ($app.HasExited -or $strip -eq [IntPtr]::Zero -or $ownerPid -ne $app.Id -or -not [PocketDockProbe]::IsWindowVisible($strip)) { throw 'Reffold child window was not found on the taskbar.' }
        "Visible taskbar icon in $($timer.ElapsedMilliseconds) ms"
        $stripBounds = New-Object PocketDockProbe+Rect
        [void][PocketDockProbe]::GetWindowRect($strip, [ref]$stripBounds)
        [void][PocketDockProbe]::GetWindowRect($taskbar, [ref]$barBounds)
        [void][PocketDockProbe]::GetWindowRect($tray, [ref]$trayBounds)
        if ([PocketDockProbe]::GetParent($strip) -ne $taskbar) { throw 'Strip is not an embedded child.' }
        if ($stripBounds.Left -lt $barBounds.Left -or $stripBounds.Top -lt $barBounds.Top -or $stripBounds.Right -gt $barBounds.Right -or $stripBounds.Bottom -gt $barBounds.Bottom) { throw 'Strip lies outside taskbar.' }
        $intersectsTray = $stripBounds.Left -lt $trayBounds.Right -and $stripBounds.Right -gt $trayBounds.Left -and $stripBounds.Top -lt $trayBounds.Bottom -and $stripBounds.Bottom -gt $trayBounds.Top
        if ($intersectsTray) { throw 'Strip overlaps the notification area.' }
        $battery = [PocketDockProbe]::Child($taskbar, [IntPtr]::Zero, 'WirelessBatteryWidget')
        if ($battery -ne [IntPtr]::Zero -and [PocketDockProbe]::IsWindowVisible($battery)) {
            $batteryBounds = New-Object PocketDockProbe+Rect
            [void][PocketDockProbe]::GetWindowRect($battery, [ref]$batteryBounds)
            $intersectsBattery = $stripBounds.Left -lt $batteryBounds.Right -and $stripBounds.Right -gt $batteryBounds.Left -and $stripBounds.Top -lt $batteryBounds.Bottom -and $stripBounds.Bottom -gt $batteryBounds.Top
            if ($intersectsBattery) { throw 'Strip overlaps BatteryHub.' }
        }
        $center = New-Object PocketDockProbe+Point
        $center.X = [int](($stripBounds.Left + $stripBounds.Right) / 2)
        $center.Y = [int](($stripBounds.Top + $stripBounds.Bottom) / 2)
        $hit = [PocketDockProbe]::WindowFromPoint($center)
        [pscustomobject]@{
            TaskbarOwner = $owner; InsideTaskbar = $true; ChildOfTaskbar = $true
            IconSize = "$($stripBounds.Right - $stripBounds.Left) x $($stripBounds.Bottom - $stripBounds.Top)"
            BatteryHubPresent = $battery -ne [IntPtr]::Zero; CenterReceivesMouse = $hit -eq $strip
        } | ConvertTo-Json -Compress
        if ($hit -ne $strip) { throw 'The center point is covered by another window.' }
        [void][PocketDockProbe]::PostMessage($strip,0x0202,[IntPtr]::Zero,[IntPtr]::Zero)
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        do {
            Start-Sleep -Milliseconds 60
            $app.Refresh()
            $gallery = $app.MainWindowHandle
        } until (($gallery -ne [IntPtr]::Zero -and [PocketDockProbe]::IsWindowVisible($gallery)) -or
            $app.HasExited -or [DateTime]::UtcNow -gt $deadline)
        if ($gallery -eq [IntPtr]::Zero -or ![PocketDockProbe]::IsWindowVisible($gallery)) { throw 'Gallery not visible' }
        Start-Sleep -Milliseconds 500
        $root=[System.Windows.Automation.AutomationElement]::FromHandle($gallery)
        if($root.Current.ProcessId -ne $app.Id){throw 'Unexpected gallery owner'}
        if ($root.Current.Name -cnotlike '*Reffold*') { throw 'Missing Reffold gallery title' }
        'PASS: Reffold gallery title'
        [PocketDockProbe]::VerifyDisplay($taskbar,$strip,$gallery)
        $secondary = [IntPtr]::Zero
        if ($PrimaryOnly) { 'SKIP: secondary taskbars excluded by -PrimaryOnly' }
        while (!$PrimaryOnly -and ($secondary = [PocketDockProbe]::Child([IntPtr]::Zero,$secondary,'Shell_SecondaryTrayWnd')) -ne [IntPtr]::Zero) {
            if (![PocketDockProbe]::IsWindowVisible($secondary)) { continue }
            $other = [PocketDockProbe]::Child($secondary,[IntPtr]::Zero,'ReferencePocket.TaskbarStrip')
            $otherPid = 0
            [void][PocketDockProbe]::GetWindowThreadProcessId($other,[ref]$otherPid)
            if ($otherPid -ne $app.Id) { throw 'No secondary strip belonging to the test process' }
            if ($phase -eq 'restart') {
                [void][PocketDockProbe]::PostMessage($gallery,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
                Start-Sleep -Milliseconds 250
                if ([PocketDockProbe]::IsWindowVisible($gallery)) { throw 'Gallery did not collapse' }
            }
            [void][PocketDockProbe]::PostMessage($other,0x0202,[IntPtr]::Zero,[IntPtr]::Zero)
            Start-Sleep -Milliseconds 450
            [PocketDockProbe]::VerifyDisplay($secondary,$other,$gallery)
            [void][PocketDockProbe]::PostMessage($strip,0x0202,[IntPtr]::Zero,[IntPtr]::Zero)
            Start-Sleep -Milliseconds 450
            [PocketDockProbe]::VerifyDisplay($taskbar,$strip,$gallery)
        }
        function Get-TestControl([string]$name) {
            $filter = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $name)
            $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $filter)
            if(!$element -or $element.Current.ProcessId -ne $app.Id){throw "Missing test control $name"}
            return $element
        }
        function Invoke-TestControl([string]$name) {
            $element=Get-TestControl $name
            $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 300
        }
        function Get-FieldPattern([string]$name) {
            (Get-TestControl $name).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        }
        function Wait-ForCount([int]$expected) {
            $counter = Get-TestControl CountLabel
            $deadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                Start-Sleep -Milliseconds 50
                $actual = $counter.Current.Name
            } until ($actual.StartsWith("$expected ") -or [DateTime]::UtcNow -gt $deadline)
            if (!$actual.StartsWith("$expected ")) { throw "Expected $expected, found $actual" }
            "PASS: gallery count $expected"
        }
        Wait-ForCount 8
        if ($phase -eq 'edit') {
            Invoke-TestControl Open
            (Get-FieldPattern Note).SetValue($marker)
            (Get-FieldPattern Tags).SetValue($tag)
            (Get-FieldPattern SourceUrl).SetValue($url)
            Invoke-TestControl SaveEdits
            Invoke-TestControl DetailMove
            Wait-ForCount 7
            Invoke-TestControl UndoMove
            Wait-ForCount 8
            'PASS: trash and undo'
        } else {
            (Get-FieldPattern Search).SetValue($marker)
            Wait-ForCount 1
            Invoke-TestControl Open
            if ((Get-FieldPattern Note).Current.Value -ne $marker -or
                (Get-FieldPattern Tags).Current.Value -ne $tag -or
                (Get-FieldPattern SourceUrl).Current.Value -ne $url) { throw 'Edits missing after restart' }
            'PASS: saved note, tag and source found after process restart'
        }
        [void][PocketDockProbe]::PostMessage($gallery,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
        Start-Sleep -Milliseconds 300
        [void][PocketDockProbe]::PostMessage($strip,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
        if (!$app.WaitForExit(6000) -or $app.ExitCode -ne 0) { throw 'Unexpected exit' }
        'PASS: clean exit'
    } finally {
        if (!$app.HasExited) { Stop-Process -InputObject $app -ErrorAction SilentlyContinue }
    }
}
Test-Originals
