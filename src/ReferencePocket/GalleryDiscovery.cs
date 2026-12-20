using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ReferencePocket;

public partial class GalleryWindow
{
    internal event Action? IndexRequested;
    internal event Action? StopIndexRequested;
    private readonly Dictionary<string,(ReferenceEntry Entry, string Text)> _indexes = new();
    private string[] _terms = [];
    private CancellationTokenSource? _indexBuild;
    private bool WaitingForIndex => _terms.Length != 0 && _indexBuild != null;

    // Prepare the searchable strings once per version of a record. Only the UI
    // thread touches the live dictionary and the current query.
    private void PrepareSearch() =>
        AppErrors.Watch(PrepareSearchAsync(), nameof(PrepareSearch));

    private async Task PrepareSearchAsync()
    {
        if (_indexBuild != null) return;
        if (_indexes.Count > 0)
        {
            var ids = _entries.Select(e => e.Id).ToHashSet();
            foreach (var id in _indexes.Keys.Where(id => !ids.Contains(id)).ToArray()) _indexes.Remove(id);
        }
        // A small library, or a single edit in a ready library, is cheaper
        // to resolve on demand. A background rebuild here would reset selection.
        if (_entries.Count <= 96) return;
        var pending = _entries.Where(e => !_indexes.TryGetValue(e.Id, out var old) ||
            !ReferenceEquals(e, old.Entry)).ToArray();
        if (pending.Length <= 8) return;
        using var request = new CancellationTokenSource();
        _indexBuild = request;
        var snapshot = _entries;
        try
        {
            var strings = await Task.Run(() =>
            {
                var values = new string[pending.Length];
                for (int i = 0; i < pending.Length; i++)
                {
                    request.Token.ThrowIfCancellationRequested();
                    values[i] = ReferenceSearch.Index(pending[i]);
                }
                return values;
            }, request.Token);
            if (request.IsCancellationRequested) return;
            for (int i = 0; i < pending.Length; i++)
                _indexes[pending[i].Id] = (pending[i], strings[i]);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        finally { if (_indexBuild == request) _indexBuild = null; }

        if (!ReferenceEquals(snapshot, _entries)) PrepareSearch();
        if (!IsVisible || _terms.Length == 0 || WaitingForIndex) return;
        if (_selected == null) RenderGrid(resetScroll: false);
        else RefreshDetail();
    }

    private void ReleaseSearch()
    {
        _indexBuild?.Cancel();
        _indexBuild = null;
        _indexes.Clear();
        _indexes.TrimExcess();
    }

    private string? _color;
    private ReferenceEntry? _similar;
    private sealed record Results(string Text, string? Category, bool Favorites, string? Color, int Limit, double Offset,
        string? Collection = null);
    private Results? _previousResults;
    private VisualProfile? _shownPalette;

    private void RequestIndex(object sender, RoutedEventArgs e) => IndexRequested?.Invoke();
    private void CancelIndex(object sender, RoutedEventArgs e) => StopIndexRequested?.Invoke();

    internal void IndexProgress(string? text)
    {
        AnalyzeLibrary.IsEnabled = !_loadingCollection && text == null;
        StopIndex.Content = text + "   ×";
        StopIndex.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateFooterHint();
    }

    // Relative luminance (sRGB, WCAG) decides whether the code is drawn dark or light.
    private static double Luminance(int rgb)
    {
        static double Channel(int value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(rgb >> 16 & 255) + 0.7152 * Channel(rgb >> 8 & 255) + 0.0722 * Channel(rgb & 255);
    }

    private static SolidColorBrush Paint(int rgb) =>
        new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private void InitializeDots()
    {
        foreach (var (name, color) in VisualProfile.Families)
        {
            var dot = new Ellipse { Width = 17, Height = 17, Fill = Paint(color),
                Stroke = new SolidColorBrush(Color.FromArgb(54, 74, 73, 92)), StrokeThickness = 1 };
            var button = new Button
            {
                Tag = name, Content = dot, ToolTip = name, Width = 28, Height = 29, MinHeight = 0,
                Padding = new Thickness(0), BorderThickness = new Thickness(1.5),
                Background = Brushes.Transparent
            };
            AutomationProperties.SetName(button, "Цвет · " + name);
            AutomationProperties.SetAutomationId(button, "Color" + ColorDots.Children.Count);
            button.Click += (_, _) => SetColor(_color == name ? null : name);
            ColorDots.Children.Add(button);
        }
    }

    private void ResetColor(object sender, RoutedEventArgs e) => SetColor(null);

    private void SetColor(string? color)
    {
        EndSelection();
        _color = color;
        _limit = PageSize;
        RenderGrid(resetScroll: true);
    }

    private void DisplayFilters()
    {
        bool similar = _similar != null;
        ColorFilters.Visibility = similar ? Visibility.Collapsed : Visibility.Visible;
        SimilarBar.Visibility = similar ? Visibility.Visible : Visibility.Collapsed;
        ClearColor.Content = _color == null ? "Все цвета" : $"{_color}  ×";
        ClearColor.SetResourceReference(BackgroundProperty, _color == null ? "SurfaceBrush" : "SelectedBrush");
        ClearColor.SetResourceReference(ForegroundProperty, _color == null ? "InkBrush" : "SelectedInkBrush");
        foreach (Button button in ColorDots.Children)
        {
            bool selected = (string)button.Tag == _color;
            if (selected)
            {
                button.SetResourceReference(BorderBrushProperty, "AccentBrush");
                FilterDot.Fill = ((Ellipse)button.Content).Fill;
            }
            else button.BorderBrush = Brushes.Transparent;
            AutomationProperties.SetItemStatus(button, selected ? "Выбрано" : "");
        }
    }

    private bool MatchesDiscovery(ReferenceEntry entry)
    {
        if (_similar != null && (entry.Id == _similar.Id || entry.Visual is not { Palette.Length: > 0 })) return false;
        if (_color != null && entry.Visual?.Palette.Any(c => VisualProfile.Family(c) == _color) != true) return false;
        if (_terms.Length == 0) return true;
        if (!_indexes.TryGetValue(entry.Id, out var cached) || !ReferenceEquals(cached.Entry, entry))
        {
            if (_indexBuild != null) return false;
            _indexes[entry.Id] = cached = (entry, ReferenceSearch.Index(entry));
        }
        return ReferenceSearch.Matches(cached.Text, _terms);
    }

    private void ShowSimilar(object sender, RoutedEventArgs e)
    {
        if (_trash || Selected is not { Visual.Palette.Length: > 0 } anchor) return;
        _previousResults ??= new(Search.Text, _category, _favoritesOnly, _color, _limit, _galleryOffset, _collection);
        _similar = anchor;
        SimilarPreview.Source = GetThumbnail(anchor.Id);
        if (SimilarPreview.Source == null) AppErrors.Watch(LoadSimilarThumbnailAsync(anchor), nameof(LoadSimilarThumbnailAsync));
        _category = _color = _collection = null;
        _favoritesOnly = false;
        _galleryOffset = 0;
        _limit = PageSize;
        Search.Clear();
        ReturnToGrid();
        ExitSimilar.Focus();
    }

    private async Task LoadSimilarThumbnailAsync(ReferenceEntry anchor)
    {
        var image = await Task.Run(() => ImageCodec.ReadPreview(_store,anchor,96));
        if (IsVisible && ReferenceEquals(_similar,anchor)) SimilarPreview.Source = image;
    }

    private void ResetDiscovery()
    {
        _color = null;
        _similar = null;
        _previousResults = null;
        SimilarPreview.Source = null;
    }

    private void CloseSimilar(object sender, RoutedEventArgs e)
    {
        if (_previousResults is not { } prior) return;
        EndSelection();
        ResetDiscovery();
        _category = prior.Category;
        _collection = prior.Collection;
        _favoritesOnly = prior.Favorites;
        _color = prior.Color;
        Search.Text = prior.Text;
        _limit = prior.Limit;
        RenderGrid(resetScroll: false);
        Search.Focus();
        GalleryScroll.ScrollToVerticalOffset(prior.Offset);
    }

    private void DisplayPalette(ReferenceEntry entry)
    {
        var profile = entry.Visual;
        FindSimilar.Visibility = !_trash && profile is { Palette.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        FindSimilar.IsEnabled = _entries.Any(item => item.Id != entry.Id && item.DeletedAt == null && item.Visual is { Palette.Length: > 0 });
        PaletteBlock.Visibility = profile is { Palette.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(_shownPalette, profile)) return;
        _shownPalette = profile;
        PaletteSwatches.Children.Clear();
        if (profile == null) return;
        ColorHint.Text = "Клик · копировать HEX";
        // Up to three colors in a row; four to six wrap to two rows so every code stays readable.
        int count = profile.Palette.Length;
        PaletteSwatches.Rows = 0;
        PaletteSwatches.Columns = count <= 3 ? count : (count + 1) / 2;
        foreach (var rgb in profile.Palette)
        {
            string hex = $"#{rgb:X6}";
            var roles = new List<string>();
            if (rgb == profile.Palette[0]) roles.Add("основной");
            if (rgb == profile.Background) roles.Add("фон");
            if (rgb == profile.Accent) roles.Add("акцент");
            var label = string.Join(" · ", roles.Append(hex));
            var swatch = new Button
            {
                Background = Paint(rgb), MinHeight = 32, Padding = new Thickness(0),
                Margin = new Thickness(0,0,5,5), ToolTip = label, Tag = hex,
                Content = new TextBlock
                {
                    Text = hex, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
                    Foreground = Luminance(rgb) > 0.179 ? Paint(0x1C1B22) : Brushes.White
                }
            };
            AutomationProperties.SetName(swatch, "Копировать " + label);
            AutomationProperties.SetAutomationId(swatch, "Swatch" + PaletteSwatches.Children.Count);
            swatch.MouseEnter += (_, _) => ColorHint.Text = roles.Count > 0 ? $"{roles[^1]} · {hex}" : hex;
            swatch.MouseLeave += (_, _) => ColorHint.Text = "Клик · копировать HEX";
            swatch.Click += (_, _) =>
            {
                if (CopyString(hex, $"Скопировано {hex}")) ColorHint.Text = "Скопировано";
            };
            PaletteSwatches.Children.Add(swatch);
        }
    }

    private static readonly string[] CommonTags =
    [
        "тёмная тема", "светлая тема", "минимализм", "типографика", "градиент", "стекло",
        "боковое меню", "навигация", "карточки", "кнопки", "форма входа", "мобильное приложение",
        "плеер", "каталог", "настройки", "дашборд", "лендинг", "профиль"
    ];

    private void SuggestTags()
    {
        SuggestedTags.Children.Clear();
        if (!TagInput.IsKeyboardFocused || Tags.IsReadOnly) return;
        string prefix = ReferenceSearch.Normalize(TagInput.Text.Split(',')[^1].Trim());
        if (prefix.Length == 0) return;
        var used = SplitTags(Tags.Text).Concat(TagInput.Text.Split(',').SkipLast(1))
            .Select(tag => ReferenceSearch.Normalize(tag.Trim())).ToHashSet();
        var suggestions = _entries.Where(item => item.DeletedAt == null)
            .SelectMany(item => item.Tags).Concat(CommonTags)
            .Where(tag => tag.Length > 0 && ReferenceSearch.Normalize(tag).StartsWith(prefix, StringComparison.Ordinal)
                && !used.Contains(ReferenceSearch.Normalize(tag)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4);
        foreach (var tag in suggestions)
        {
            var button = new Button
            {
                Content = tag, ToolTip = tag, FontSize = 12, MinHeight = 26, MaxWidth = 210,
                Margin = new Thickness(0,6,5,0), Padding = new Thickness(8,2,8,2)
            };
            button.Click += (_, _) => CompleteTag(tag);
            SuggestedTags.Children.Add(button);
        }
    }

    private void CompleteTag(string tag)
    {
        if (Tags.IsReadOnly) return;
        // Anything typed before the last comma is committed together with the picked tag.
        if (AddTags(TagInput.Text.Split(',').SkipLast(1).Append(tag))) TagInput.Clear();
        SuggestedTags.Children.Clear();
        TagInput.Focus();
    }
}
