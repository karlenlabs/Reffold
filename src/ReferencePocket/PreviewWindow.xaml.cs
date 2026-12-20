using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ReferencePocket;

internal partial class PreviewWindow : Window
{
    private const int Capacity = 4;
    private readonly double _designWidth, _designHeight;
    private readonly TaskbarPocket _pocket;
    private readonly LibraryStore _store;
    private readonly Action _openGallery;
    private readonly Func<string, Task> _copy;
    private readonly DispatcherTimer _show = new();
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _feedback = new() { Interval = TimeSpan.FromSeconds(1.6) };
    private IReadOnlyList<ReferenceEntry> _entries = Array.Empty<ReferenceEntry>();
    private readonly Dictionary<string, ImageSource> _images = new();
    private readonly Queue<(Button Tile, ReferenceEntry Entry)> _pending = new();
    private bool _reading;
    private int _first;
    private int _wheelDelta;
    private bool _copying;
    private bool _loadingCollection;
    internal bool IsWorking => _copying || _reading;
    private int _session;

    internal PreviewWindow(TaskbarPocket pocket, LibraryStore store, Action openGallery, Func<string, Task>? copy = null)
    {
        _pocket = pocket;
        _store = store;
        _openGallery = openGallery;
        _copy = copy ?? ImageCodec.WriteClipboardAsync;
        InitializeComponent();
        (_designWidth, _designHeight) = (Width, Height);
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(PreventActivation);
        };
        _pocket.Settings.BehaviorChanged += Configure;
        Configure();
        _pocket.HoverChanged += OnHover;
        _pocket.PreviewDismissed += Dismiss;
        _pocket.Wheel += Scroll;
        _show.Tick += (_, _) =>
        {
            _show.Stop();
            if (_pocket.IsHovered) Open();
        };
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            if (!_pocket.IsHovered && !IsMouseOver) Dismiss();
        };
        _feedback.Tick += (_, _) => ResetStatus();
        MouseEnter += (_, _) => _hide.Stop();
        MouseLeave += (_, _) => OnHover(false);
        PreviewMouseWheel += (_, e) => { Scroll(e.Delta); e.Handled = true; };
    }

    private static IntPtr PreventActivation(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0021) return IntPtr.Zero; // WM_MOUSEACTIVATE
        handled = true;
        return new IntPtr(3); // MA_NOACTIVATE delivers the click without taking focus.
    }

    private void Configure()
    {
        var options = _pocket.Settings.Options;
        _show.Interval = TimeSpan.FromMilliseconds(options.Delay);
        if (!options.Preview) Dismiss();
        else if (!_pocket.Settings.Animate)
        {
            Slide.BeginAnimation(TranslateTransform.YProperty, null);
            ScrollOffset.BeginAnimation(TranslateTransform.XProperty, null);
            Surface.BeginAnimation(OpacityProperty, null);
            foreach (Button tile in Tiles.Children) Lift(tile, 0);
        }
    }

    internal void OnHover(bool hovering)
    {
        _show.Stop();
        _hide.Stop();
        if (hovering && !IsVisible && _pocket.Settings.Options.Preview) _show.Start();
        else if (!hovering && IsVisible) _hide.Start();
    }

    internal void Open()
    {
        _show.Stop();
        if (IsVisible || !_pocket.Settings.Options.Preview) return;
        _first = _wheelDelta = 0;
        RenderCards();
        ResetStatus();
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (!Native.PlacePreview(handle, _pocket.Taskbar, _pocket.Bounds, _designWidth, _designHeight)) return;
        Show();
        if (_pocket.Settings.Animate)
        {
            Slide.BeginAnimation(TranslateTransform.YProperty, UiMotion.Transition(6, 0, 175));
            Surface.BeginAnimation(OpacityProperty, UiMotion.Transition(0, 1, 150));
        }
    }

    internal void Dismiss()
    {
        _show.Stop();
        _hide.Stop();
        _feedback.Stop();
        _pending.Clear();
        if (!IsVisible) return;
        _session++;
        Hide();
        Tiles.Children.Clear();
        _images.Clear();
    }

    internal void UpdateEntries(IReadOnlyList<ReferenceEntry> entries)
    {
        // OCR and tag updates do not change the order or the thumbnail.
        bool changed = _loadingCollection != _store.IsLoading || entries.Count != _entries.Count ||
            !entries.Select(entry => entry.Id).SequenceEqual(_entries.Select(entry => entry.Id));
        _loadingCollection = _store.IsLoading;
        EmptyHint.Text = _loadingCollection ? "Загружаю коллекцию…" : "Перетащи файл на карман или наведи курсор и нажми Ctrl+V";
        _entries = entries;
        if (!IsVisible || !changed) return;
        _first = 0;
        RenderCards();
        ResetStatus();
    }

    private void RenderCards()
    {
        _pending.Clear();
        int count = _entries.Count;
        Position.Text = count == 0 ? "" : $"{_first + 1} / {count}";
        Back.Visibility = Forward.Visibility = count > Capacity ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Tiles.Children.Clear();
        var keep = new HashSet<string>();
        for (int i = 0; i < Math.Min(count, Capacity); i++)
        {
            var entry = _entries[(_first + i) % count];
            keep.Add(entry.Id);
            _images.TryGetValue(entry.Id, out var image);
            var tile = new Button
            {
                Style = (Style)FindResource("FrameButton"),
                Background = image == null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill },
                Tag = entry.Id,
                RenderTransform = new TranslateTransform()
            };
            AutomationProperties.SetName(tile, $"Копировать · {entry.Title} · {entry.SavedAt.LocalDateTime:dd.MM HH:mm}");
            tile.MouseEnter += (_, _) => Lift(tile, -2);
            tile.MouseLeave += (_, _) => Lift(tile, 0);
            tile.Click += CopyFrame;
            Tiles.Children.Add(tile);
            if (image == null) _pending.Enqueue((tile,entry));
        }
        foreach (var id in _images.Keys)
            if (!keep.Contains(id)) _images.Remove(id);
        if (!_reading) AppErrors.Watch(FillTilesAsync(), nameof(FillTilesAsync));
    }

    private async Task FillTilesAsync()
    {
        _reading = true;
        try
        {
            while (_pending.TryDequeue(out var next))
            {
                var image = await Task.Run(() => ImageCodec.ReadPreview(_store, next.Entry, 320));
                if (image == null || !Tiles.Children.Contains(next.Tile)) continue;
                _images[next.Entry.Id] = image;
                next.Tile.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            }
        }
        finally { _reading = false; }
    }

    private void Lift(Button button, double y)
    {
        var transform = (TranslateTransform)button.RenderTransform;
        if (!_pocket.Settings.Animate)
        {
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            transform.Y = 0;
            return;
        }
        var from = transform.Y;
        transform.Y = y;
        transform.BeginAnimation(TranslateTransform.YProperty, UiMotion.Transition(from, y, 150));
    }

    private void Previous(object sender, RoutedEventArgs e) => Step(-1);
    private void Next(object sender, RoutedEventArgs e) => Step(1);
    private void ShowGallery(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _openGallery();
    }

    private void Scroll(int delta)
    {
        if (!IsVisible && _pocket.IsHovered) Open();
        if (!IsVisible || delta == 0) return;
        if (Math.Sign(delta) != Math.Sign(_wheelDelta)) _wheelDelta = 0;
        _wheelDelta += delta;
        if (Math.Abs(_wheelDelta) < 120) return;
        Step(-Math.Sign(_wheelDelta));
        _wheelDelta %= 120;
    }

    private void Step(int direction)
    {
        if (_entries.Count <= Capacity) return;
        _first = (_first + direction + _entries.Count) % _entries.Count;
        RenderCards();
        ResetStatus();
        if (_pocket.Settings.Animate)
            ScrollOffset.BeginAnimation(TranslateTransform.XProperty, UiMotion.Transition(10 * direction, 0, 160));
    }

    private void CopyFrame(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(CopyFrameAsync(sender, e), nameof(CopyFrame));

    private async Task CopyFrameAsync(object sender, RoutedEventArgs e)
    {
        if (_copying || sender is not Button { Tag: string id }) return;
        _copying = true;
        int session = _session;
        try
        {
            await _copy(_store.Original(id));
            if (session == _session) Report("✓  Изображение скопировано");
        }
        catch (Exception ex) when (ex is IOException or ExternalException or UnauthorizedAccessException or
            InvalidOperationException or NotSupportedException or FileFormatException)
        {
            AppErrors.Record(ex);
            if (session == _session) Report("Не удалось скопировать изображение");
        }
        finally { _copying = false; }
    }

    internal void Report(string message)
    {
        if (!IsVisible) return;
        _feedback.Stop();
        Status.Text = message;
        _feedback.Start();
    }

    private void ResetStatus()
    {
        _feedback.Stop();
        Status.Text = _loadingCollection ? "Ctrl+V · добавить кадр" :
            _entries.Count == 0 ? "Пока нет кадров" : "Клик · скопировать изображение";
    }

}
