using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ReferencePocket;

// Keep the hit area still while the card lifts, including at the bottom edge.
public sealed class CardTile : Border
{
    private readonly TranslateTransform _offset = new();
    public static readonly DependencyProperty ShowActionsProperty = DependencyProperty.Register(
        nameof(ShowActions), typeof(bool), typeof(CardTile), new PropertyMetadata(false));

    public bool ShowActions { get => (bool)GetValue(ShowActionsProperty); private set => SetValue(ShowActionsProperty, value); }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        ShowActions = true;
        Lift(-2, e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ShowActions = false;
        Lift(0, e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        ShowActions = true;
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ShowActions = IsMouseOver || IsKeyboardFocusWithin;
    }

    private void Lift(double y, MouseEventArgs e)
    {
        if (Child == null) return;
        Child.RenderTransform = _offset;
        if (!GalleryWindow.MotionAllowed(this) || e.StylusDevice != null)
        {
            _offset.BeginAnimation(TranslateTransform.YProperty, null);
            _offset.Y = 0;
            return;
        }
        var from = _offset.Y;
        _offset.Y = y;
        _offset.BeginAnimation(TranslateTransform.YProperty, UiMotion.Transition(from, y, 150));
    }
}

// Keep the button in the tab order while hiding its mouse target until the card is hovered.
public sealed class CardAction : Button
{
    public static readonly DependencyProperty RevealedProperty = DependencyProperty.Register(
        nameof(Revealed), typeof(bool), typeof(CardAction),
        new PropertyMetadata(false, (sender, _) => ((CardAction)sender).Reveal()));

    public bool Revealed { get => (bool)GetValue(RevealedProperty); set => SetValue(RevealedProperty, value); }

    private readonly TranslateTransform _slide = new();
    private readonly ScaleTransform _scale = new();

    public CardAction()
    {
        RenderTransformOrigin = new Point(.5, .5);
        var transforms = new TransformGroup();
        transforms.Children.Add(_scale);
        transforms.Children.Add(_slide);
        RenderTransform = transforms;
        Opacity = 0;
        IsHitTestVisible = false;
    }

    private bool Animate => IsLoaded && GalleryWindow.MotionAllowed(this) &&
        InputManager.Current.MostRecentInputDevice is MouseDevice && !AreAnyTouchesOver;

    private void Reveal()
    {
        IsHitTestVisible = Revealed;
        var opacity = Opacity;
        var y = _slide.Y;
        Opacity = Revealed ? 1 : 0;
        _slide.Y = Revealed ? 0 : -3;
        BeginAnimation(OpacityProperty, Animate ? UiMotion.Transition(opacity, Revealed ? 1 : 0, 135) : null);
        _slide.BeginAnimation(TranslateTransform.YProperty, Animate ? UiMotion.Transition(y, Revealed ? 0 : -3, 150) : null);
    }

    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsPressedChanged(e);
        var from = _scale.ScaleX;
        var to = IsPressed && Animate ? .97 : 1;
        _scale.ScaleX = _scale.ScaleY = to;
        var animation = Animate ? UiMotion.Transition(from, to, 160) : null;
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }
}

internal static class UiMotion
{
    internal static DoubleAnimation Transition(double from, double to, int milliseconds, FillBehavior fill = FillBehavior.Stop) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = fill
        };
}
