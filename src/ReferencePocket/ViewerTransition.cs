using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ReferencePocket;

public partial class GalleryWindow
{
    private FrameworkElement? _landing;
    private string? _movingId;

    private bool CanTransition => IsVisible && _preferences.Animate && !AreAnyTouchesOver &&
        InputManager.Current.MostRecentInputDevice is MouseDevice;

    private void WatchTransitionInput()
    {
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopTransition(); };
        PreviewMouseWheel += (_, _) => StopTransition();
        PreviewMouseDown += (_, _) =>
        {
            // Let Back or the same card reverse an unfinished trip from its current position.
            if (_landing == null || Back.IsMouseOver) return;
            if (_selected == null && _landing.IsMouseOver) return;
            StopTransition();
        };
        GalleryScroll.ScrollChanged += (_, e) =>
        {
            if (_selected == null && e.VerticalChange != 0) StopTransition();
        };
        _preferences.BehaviorChanged += CheckMotion;
        Closed += (_, _) => _preferences.BehaviorChanged -= CheckMotion;
    }

    private void CheckMotion()
    {
        if (!_preferences.Animate) StopTransition();
    }

    private void SystemMotionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) CheckMotion();
    }

    private Rect SceneBounds(FrameworkElement element) =>
        new(element.TranslatePoint(new Point(), Scene), element.RenderSize);

    // Mirror ImageBrush.Stretch=Uniform, including the letterboxing in a fixed grid.
    private (FrameworkElement Layer, Rect Bounds)? CardImage(ReferenceCard card)
    {
        if (card.Thumbnail is not { Width: > 0, Height: > 0 } source ||
            Cards.ItemContainerGenerator.ContainerFromItem(card) is not ContentPresenter presenter ||
            !presenter.IsVisible || !presenter.IsArrangeValid ||
            Cards.ItemTemplate.FindName("ThumbnailLayer", presenter) is not Border layer || !layer.IsVisible)
            return null;
        var box = SceneBounds(layer);
        double scale = Math.Min(box.Width / source.Width, box.Height / source.Height);
        if (scale <= 0) return null;
        double w = source.Width * scale, h = source.Height * scale;
        var bounds = new Rect(box.X + (box.Width-w)/2, box.Y + (box.Height-h)/2, w, h);
        if (!SceneBounds(GalleryScroll).Contains(bounds)) return null;
        return (layer, bounds);
    }

    private Rect Departure(string id, Rect fallback)
    {
        if (_movingId != id || MovingImage.Source is not { } source) return fallback;
        return MovingImage.RenderTransform.TransformBounds(new Rect(0,0,source.Width,source.Height));
    }

    private void MoveThumbnail(ReferenceCard card, Rect from, Rect to, FrameworkElement landing, int duration)
    {
        if (!CanTransition || card.Thumbnail is not { Width: > 0, Height: > 0 } source ||
            from.Width <= 0 || from.Height <= 0 || to.Width <= 0 || to.Height <= 0) return;

        // Only a cached thumbnail moves. The underlying view is already interactive,
        // and full-size decoding can finish at any time without changing the route.
        // A clock gets its first tick after this handler. Until then the base
        // transform must be the departure, including on an immediate reversal.
        var scale = new ScaleTransform(from.Width / source.Width, from.Height / source.Height);
        var offset = new TranslateTransform(from.X, from.Y);
        DoubleAnimation Travel(double a, double b) => UiMotion.Transition(a, b, duration, FillBehavior.HoldEnd);
        var transform = new TransformGroup();
        transform.Children.Add(scale);
        transform.Children.Add(offset);
        MovingImage.RenderTransform = transform;
        MovingImage.Source = source;
        _movingId = card.Id;
        _landing = landing;
        landing.Opacity = 0;
        SystemParameters.StaticPropertyChanged += SystemMotionChanged;
        if (landing == Preview && InfoPanel.IsVisible)
        {
            // Give the thumbnail time to clear the rightmost column before revealing fields.
            InfoPanel.Opacity = 0;
            var reveal = UiMotion.Transition(0, 1, 135, FillBehavior.HoldEnd);
            reveal.BeginTime = TimeSpan.FromMilliseconds(40);
            InfoPanel.BeginAnimation(OpacityProperty, reveal);
        }

        var horizontal = Travel(from.X, to.X);
        horizontal.Completed += (_, _) =>
        {
            if (ReferenceEquals(MovingImage.RenderTransform, transform)) StopTransition();
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Travel(scale.ScaleX, to.Width / source.Width));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Travel(scale.ScaleY, to.Height / source.Height));
        offset.BeginAnimation(TranslateTransform.XProperty, horizontal);
        offset.BeginAnimation(TranslateTransform.YProperty, Travel(from.Y, to.Y));
    }

    private void StopTransition()
    {
        if (_landing == null) return;
        SystemParameters.StaticPropertyChanged -= SystemMotionChanged;
        if (_landing == Preview)
        {
            InfoPanel.BeginAnimation(OpacityProperty, null);
            InfoPanel.ClearValue(OpacityProperty);
        }
        _landing.ClearValue(OpacityProperty);
        _landing = null;
        _movingId = null;
        MovingImage.Source = null;
        MovingImage.RenderTransform = Transform.Identity;
    }
}
