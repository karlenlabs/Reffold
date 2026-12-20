using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ReferencePocket;

internal sealed class HoverPaste(IntPtr window, Dispatcher dispatcher, Action paste) : IDisposable
{
    private Native.KeyboardCallback? _callback;
    private IntPtr _hook;
    private bool _suppressed;

    public bool Arm()
    {
        if (_hook != IntPtr.Zero) return true;
        _callback = OnKeyboard;
        _hook = Native.SetWindowsHookEx(13, _callback, Native.GetModuleHandle(null), 0);
        return _hook != IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _suppressed = false;
    }

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
    {
        if (code != 0 || Marshal.ReadInt32(data) != 0x56)
            return Native.CallNextHookEx(_hook, code, message, data);

        if (message.ToInt32() is 0x101 or 0x105 && _suppressed)
        {
            _suppressed = false;
            return new IntPtr(1);
        }
        if (message.ToInt32() == 0x100 && Native.Down(0x11) && !Native.Down(0x10) && !Native.Down(0x12) &&
            !Native.Down(0x5B) && !Native.Down(0x5C) && Native.IsUnderPointer(window))
        {
            if (!_suppressed) dispatcher.BeginInvoke(paste, DispatcherPriority.Input);
            _suppressed = true;
            return new IntPtr(1);
        }
        return Native.CallNextHookEx(_hook, code, message, data);
    }
}

internal static class Native
{
    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    internal delegate IntPtr KeyboardCallback(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
        public readonly bool Intersects(Rect other) =>
            Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int type, KeyboardCallback callback, IntPtr module, uint threadId);
    [DllImport("user32")]
    public static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32")]
    public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")]
    internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32")]
    private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")]
    private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32")]
    internal static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32", SetLastError = true)]
    internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    internal const uint PositionWithoutActivation = 0x0010;
    internal const uint ShowWhenPositioning = 0x0040;

    public static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public static bool IsUnderPointer(IntPtr window)
    {
        if (window == IntPtr.Zero || !GetCursorPos(out var point)) return false;
        var target = WindowFromPoint(point);
        return target == window || IsChild(window, target);
    }

    internal static bool PlacePreview(IntPtr handle, IntPtr taskbar, Rect icon, double width, double height)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (taskbar == IntPtr.Zero || !TaskbarInterop.GetWindowRect(taskbar, out var bar) ||
            !GetMonitorInfo(MonitorFromWindow(taskbar, 2), ref info)) return false;
        var dpi = GetDpiForWindow(taskbar);
        var scale = (dpi == 0 ? 96 : dpi) / 96.0;
        var work = info.Work;
        int gap = (int)Math.Round(8 * scale);
        int w = Math.Min((int)Math.Round(width * scale), work.Width - 2*gap);
        int h = Math.Min((int)Math.Round(height * scale), work.Height - 2*gap);
        if (w <= 0 || h <= 0) return false;
        int x = icon.Left + (icon.Width - w)/2, y = icon.Top + (icon.Height - h)/2;
        if (bar.Width >= bar.Height)
            y = bar.Top >= work.Top + work.Height/2 ? bar.Top - h - gap : bar.Bottom + gap;
        else
            x = bar.Left >= work.Left + work.Width/2 ? bar.Left - w - gap : bar.Right + gap;
        x = Math.Clamp(x, work.Left + gap, work.Right - w - gap);
        y = Math.Clamp(y, work.Top + gap, work.Bottom - h - gap);
        return PlacePixels(handle, x, y, w, h, topmost: true);
    }

    // WPF can resize the HWND inside WM_DPICHANGED while SetWindowPos is running.
    // Reapply the target pixel bounds once, after the new scale has taken effect.
    private static bool PlacePixels(IntPtr handle, int x, int y, int width, int height, bool topmost = false)
    {
        if (width <= 0 || height <= 0) return false;
        var after = topmost ? new IntPtr(-1) : IntPtr.Zero;
        var flags = PositionWithoutActivation | (topmost ? 0u : 0x0004u);
        if (!SetWindowPos(handle, after, x, y, width, height, flags)) return false;
        if (TaskbarInterop.GetWindowRect(handle, out var actual) && actual.Left == x && actual.Top == y &&
            actual.Width == width && actual.Height == height) return true;
        return SetWindowPos(handle, after, x, y, width, height, flags);
    }

    internal static bool TryWorkArea(IntPtr anchor, out Rect work, out double scale)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        var dpi = GetDpiForWindow(anchor);
        scale = dpi / 96.0;
        work = default;
        if (dpi == 0 || !GetMonitorInfo(MonitorFromWindow(anchor, 2), ref info)) return false;
        work = info.Work;
        return work.Width > 0 && work.Height > 0;
    }

    internal static void CenterSettings(Window window, IntPtr anchor)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !TryWorkArea(anchor, out var work, out var scale)) return;
        int w = Math.Min(work.Width, (int)Math.Round(window.ActualWidth * scale));
        int h = Math.Min(work.Height, (int)Math.Round(window.ActualHeight * scale));
        PlacePixels(handle, work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);
    }

    public static void PlaceGallery(Window window, IntPtr taskbar, bool keepIfInside = false)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (!TryWorkArea(taskbar, out var screen, out var scale) &&
            !TryWorkArea(handle, out screen, out scale)) return;
        if (keepIfInside && TaskbarInterop.GetWindowRect(handle, out var current) &&
            current.Left >= screen.Left && current.Top >= screen.Top &&
            current.Right <= screen.Right && current.Bottom <= screen.Bottom) return;
        var offset = Math.Max(0, Math.Min((int)Math.Round(22 * scale),
            Math.Min(screen.Width - (int)Math.Ceiling(window.MinWidth * scale),
                     screen.Height - (int)Math.Ceiling(window.MinHeight * scale)) / 2));
        var width = Math.Min(Math.Max((int)(screen.Width * .54), (int)(665 * scale)), screen.Width - offset * 2);
        var height = Math.Min(Math.Max((int)(screen.Height * .80), (int)(560 * scale)), screen.Height - offset * 2);
        PlacePixels(handle, screen.Right - width - offset, screen.Bottom - height - offset, width, height);
    }
}
