using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

internal static class TaskbarInterop
{
    internal delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public IntPtr Procedure;
        public int ClassExtra, WindowExtra;
        public IntPtr Module, Icon, Cursor, Background;
        public string? Menu, Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking { public uint Size, Flags; public IntPtr Window; public uint HoverTime; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Extent { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Blend { public byte Operation, Flags, Alpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageBytes;
        public int XResolution, YResolution;
        public uint Colors, ImportantColors;
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WindowClass windowClass);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    public static extern bool UnregisterClass(string name, IntPtr module);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint extendedStyle, string windowClass, string? title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr module, IntPtr data);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    public static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string windowClass, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr previous, string windowClass, string? title);
    [DllImport("user32")]
    public static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32")]
    public static extern bool IsWindow(IntPtr window);
    [DllImport("user32")]
    public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")]
    public static extern bool GetWindowRect(IntPtr window, out Native.Rect rect);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32")]
    private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Native.Rect points, uint count);
    [DllImport("user32")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32")]
    private static extern bool TrackMouseEvent(ref MouseTracking tracking);
    [DllImport("user32")]
    public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadCursor(IntPtr module, IntPtr id);
    [DllImport("user32")]
    private static extern IntPtr CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? title);
    [DllImport("user32")]
    private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);
    [DllImport("user32")]
    private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")]
    private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32")]
    private static extern bool DeleteObject(IntPtr value);
    [DllImport("user32", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr destination, ref Extent size,
        IntPtr source, ref Native.Point sourcePoint, uint colorKey, ref Blend blend, uint flags);

    public static bool Register(string windowClass, IntPtr module, WindowProcedure procedure)
    {
        var window = new WindowClass
        {
            Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
            Module = module, Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32649)), Name = windowClass
        };
        return RegisterClass(ref window) != 0;
    }

    internal static IntPtr CreateNotifier(string windowClass, IntPtr module) =>
        CreateWindowEx(0x08000080, windowClass, null, 0x80000000,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);

    public static IntPtr CreatePocket(string windowClass, IntPtr module, IntPtr parent)
    {
        const uint layeredNoActivate = 0x00080000 | 0x08000000;
        const uint childClipsSiblings = 0x40000000 | 0x04000000;
        return CreateWindowEx(layeredNoActivate, windowClass, App.ProductName, childClipsSiblings,
            0, 0, 1, 1, parent, IntPtr.Zero, module, IntPtr.Zero);
    }

    public static void TrackExit(IntPtr window)
    {
        var tracking = new MouseTracking { Size = (uint)Marshal.SizeOf<MouseTracking>(), Flags = 2, Window = window };
        TrackMouseEvent(ref tracking);
    }

    public static bool IsMirrored(IntPtr window) => (GetWindowLongPtr(window, -20).ToInt64() & 0x00400000) != 0;

    public static Native.Rect ToClient(IntPtr parent, Native.Rect screenRect)
    {
        MapWindowPoints(IntPtr.Zero, parent, ref screenRect, 2);
        return screenRect;
    }

    public static bool IsCoveredBySibling(IntPtr window, Native.Rect bounds)
    {
        for (var sibling = GetWindow(window, 3); sibling != IntPtr.Zero; sibling = GetWindow(sibling, 3))
            if (IsWindowVisible(sibling) && GetWindowRect(sibling, out var rect) && rect.Intersects(bounds)) return true;
        return false;
    }

    internal const uint SettingsCommand = 4;
    internal const uint FirstSkinCommand = 10;

    internal static void AppendSkinMenu(IntPtr menu, TaskbarSkin current)
    {
        const uint popup = 0x10, check = 0x08;
        var skins = CreatePopupMenu();
        if (skins == IntPtr.Zero) return;
        foreach (var skin in Enum.GetValues<TaskbarSkin>())
            AppendMenu(skins, skin == current ? check : 0, FirstSkinCommand + (uint)skin, skin.ToString());
        // On success the parent menu owns the submenu.
        if (!AppendMenu(menu, popup, (nuint)skins, "Скин")) DestroyMenu(skins);
    }

    public static uint ShowMenu(IntPtr window, string? status, TaskbarSkin skin)
    {
        if (!Native.GetCursorPos(out var point)) return 0;
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return 0;
        try
        {
            if (status is not null)
            {
                AppendMenu(menu, 0x0001, UIntPtr.Zero, status);
                AppendMenu(menu, 0x0800, UIntPtr.Zero, null);
            }
            AppendMenu(menu, 0, new UIntPtr(1), "Открыть галерею");
            AppendMenu(menu, 0, new UIntPtr(2), "Вставить изображение");
            AppendSkinMenu(menu, skin);
            AppendMenu(menu, 0, SettingsCommand, "Настройки Reffold…");
            AppendMenu(menu, 0x0800, UIntPtr.Zero, null);
            AppendMenu(menu, 0, new UIntPtr(3), "Выход");
            return TrackPopupMenuEx(menu, 0x0100 | 0x0080 | 0x0002, point.X, point.Y, window, IntPtr.Zero);
        }
        finally { DestroyMenu(menu); }
    }

    public static bool Paint(IntPtr window, BitmapSource surface)
    {
        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return false;
        var dc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        try
        {
            dc = CreateCompatibleDC(screen);
            if (dc == IntPtr.Zero) return false;
            var size = new Extent { Width = surface.PixelWidth, Height = surface.PixelHeight };
            var stride = size.Width * 4;
            var header = new BitmapHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32
            };
            bitmap = CreateDIBSection(screen, ref header, 0, out var pixels, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero) return false;
            previous = SelectObject(dc, bitmap);
            surface.CopyPixels(System.Windows.Int32Rect.Empty, pixels, stride * size.Height, stride);
            var origin = new Native.Point();
            var blend = new Blend { Alpha = 255, AlphaFormat = 1 };
            return UpdateLayeredWindow(window, screen, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2);
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(dc, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }
}

internal static class TaskbarPosition
{
    private static readonly string[] AdjacentControls = ["WirelessBatteryWidget", "ShellFeedsTaskbarViewWindow", "DynamicContent2"];

    internal static IEnumerable<(IntPtr Handle, bool Secondary)> Enumerate()
    {
        var primary = TaskbarInterop.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero) yield return (primary, false);
        var next = IntPtr.Zero;
        while ((next = TaskbarInterop.FindWindowEx(IntPtr.Zero, next, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            yield return (next, true);
    }

    public static bool TryFind(IntPtr taskbar, bool secondary, out Native.Rect bounds, out double scale,
        HashSet<IntPtr>? watched = null)
    {
        bounds = default;
        scale = 1;
        if (taskbar == IntPtr.Zero || !TaskbarInterop.IsWindowVisible(taskbar) ||
            !TaskbarInterop.GetWindowRect(taskbar, out var bar)) return false;
        var trayWindow = TaskbarInterop.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (trayWindow != IntPtr.Zero) watched?.Add(trayWindow);
        var dpi = Native.GetDpiForWindow(taskbar);
        scale = dpi == 0 ? 1 : dpi / 96.0;
        var mirrored = TaskbarInterop.IsMirrored(taskbar);
        if (trayWindow == IntPtr.Zero || !TaskbarInterop.GetWindowRect(trayWindow, out var tray))
        {
            if (!secondary) return false;
            // Secondary Explorer bars can draw the clock without a TrayNotifyWnd.
            tray = bar;
            int clock = (int)Math.Round(86 * scale);
            if (bar.Height > bar.Width) tray.Top = bar.Bottom - clock;
            else if (mirrored) tray.Right = bar.Left + clock;
            else tray.Left = bar.Right - clock;
        }
        var occupied = new List<Native.Rect>();
        foreach (var windowClass in AdjacentControls)
        {
            var child = TaskbarInterop.FindWindowEx(taskbar, IntPtr.Zero, windowClass, null);
            if (child != IntPtr.Zero) watched?.Add(child);
            if (child != IntPtr.Zero && TaskbarInterop.IsWindowVisible(child) &&
                TaskbarInterop.GetWindowRect(child, out var rect) && rect.Intersects(bar)) occupied.Add(rect);
        }
        return TryPlace(bar, tray, mirrored, scale, occupied, out bounds);
    }

    internal static bool TryPlace(Native.Rect bar, Native.Rect tray, bool mirrored, double scale,
        IReadOnlyList<Native.Rect> occupied, out Native.Rect bounds)
    {
        bounds = default;
        if (tray.Width <= 0 || tray.Height <= 0 || !tray.Intersects(bar)) return false;
        var vertical = bar.Height > bar.Width;
        var gap = Math.Max(1, (int)Math.Round(12 * scale));
        var inset = Math.Max(1, (int)Math.Round(3 * scale));
        var size = Math.Min((int)Math.Round(32 * scale), (vertical ? bar.Width : bar.Height) - inset * 2);
        if (size < (int)Math.Round(20 * scale)) return false;

        var candidate = vertical
            ? Square(bar.Left + (bar.Width - size) / 2, tray.Top - gap - size, size)
            : Square(mirrored ? tray.Right + gap : tray.Left - gap - size, bar.Top + (bar.Height - size) / 2, size);

        while (true)
        {
            var moved = false;
            foreach (var rectangle in occupied)
            {
                var clearance = rectangle;
                if (vertical) clearance.Top -= gap;
                else if (mirrored) clearance.Right += gap;
                else clearance.Left -= gap;
                if (!candidate.Intersects(clearance)) continue;
                candidate = vertical
                    ? Square(candidate.Left, rectangle.Top - gap - size, size)
                    : Square(mirrored ? rectangle.Right + gap : rectangle.Left - gap - size, candidate.Top, size);
                moved = true;
            }
            if (!moved) break;
        }

        if (candidate.Left < bar.Left || candidate.Top < bar.Top || candidate.Right > bar.Right || candidate.Bottom > bar.Bottom)
            return false;
        bounds = candidate;
        return true;
    }

    private static Native.Rect Square(int x, int y, int size) => new() { Left = x, Top = y, Right = x + size, Bottom = y + size };
}
