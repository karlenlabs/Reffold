using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ReferencePocket;

public partial class GalleryWindow
{
    // Zoom is expressed in physical display pixels per source pixel. Null tracks fit on resize.
    private const double MaxZoom = 8;
    private double? _zoom;
    private double _scale = 1;
    private double _fit = 1;
    private Point _center = new(.5, .5);
    private Point _press;
    private Point _last;
    private bool _dragged;
    private Point ViewCenter => new(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);

    private void ViewportResized(object sender, SizeChangedEventArgs e) => UpdateImageLayout();

    private void UpdateImageLayout()
    {
        if (Selected is not { } entry || Viewport.ActualWidth < 1 || Viewport.ActualHeight < 1) return;
        var dpi = VisualTreeHelper.GetDpi(Viewport);
        var width = Math.Max(1, entry.Width) / dpi.DpiScaleX;
        var height = Math.Max(1, entry.Height) / dpi.DpiScaleY;
        var pad = Math.Min(40, Math.Min(Viewport.ActualWidth, Viewport.ActualHeight) * .15);
        _fit = Math.Min(1, Math.Min((Viewport.ActualWidth - pad) / width, (Viewport.ActualHeight - pad) / height));
        _scale = _zoom ?? _fit;
        Preview.Width = width * _scale;
        Preview.Height = height * _scale;
        RenderOptions.SetBitmapScalingMode(Preview, _scale >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        PositionImage(ViewCenter.X - _center.X * Preview.Width, ViewCenter.Y - _center.Y * Preview.Height);
        ZoomPercent.Text = _scale < .01 ? "< 1%" : $"{Math.Round(_scale * 100)}%";
        ZoomIn.IsEnabled = _scale < MaxZoom;
        ZoomOut.IsEnabled = _scale > _fit + 0.000001;
        FitButton.SetResourceReference(ForegroundProperty, _zoom == null ? "AccentBrush" : "InkBrush");
        ActualSize.SetResourceReference(ForegroundProperty, _zoom == 1 ? "AccentBrush" : "InkBrush");
        UpdateEscapeHint();
    }

    private void PositionImage(double left, double top)
    {
        static double Clamp(double position, double extent, double viewport) =>
            extent <= viewport ? (viewport - extent) / 2 : Math.Clamp(position, viewport - extent, 0);
        var x = Clamp(left, Preview.Width, Viewport.ActualWidth);
        var y = Clamp(top, Preview.Height, Viewport.ActualHeight);
        Canvas.SetLeft(Preview, x);
        Canvas.SetTop(Preview, y);
        _center = new Point((ViewCenter.X - x) / Preview.Width, (ViewCenter.Y - y) / Preview.Height);
        UpdateCursor();
        Loupe.Visibility = Visibility.Collapsed;
    }

    private void ResetZoom()
    {
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        _zoom = null;
        _center = new Point(.5, .5);
        UpdateImageLayout();
    }

    private void ZoomAt(double requested, Point anchor)
    {
        if (!Viewport.IsVisible || _selected == null || !double.IsFinite(Preview.Width)) return;
        if (requested <= _fit) { ResetZoom(); return; }
        _zoom = Math.Min(requested, MaxZoom);
        var factor = _zoom.Value / _scale;
        // Keep the source pixel beneath the pointer in place unless we reach an edge.
        var left = anchor.X + (Canvas.GetLeft(Preview) - anchor.X) * factor;
        var top = anchor.Y + (Canvas.GetTop(Preview) - anchor.Y) * factor;
        _center = new Point((ViewCenter.X - left) / (Preview.Width * factor),
                            (ViewCenter.Y - top) / (Preview.Height * factor));
        UpdateImageLayout();
    }

    private void ZoomWheel(object sender, MouseWheelEventArgs e)
    {
        if (Viewport.IsMouseCaptured) return;
        ZoomAt(_scale * Math.Pow(1.25, e.Delta / 120d), e.GetPosition(Viewport));
        if (_tool == Tool.Picker)
            Dispatcher.BeginInvoke(() => { if (_tool == Tool.Picker && Viewport.IsMouseOver) SampleAt(Mouse.GetPosition(Viewport),false); },
                System.Windows.Threading.DispatcherPriority.Loaded);
        e.Handled = true;
    }

    private void IncreaseZoom(object sender, RoutedEventArgs e) => ZoomAt(_scale * 1.25, ViewCenter);
    private void DecreaseZoom(object sender, RoutedEventArgs e) => ZoomAt(_scale / 1.25, ViewCenter);
    private void ShowOriginalSize(object sender, RoutedEventArgs e) => ZoomAt(1, ViewCenter);
    private void FitImage(object sender, RoutedEventArgs e) => ResetZoom();

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (Preview.Source == null) return;
        Viewport.Focus();
        if (_tool == Tool.Picker || _drawing)
        {
            if (_drawing) BeginRegion(e.GetPosition(Viewport));
            else SampleAt(e.GetPosition(Viewport),true);
            e.Handled = true;
            return;
        }
        _press = _last = e.GetPosition(Viewport);
        _dragged = false;
        Viewport.CaptureMouse();
        e.Handled = true;
    }

    private void DragImage(object sender, MouseEventArgs e)
    {
        if (_tool == Tool.Picker) { SampleAt(e.GetPosition(Viewport),false); return; }
        if (!Viewport.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        if (_drawing) { DrawRegion(e.GetPosition(Viewport)); return; }
        DragTo(e.GetPosition(Viewport));
    }

    private void DragTo(Point point)
    {
        if (!_dragged && Math.Abs(point.X - _press.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - _press.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragged = true;
        var delta = point - _last;
        _last = point;
        PositionImage(Canvas.GetLeft(Preview) + delta.X, Canvas.GetTop(Preview) + delta.Y);
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (!Viewport.IsMouseCaptured) return;
        var point = e.GetPosition(Viewport);
        if (_drawing) { FinishRegion(point); e.Handled = true; return; }
        DragTo(point);
        bool click = !_dragged;
        Viewport.ReleaseMouseCapture();
        if (click)
        {
            if (_zoom != null) ResetZoom();
            else ZoomAt(_fit < 1 ? 1 : 2, point);
        }
        e.Handled = true;
    }

    private void CancelDrag(object sender, MouseEventArgs e)
    {
        _dragged = false;
        TextRegion.Visibility = Visibility.Collapsed;
    }
}
