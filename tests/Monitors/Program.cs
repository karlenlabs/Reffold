using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ReferencePocket;

// Live Explorer session, at least two taskbars. No personal library, input injection or login changes.
internal static class MonitorTest
{
    private sealed class TestApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }

    private sealed class FakeStartup : ILoginStartup
    {
        public StartupState Read() => StartupState.Off;
        public StartupState Set(bool enabled) => throw new InvalidOperationException();
    }

    [DllImport("user32")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);

    [STAThread]
    public static int Main()
    {
        var app = new TestApp();
        app.InitializeComponent();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { await Run(app); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }

    private static IntPtr Child(IntPtr bar, string name) =>
        TaskbarInterop.FindWindowEx(bar, IntPtr.Zero, name, null);

    private static Native.Rect Bounds(IntPtr window)
    {
        if (!TaskbarInterop.GetWindowRect(window, out var r)) throw new InvalidOperationException("No window bounds");
        return r;
    }

    private static Native.Rect Verify(Window window, IntPtr bar)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var r = Bounds(hwnd);
        var ok = Native.TryWorkArea(bar, out var work, out var scale);
        Check(ok && window.IsVisible && Native.GetDpiForWindow(hwnd) == Native.GetDpiForWindow(bar) &&
            r.Width > 0 && r.Height > 0 && r.Left >= work.Left && r.Top >= work.Top &&
            r.Right <= work.Right && r.Bottom <= work.Bottom,
            $"{window.GetType().Name} at {scale:P0} ({r.Left},{r.Top}) {r.Width}x{r.Height} inside ({work.Left},{work.Top}) {work.Width}x{work.Height}");
        return r;
    }

    private static async Task Run(App app)
    {
        var bars = TaskbarPosition.Enumerate().Select(pair => pair.Handle).Where(TaskbarInterop.IsWindowVisible).ToArray();
        Check(bars.Length >= 2 && bars.All(b => Child(b, TaskbarPocket.WindowClass) == IntPtr.Zero),
            "At least two Explorer bars available without another Reffold instance");
        var dir = Directory.CreateDirectory(Path.Combine("work", "monitors-" + Guid.NewGuid().ToString("N"))).FullName;
        var store = new LibraryStore(dir);
        using var pocket = new TaskbarPocket(Dispatcher.CurrentDispatcher, new SkinPreference(dir), new PocketSettings(dir));
        app.ConnectSkin(pocket);
        pocket.Start();
        var view = new GalleryWindow(store, preferences:pocket.Settings) { Opacity=0, ShowInTaskbar=false };
        var settings = new SettingsWindow(pocket, new FakeStartup()) { Opacity=0 };
        var preview = new PreviewWindow(pocket, store, () => view.PresentOn(pocket.Taskbar)) { Opacity=0 };
        pocket.GalleryRequested += () => view.PresentOn(pocket.Taskbar);

        // Start on a secondary display, then request the primary one during first Show.
        Native.TryWorkArea(bars[1], out var other, out var dpi);
        view.Left = (other.Left + 20) / dpi;
        view.Top = (other.Top + 20) / dpi;
        foreach (var bar in bars.Concat(bars.Reverse()).Append(bars[0]))
        {
            var strip = Child(bar, TaskbarPocket.WindowClass);
            Check(strip != IntPtr.Zero && TaskbarInterop.IsWindowVisible(strip) &&
                TaskbarInterop.FindWindowEx(bar, strip, TaskbarPocket.WindowClass, null) == IntPtr.Zero, "Exactly one visible pocket");
            var icon = Bounds(strip);
            Native.TryWorkArea(bar, out var work, out var scale);
            var battery = Child(bar, "WirelessBatteryWidget");
            if (battery != IntPtr.Zero && TaskbarInterop.IsWindowVisible(battery))
            {
                var b = Bounds(battery);
                var gap = Math.Max(b.Left - icon.Right, icon.Left - b.Right);
                Check(gap == Math.Round(12 * scale), $"Battery gap {gap}px at {scale:P0}");
            }
            bool preserve = view.IsVisible;
            SendMessage(strip, 0x0202, IntPtr.Zero, IntPtr.Zero);
            await Task.Delay(250);
            Check(pocket.Taskbar == bar && pocket.DropEnabled, "Click and drop target on selected taskbar");
            var rect = Verify(view, bar);
            Check(rect.Width == (int)(work.Width * .54) && rect.Height == (int)(work.Height * .80),
                "Gallery matches target work area without double scaling");
            if (preserve) Check(view.Search.Text == "sample", "Open gallery keeps search across displays");
            view.Search.Text = "sample";
            if (bar == bars[1]) view.Close();
            settings.PresentOn(bar);
            await Task.Delay(120);
            Verify(settings, bar);
            preview.Open();
            await Task.Delay(180);
            var r = Verify(preview, bar);
            Check(r.Width == Math.Round(458 * scale) && r.Height == Math.Round(158 * scale), "Preview size remains stable");
            preview.Dismiss();
        }
        settings.Close();
        view.Hide();
        view.Close();
    }
}
