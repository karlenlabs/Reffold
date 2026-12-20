using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ReferencePocket;

// A small modal name field in the current skin. Returns null when cancelled.
internal static class NamePrompt
{
    internal static string? Ask(Window owner, string title, string initial, string action, Func<string, string?> validate)
    {
        string? result = null;
        var heading = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold };
        var box = new TextBox { Text = initial, MaxLength = LibraryStore.CollectionNameLimit, MinWidth = 300, Margin = new Thickness(0, 14, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        var error = new TextBlock { FontSize = 12, Margin = new Thickness(1, 6, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        error.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 90, Padding = new Thickness(12, 5, 12, 5) };
        var ok = new Button
        {
            Content = action, IsDefault = true, MinWidth = 100, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)Application.Current.FindResource("PrimaryButton")
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var content = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        content.Children.Add(heading);
        content.Children.Add(box);
        content.Children.Add(error);
        content.Children.Add(buttons);
        var frame = new Border { Child = content, BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "WindowEdgeBrush");
        var window = new Window
        {
            Owner = owner, Title = title, Content = frame, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        window.SetResourceReference(Control.BackgroundProperty, "PanelBrush");
        window.SetResourceReference(Control.ForegroundProperty, "InkBrush");
        window.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) window.DragMove(); };
        box.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        ok.Click += (_, _) =>
        {
            var name = box.Text.Trim();
            if (validate(name) is { } problem)
            {
                error.Text = problem;
                error.Visibility = Visibility.Visible;
                box.Focus();
                return;
            }
            result = name;
            window.DialogResult = true;
        };
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? result : null;
    }
}
