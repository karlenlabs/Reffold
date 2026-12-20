using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

public partial class GalleryWindow
{
    private enum Tool { None, Picker, Text }
    private Tool _tool;
    private BitmapSource? _original;
    private readonly List<Color> _history = new();
    private int _format;
    private int _regionRequest;
    private bool _drawing;
    private bool _regionResult;
    private Point _regionStart;
    private static readonly string[] Formats = ["HEX", "RGB", "HSL"];

    private double? _textHeight;

    private void UpdateTextHeight() =>
        ExtractedText.Height = Math.Clamp(_textHeight ?? Math.Clamp(ActualHeight - 365, 56, 105),
            56, Math.Max(56, ActualHeight - 320));

    private void AdjustTextHeight(double change)
    {
        _textHeight = ExtractedText.Height + change;
        UpdateTextHeight();
        _textHeight = ExtractedText.Height;
    }

    private void ResizeText(object sender, DragDeltaEventArgs e) => AdjustTextHeight(-e.VerticalChange);

    private void ResetTextHeight(object sender, RoutedEventArgs e)
    {
        _textHeight = null;
        UpdateTextHeight();
        e.Handled = true;
    }

    private void ResizeTextKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Home) ResetTextHeight(sender, e);
        if (e.Key is not (Key.Up or Key.Down)) return;
        AdjustTextHeight(e.Key == Key.Up ? 20 : -20);
        e.Handled = true;
    }

    private void TogglePicker(object sender, RoutedEventArgs e)
    {
        if (_original != null) SetTool(_tool == Tool.Picker ? Tool.None : Tool.Picker);
    }

    private void ToggleText(object sender, RoutedEventArgs e) =>
        SetTool(_tool == Tool.Text ? Tool.None : Tool.Text);

    private void SetTool(Tool tool)
    {
        _regionRequest++;
        _drawing = _regionResult = false;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        TextRegion.Visibility = Loupe.Visibility = WholeText.Visibility = Visibility.Collapsed;
        _tool = tool;
        ColorTool.Visibility = tool == Tool.Picker ? Visibility.Visible : Visibility.Collapsed;
        ExtractedText.Visibility = Visibility.Visible;
        TextTool.Visibility = tool == Tool.Text ? Visibility.Visible : Visibility.Collapsed;
        SetActive(PickerButton, tool == Tool.Picker);
        SetActive(TextButton, tool == Tool.Text);
        SetActive(RegionButton, false);
        RegionButton.Content = "Выделить область";
        if (tool == Tool.Picker) ShowHistory();
        if (tool == Tool.Text) ShowFullText();
        else ExtractedText.Clear();
        if (tool != Tool.None) Viewport.Focus();
        UpdateCursor();
        UpdateEscapeHint();
        UpdateDetailStatus();
    }

    private static void SetActive(Button button, bool active)
    {
        if (active)
        {
            button.SetResourceReference(BackgroundProperty, "SelectedBrush");
            button.SetResourceReference(ForegroundProperty, "SelectedInkBrush");
        }
        else
        {
            button.ClearValue(BackgroundProperty);
            button.ClearValue(ForegroundProperty);
        }
    }

    private void UpdateCursor() => Viewport.Cursor = _tool == Tool.Picker || _drawing ? Cursors.Cross :
        Preview.Width > Viewport.ActualWidth || Preview.Height > Viewport.ActualHeight ? Cursors.SizeAll : Cursors.Hand;

    private void ResetFrameTools()
    {
        if (_tool != Tool.None) SetTool(Tool.None);
        _original = null;
        ZoomPixels.Source = null;
        PickerButton.IsEnabled = RegionButton.IsEnabled = false;
    }

    private void LeaveCanvas(object sender, MouseEventArgs e) => Loupe.Visibility = Visibility.Collapsed;

    // WPF has already accounted for pan, monitor DPI and pixel rounding in this transform.
    private Point SourcePoint(Point cursor)
    {
        if (_original == null || Preview.ActualWidth <= 0 || Preview.ActualHeight <= 0) return new(-1,-1);
        Point local = Viewport.TranslatePoint(cursor, Preview);
        return new(local.X * _original.PixelWidth / Preview.ActualWidth,
                   local.Y * _original.PixelHeight / Preview.ActualHeight);
    }

    internal static string ColorCode(Color c, int format)
    {
        if (format == 0) return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        if (format == 1) return $"rgb({c.R}, {c.G}, {c.B})";
        double r = c.R/255d, g = c.G/255d, b = c.B/255d;
        double max = Math.Max(r, Math.Max(g,b)), min = Math.Min(r, Math.Min(g,b));
        double delta = max-min, light = (max+min)/2;
        double saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2*light - 1));
        double hue = delta == 0 ? 0 : 60 * (max == r ? (g-b)/delta : max == g ? 2+(b-r)/delta : 4+(r-g)/delta);
        return FormattableString.Invariant($"hsl({Math.Round(hue + 360)%360:0}, {saturation*100:0}%, {light*100:0}%)");
    }

    private void NextColorFormat(object sender, RoutedEventArgs e)
    {
        _format = (_format + 1) % Formats.Length;
        ColorFormat.Content = Formats[_format] + " ›";
        ShowHistory();
    }

    private void ShowHistory()
    {
        RecentColors.Children.Clear();
        PickHint.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var color in _history)
        {
            var code = ColorCode(color,_format);
            var button = new Button
            {
                ToolTip = code, Width = 30, Height = 30, MinHeight = 0, Margin = new Thickness(0,0,6,0),
                Padding = new Thickness(0), Background = new SolidColorBrush(color)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, "Копировать " + code);
            button.Click += (_,_) => CopyString(code, "Скопировано " + code);
            RecentColors.Children.Add(button);
        }
    }

    private bool CopyString(string value, string success)
    {
        try
        {
            _copyText(value);
            Report(success);
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            AppErrors.Record(ex);
            Report("Буфер обмена занят");
            return false;
        }
    }

    internal void SampleAt(Point cursor, bool copy)
    {
        var image = _original;
        var source = SourcePoint(cursor);
        if (image == null || source.X < 0 || source.Y < 0 || source.X >= image.PixelWidth || source.Y >= image.PixelHeight)
        {
            Loupe.Visibility = Visibility.Collapsed;
            return;
        }
        int x = (int)source.X, y = (int)source.Y;
        int left = Math.Max(0,x-5), top = Math.Max(0,y-5);
        var bounds = new Int32Rect(left,top,Math.Min(image.PixelWidth,x+6)-left,Math.Min(image.PixelHeight,y+6)-top);
        var pixels = new byte[11*11*4];
        int offset = ((top-y+5)*11 + left-x+5)*4;
        image.CopyPixels(bounds, pixels, 44, offset);
        const int center = (5*11+5)*4;
        var color = Color.FromRgb(pixels[center+2],pixels[center+1],pixels[center]);
        var code = ColorCode(color,_format);
        bool visible = pixels[center+3] != 0;
        SampleChip.Background = visible ? new SolidColorBrush(color) : Brushes.Transparent;
        SampleValue.Text = visible ? code : "Прозрачно";
        SampleValue.FontSize = code.Length > 14 ? 10 : 13;
        ZoomPixels.Source = BitmapSource.Create(11,11,96,96,PixelFormats.Bgra32,null,pixels,44);
        double lx = cursor.X+18+140 <= Viewport.ActualWidth ? cursor.X+18 : cursor.X-158;
        Canvas.SetLeft(Loupe,Math.Max(0,lx));
        Canvas.SetTop(Loupe,Math.Clamp(cursor.Y-65,0,Math.Max(0,Viewport.ActualHeight-140)));
        Loupe.Visibility = Visibility.Visible;
        if (!copy) return;
        if (!visible) { Report("Пиксель полностью прозрачный"); return; }
        if (!CopyString(code,"Скопировано " + code)) return;
        _history.Remove(color);
        _history.Insert(0,color);
        if (_history.Count > 6) _history.RemoveAt(6);
        ShowHistory();
    }

    private void ShowFullText()
    {
        if (_tool != Tool.Text || _regionResult || _drawing || Selected is not { } entry) return;
        string hint = entry.Analysis switch
        {
            AnalysisState.Pending => "Распознаю текст…",
            AnalysisState.NoLanguage => "Установи язык распознавания в параметрах Windows.",
            AnalysisState.Failed => "Не удалось распознать текст. Повтори анализ в сведениях о кадре.",
            _ => "Текст не найден. Попробуй выделить область."
        };
        SetExtracted(entry.Text, hint);
    }

    private void SetExtracted(string text, string hint)
    {
        if (ExtractedText.Text != text)
        {
            ExtractedText.Text = text;
            ExtractedText.ScrollToHome();
        }
        TextHint.Text = text.Length == 0 ? hint : "";
        CopyText.IsEnabled = text.Length != 0;
    }

    private void TextSelectionChanged(object sender, RoutedEventArgs e) =>
        CopyText.Content = ExtractedText.SelectionLength > 0 ? "Копировать часть" : "Копировать";

    private void CopyExtractedText(object sender, RoutedEventArgs e)
    {
        var value = ExtractedText.SelectionLength > 0 ? ExtractedText.SelectedText : ExtractedText.Text;
        if (value.Length > 0) CopyString(value,"Текст скопирован");
    }

    private void RestoreText(object sender, RoutedEventArgs e) => SetTool(Tool.Text);

    private void StartRegion(object sender, RoutedEventArgs e)
    {
        if (_drawing) { SetTool(Tool.Text); return; }
        if (_original == null) return;
        _regionRequest++;
        _drawing = true;
        _regionResult = false;
        WholeText.Visibility = Visibility.Collapsed;
        ExtractedText.Visibility = Visibility.Collapsed;
        SetExtracted("", "Обведи текст на изображении мышью");
        SetActive(RegionButton, true);
        RegionButton.Content = "Отменить выделение";
        Viewport.Focus();
        UpdateCursor();
        UpdateDetailStatus();
    }

    private void BeginRegion(Point point)
    {
        if (_original == null) return;
        var pixel = SourcePoint(point);
        if (pixel.X < 0 || pixel.Y < 0 || pixel.X >= _original.PixelWidth || pixel.Y >= _original.PixelHeight) return;
        _regionStart = point;
        Viewport.CaptureMouse();
        DrawRegion(point);
    }

    private Rect DrawRegion(Point point)
    {
        var start = Preview.TranslatePoint(new Point(),Viewport);
        var selection = Rect.Intersect(new Rect(_regionStart,point),new Rect(start,Preview.RenderSize));
        selection.Intersect(new Rect(Viewport.RenderSize));
        if (selection.IsEmpty) { TextRegion.Visibility = Visibility.Collapsed; return selection; }
        Canvas.SetLeft(TextRegion,selection.Left);
        Canvas.SetTop(TextRegion,selection.Top);
        TextRegion.Width = selection.Width;
        TextRegion.Height = selection.Height;
        TextRegion.Visibility = Visibility.Visible;
        return selection;
    }

    private void FinishRegion(Point point) =>
        AppErrors.Watch(FinishRegionAsync(point), nameof(FinishRegion));

    private async Task FinishRegionAsync(Point point)
    {
        var area = DrawRegion(point);
        Viewport.ReleaseMouseCapture();
        TextRegion.Visibility = Visibility.Collapsed;
        if (area.IsEmpty || area.Width < 3 || area.Height < 3 || _original == null) return;
        await ExtractAreaAsync(area);
    }

    internal async Task ExtractAreaAsync(Rect area)
    {
        if (_original == null || _selected == null || !_drawing) return;
        var start = SourcePoint(area.TopLeft);
        var end = SourcePoint(area.BottomRight);
        int x = Math.Clamp((int)start.X,0,_original.PixelWidth-1);
        int y = Math.Clamp((int)start.Y,0,_original.PixelHeight-1);
        int right = Math.Clamp((int)Math.Ceiling(end.X),x+1,_original.PixelWidth);
        int bottom = Math.Clamp((int)Math.Ceiling(end.Y),y+1,_original.PixelHeight);
        var box = new Int32Rect(x,y,right-x,bottom-y);
        var file = _store.Original(_selected);
        var request = ++_regionRequest;
        _drawing = false;
        _regionResult = true;
        SetActive(RegionButton,false);
        RegionButton.Content = "Выделить область";
        WholeText.Visibility = Visibility.Visible;
        UpdateCursor();
        ExtractedText.Visibility = Visibility.Visible;
        SetExtracted("","Распознаю выделение…");
        UpdateDetailStatus();
        try
        {
            string? text = await Task.Run(() => ReferenceAnalysis.RecognizeAsync(file,box));
            if (request != _regionRequest) return;
            SetExtracted(text ?? "",text == null ? "Нет языка распознавания Windows" : "В выделенной области текст не найден");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or
            InvalidOperationException or ArgumentException or NotSupportedException)
        {
            AppErrors.Record(ex);
            if (request == _regionRequest) SetExtracted("","Не удалось распознать область");
        }
    }
}
