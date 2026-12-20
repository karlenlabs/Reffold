using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ReferencePocket;

internal sealed class TaskbarPocket : IDisposable
{
    internal const string WindowClass = "ReferencePocket.TaskbarStrip";
    private readonly IntPtr _module = Native.GetModuleHandle(null);
    private readonly TaskbarEvents _layout;
    internal int LayoutChecks { get; private set; }
    private readonly DispatcherTimer _feedback;
    private readonly DispatcherTimer _frames;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Strip> _strips = [];
    private Strip? _active;
    private readonly SkinPreference _preference;
    private TaskbarSkin _skin;
    private readonly TaskbarInterop.WindowProcedure _procedure;
    private readonly Dispatcher _dispatcher;
    private bool _menuOpen;
    internal PocketDropTarget? DropTarget => _active?.DropTarget;
    internal bool DropEnabled => DropTarget?.Registered == true;
    internal event Action<string[], BitmapSource?>? ImagesDropped;
    private string? _status;
    private bool _success;
    private bool _light;
    private ImageSource? _latest;

    public IntPtr Taskbar => _active?.Bar ?? IntPtr.Zero;
    internal PocketSettings Settings { get; }
    internal event Action? SettingsRequested;
    public event Action? GalleryRequested;
    public event Action? PasteRequested;
    public event Action? ExitRequested;
    public event Action<bool>? HoverChanged;
    public event Action? PreviewDismissed;
    public event Action<int>? Wheel;
    internal bool IsHovered => !_menuOpen && _active?.IsHovered == true;
    internal bool IsInteracting => _menuOpen || _strips.Any(s => s.IsInteracting);
    internal Native.Rect Bounds => _active?.Bounds ?? default;
    internal TaskbarSkin Skin => _skin;
    internal PocketIcon Icon => Settings.IconFor(_skin);
    internal event Action<TaskbarSkin>? SkinChanged;

    public TaskbarPocket(Dispatcher dispatcher, SkinPreference? preference = null, PocketSettings? settings = null)
    {
        Settings = settings ?? new PocketSettings();
        _preference = preference ?? new SkinPreference();
        _skin = _preference.Load();
        _dispatcher = dispatcher;
        _procedure = ProcessMessage;
        if (!TaskbarInterop.Register(WindowClass, _module, _procedure))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        _layout = new TaskbarEvents(dispatcher, RefreshPosition);
        _frames = new DispatcherTimer(DispatcherPriority.Render, dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
        _frames.Tick += (_, _) =>
        {
            bool moving = false;
            foreach (var strip in _strips) moving |= strip.Tick();
            if (!moving) _frames.Stop();
        };
        _feedback = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2.4) };
        _feedback.Tick += (_, _) =>
        {
            _feedback.Stop();
            _status = null;
            UpdateVisualState();
        };
        Settings.BehaviorChanged += RefreshMotion;
        Settings.IconChanged += Redraw;
        SystemParameters.StaticPropertyChanged += SystemChanged;
    }

    private void SystemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) RefreshMotion();
    }

    private void RefreshMotion() => UpdateVisualState();

    public void Start()
    {
        _light = UsesLightTaskbar();
        _layout.Start(_module);
    }

    public void Dispose()
    {
        SystemParameters.StaticPropertyChanged -= SystemChanged;
        Settings.BehaviorChanged -= RefreshMotion;
        Settings.IconChanged -= Redraw;
        _layout.Dispose();
        _feedback.Stop();
        _frames.Stop();
        foreach (var strip in _strips) strip.DestroyChild();
        _strips.Clear();
        _active = null;
        TaskbarInterop.UnregisterClass(WindowClass, _module);
    }

    public void ShowLatest(ImageSource? image)
    {
        _latest = image;
        Redraw();
    }

    public void Report(string message, bool success = false)
    {
        _status = message;
        _success = success;
        UpdateVisualState(restartConfirmation: success);
        _feedback.Stop();
        _feedback.Start();
    }

    private void RefreshPosition()
    {
        LayoutChecks++;
        var watched = new HashSet<IntPtr>();
        bool ready = true;
        // Refresh each parent independently after a display or Explorer change.
        foreach (var strip in _strips) strip.Found = false;
        foreach (var (bar, secondary) in TaskbarPosition.Enumerate())
        {
            watched.Add(bar);
            if (!TaskbarPosition.TryFind(bar, secondary, out var bounds, out var scale, watched))
            {
                ready = false;
                continue;
            }
            var strip = _strips.Find(s => s.Bar == bar);
            if (strip == null)
            {
                strip = new Strip(this, bar);
                _strips.Add(strip);
            }
            strip.Found = true;
            strip.Place(bounds, scale);
            if (strip.Window == IntPtr.Zero) ready = false;
            if (_active == null && strip.Window != IntPtr.Zero) _active = strip;
        }
        for (int i = _strips.Count - 1; i >= 0; i--)
        {
            var strip = _strips[i];
            if (strip.Found) continue;
            strip.DestroyChild();
            if (_active == strip) _active = null;
            _strips.RemoveAt(i);
        }
        _active ??= _strips.FirstOrDefault(s => s.Window != IntPtr.Zero);
        _layout.Watch(watched, ready && _active != null);
    }

    private void Select(Strip strip)
    {
        if (_active == strip) return;
        _active?.SetHover(false);
        PreviewDismissed?.Invoke();
        _active = strip;
    }

    private IntPtr ProcessMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            _layout.OnMessage(message);
            foreach (var strip in _strips)
                if (strip.Window == window) return strip.ProcessMessage(message, wParam, lParam);
        }
        catch (Exception ex) when (ex is Win32Exception or COMException or System.IO.IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex, "Taskbar.Message");
        }
        return TaskbarInterop.DefWindowProc(window, message, wParam, lParam);
    }

    private double Now => _clock.Elapsed.TotalMilliseconds;

    private void UpdateVisualState(bool restartConfirmation = false)
    {
        _light = UsesLightTaskbar();
        foreach (var strip in _strips) strip.UpdateVisualState(restartConfirmation);
    }

    private void OpenMenu(Strip strip)
    {
        if (_menuOpen || strip.Window == IntPtr.Zero) return;
        Select(strip);
        _menuOpen = true;
        strip.SetHover(false);
        PreviewDismissed?.Invoke();
        var choice = TaskbarInterop.ShowMenu(strip.Window, _status ?? App.ProductName + "   ·   Ctrl+V", _skin);
        _menuOpen = false;
        HandleMenuChoice(choice);
    }

    internal void HandleMenuChoice(uint choice)
    {
        switch (choice)
        {
            case 1: GalleryRequested?.Invoke(); break;
            case 2: PasteRequested?.Invoke(); break;
            case 3: ExitRequested?.Invoke(); break;
            case TaskbarInterop.SettingsCommand: SettingsRequested?.Invoke(); break;
            case >= TaskbarInterop.FirstSkinCommand:
                var skin = (TaskbarSkin)(choice - TaskbarInterop.FirstSkinCommand);
                if (Enum.IsDefined(skin) && !ChooseSkin(skin)) Report("Скин выбран только до перезапуска");
                break;
        }
    }

    internal bool ChooseSkin(TaskbarSkin skin)
    {
        if (_skin != skin)
        {
            _skin = skin;
            SkinChanged?.Invoke(skin);
            UpdateVisualState();
        }
        return _preference.Save(skin);
    }

    private void Redraw()
    {
        foreach (var strip in _strips) strip.Paint();
    }

    // One HWND, drop target and pointer state per Explorer bar. The owner shares
    // the settings, collection, preview and animation timer across displays.
    private sealed class Strip(TaskbarPocket owner, IntPtr bar)
    {
        internal IntPtr Bar => bar;
        internal IntPtr Window { get; private set; }
        internal Native.Rect Bounds { get; private set; }
        internal PocketDropTarget? DropTarget { get; private set; }
        internal bool Found;
        private readonly TaskbarMotion _motion = new();
        private HoverPaste? _paste;
        private double _scale;
        private bool _receiving, _hovered, _pressed, _animating, _dirty;
        internal bool IsHovered => !_receiving && _hovered && !_pressed && Native.IsUnderPointer(Window);
        internal bool IsInteracting => _pressed || _receiving || IsHovered || _animating;

        internal void Place(Native.Rect bounds, double scale)
        {
            if (Window != IntPtr.Zero && !TaskbarInterop.IsWindow(Window)) Reset();
            if (Window == IntPtr.Zero)
            {
                Window = TaskbarInterop.CreatePocket(WindowClass, owner._module, bar);
                if (Window == IntPtr.Zero) return;
                DropTarget = new PocketDropTarget(Window, SetReceiving,
                    (paths, bitmap) => owner._dispatcher.BeginInvoke(() => owner.ImagesDropped?.Invoke(paths, bitmap)));
                _paste = new HoverPaste(Window, owner._dispatcher, () => owner.PasteRequested?.Invoke());
                _dirty = true;
            }

            var changed = !Bounds.Equals(bounds);
            if (changed && owner._active == this) owner.PreviewDismissed?.Invoke();
            _dirty |= Bounds.Width != bounds.Width || _scale != scale;
            Bounds = bounds;
            _scale = scale;
            if (_dirty) Paint();
            if (_dirty) return;
            if (changed || !TaskbarInterop.IsWindowVisible(Window) || TaskbarInterop.IsCoveredBySibling(Window, bounds))
            {
                var client = TaskbarInterop.ToClient(bar, bounds);
                Native.SetWindowPos(Window, IntPtr.Zero, client.Left, client.Top, client.Width, client.Height,
                    Native.PositionWithoutActivation | Native.ShowWhenPositioning);
            }
            if (_hovered && !Native.IsUnderPointer(Window)) SetHover(false);
        }

        private void SetReceiving(bool active)
        {
            if (_receiving == active) return;
            _receiving = active;
            if (active)
            {
                owner.Select(this);
                SetHover(false);
                owner.PreviewDismissed?.Invoke();
            }
            UpdateVisualState();
        }

        private void Reset()
        {
            Window = IntPtr.Zero;
            DropTarget?.Dispose();
            DropTarget = null;
            _paste?.Dispose();
            _paste = null;
            _receiving = _hovered = _pressed = _animating = false;
            _motion.ResetPointer(owner.Now);
            Bounds = default;
            if (owner._active == this) owner.PreviewDismissed?.Invoke();
        }

        internal void DestroyChild()
        {
            var window = Window;
            Reset();
            if (window != IntPtr.Zero && TaskbarInterop.IsWindow(window)) TaskbarInterop.DestroyWindow(window);
        }

        internal IntPtr ProcessMessage(uint message, IntPtr wParam, IntPtr lParam)
        {
            var window = Window;
            switch (message)
            {
                case 0x0021: return new IntPtr(3); // MA_NOACTIVATE
                case 0x0200: // WM_MOUSEMOVE
                    if (!_receiving && !owner._menuOpen && !_hovered)
                    {
                        owner.Select(this);
                        TaskbarInterop.TrackExit(window);
                        SetHover(true);
                    }
                    return IntPtr.Zero;
                case 0x02A3: // WM_MOUSELEAVE
                    SetHover(false);
                    return IntPtr.Zero;
                case 0x0201: // WM_LBUTTONDOWN
                    owner.Select(this);
                    owner.PreviewDismissed?.Invoke();
                    SetPressed(true);
                    return IntPtr.Zero;
                case 0x020A: // WM_MOUSEWHEEL
                    if (!owner._menuOpen)
                    {
                        owner.Select(this);
                        owner.Wheel?.Invoke((short)(wParam.ToInt64() >> 16));
                    }
                    return IntPtr.Zero;
                case 0x0202: // WM_LBUTTONUP
                    SetPressed(false);
                    owner._dispatcher.BeginInvoke(() =>
                    {
                        if (Window != window) return;
                        owner.Select(this);
                        owner.GalleryRequested?.Invoke();
                    });
                    return IntPtr.Zero;
                case 0x0205: // WM_RBUTTONUP
                    owner._dispatcher.BeginInvoke(() => owner.OpenMenu(this));
                    return IntPtr.Zero;
                case 0x0010: // WM_CLOSE
                    owner._dispatcher.BeginInvoke(() => owner.ExitRequested?.Invoke());
                    return IntPtr.Zero;
                case 0x0002: // WM_DESTROY
                    DropTarget?.Dispose();
                    DropTarget = null;
                    break;
                case 0x0082: // WM_NCDESTROY
                    owner._layout.Schedule();
                    Reset();
                    break;
            }
            return TaskbarInterop.DefWindowProc(window, message, wParam, lParam);
        }

        internal void SetHover(bool hover)
        {
            if (_hovered == hover && (hover || !_pressed)) return;
            if (hover) owner._light = UsesLightTaskbar();
            _hovered = hover;
            if (owner._active == this) owner.HoverChanged?.Invoke(hover);
            if (hover) _paste?.Arm();
            else
            {
                _paste?.Dispose();
                _pressed = false;
            }
            UpdateVisualState();
        }

        private void SetPressed(bool pressed)
        {
            if (_pressed == pressed) return;
            _pressed = pressed;
            UpdateVisualState();
        }

        internal void UpdateVisualState(bool restartConfirmation = false)
        {
            _motion.Update(owner.Now, _receiving || _hovered, _pressed, owner._status != null,
                owner._success, owner.Settings.Animate, restartConfirmation);
            _animating = Window != IntPtr.Zero && _motion.IsMoving(owner.Now);
            Paint();
            if (_animating) owner._frames.Start();
        }

        internal bool Tick()
        {
            if (!_animating) return false;
            Paint();
            return _animating = _motion.IsMoving(owner.Now);
        }

        internal void Paint()
        {
            if (Window == IntPtr.Zero || Bounds.Width <= 0) return;
            var surface = RenderSurface(Bounds.Width, _scale, owner._latest, _motion.Frame(owner.Now),
                owner._success, owner._light, owner._skin, _receiving, owner.Icon);
            _dirty = !TaskbarInterop.Paint(Window, surface);
        }
    }

    private static bool UsesLightTaskbar()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is 1;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException) { return false; }
    }

    private static readonly Point CheckStart = new(22.6, 23.5);
    private static readonly Point CheckCorner = new(24.3, 25.1);
    private static readonly Point CheckEnd = new(27, 21.8);

    internal static BitmapSource RenderSurface(int pixels, double scale, ImageSource? latest, TaskbarFrame frame, bool success, bool light,
        TaskbarSkin skin = TaskbarSkin.Pocket, bool receiving = false, PocketIcon? icon = null)
    {
        var visual = new DrawingVisual();
        var artwork = icon ?? PocketArtwork.DefaultFor(skin);
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        var unit = pixels / (scale * 32);
        var compression = frame.MotionAllowed ? 1 - 0.045 * frame.Press : 1;
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(unit, unit));
            // Give the full 32-DIP hit area nonzero alpha on the layered window.
            context.DrawRectangle(Brush(0x03000000), null, new Rect(0, 0, 32, 32));
            if (frame.Hover > 0 || frame.Press > 0 || frame.Lift > 0)
            {
                context.PushOpacity(Math.Max(frame.Hover, Math.Max(frame.Press, frame.Lift * 0.6)));
                context.DrawRoundedRectangle(Brush(light ? 0x20543E7Cu : 0x28E0D6FFu), null, new Rect(1.5, 1.5, 29, 29), 7, 7);
                context.Pop();
            }

            context.PushTransform(new ScaleTransform(compression, compression, 16, 16));
            PocketArtwork.Draw(context, artwork, frame, latest, success);
            context.Pop();

            if (receiving)
            {
                var plus = Stroke(Brush(0xff17372d), 1.5);
                context.DrawEllipse(Brush(0xff9af5d1), Stroke(Brush(0xff224738), .8), new Point(24, 23), 6, 6);
                context.DrawLine(plus, new Point(21,23), new Point(27,23));
                context.DrawLine(plus, new Point(24,20), new Point(24,26));
            }
            else if (frame.Badge > 0 && (!success || PocketArtwork.UsesBadge(artwork)))
                DrawFeedback(context, frame, success, light);
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap(pixels, pixels, scale * 96, scale * 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static void DrawFeedback(DrawingContext context, TaskbarFrame frame, bool success, bool light)
    {
        var (background, mark) = (success, light) switch
        {
            (true, false) => (0xFF204431u, 0xFFABEDC1u),
            (true, true) => (0xFFEAF8EFu, 0xFF216342u),
            (false, false) => (0xFF493521u, 0xFFFFCC83u),
            _ => (0xFFFFF1D9u, 0xFF764916u)
        };
        var color = Brush(mark);
        var badgeSize = frame.MotionAllowed ? 0.9 + 0.1 * frame.Badge : 1;
        context.PushOpacity(frame.Badge);
        context.PushTransform(new ScaleTransform(badgeSize, badgeSize, 24.8, 23.6));
        context.DrawEllipse(Brush(background), Stroke(color, 1), new Point(24.8, 23.6), 4.65, 4.65);
        if (success && frame.Check > 0)
        {
            const double corner = 0.36;
            var pen = Stroke(color, 1.25);
            context.DrawLine(pen, CheckStart, Along(CheckStart, CheckCorner, Math.Min(frame.Check / corner, 1)));
            if (frame.Check > corner)
                context.DrawLine(pen, CheckCorner, Along(CheckCorner, CheckEnd, (frame.Check - corner) / (1 - corner)));
        }
        else if (!success) context.DrawEllipse(color, null, new Point(24.8, 23.6), 1.15, 1.15);
        context.Pop();
        context.Pop();
    }

    private static Point Along(Point from, Point to, double progress) => from + (to - from) * progress;

    private static Pen Stroke(Brush brush, double width) => new(brush, width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    private static SolidColorBrush Brush(uint argb) => new(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
}
