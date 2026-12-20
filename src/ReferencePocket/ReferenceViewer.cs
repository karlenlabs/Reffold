using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ReferencePocket;

public partial class GalleryWindow
{
    private readonly SemaphoreSlim _decoder = new(1, 1);
    private CancellationTokenSource? _loading;
    private string? _originId;
    private string[] _sequence = [];
    private int _position;
    private bool _hideInfo;
    private bool _expanded;
    private bool _previousHideInfo;
    private WindowState _previousState;
    private bool _compactInfo;
    private bool _loadFailed;
    private bool CompactViewer => ActualWidth < 740;

    private bool MatchesFilter(ReferenceEntry entry) => _trash == entry.DeletedAt.HasValue && (!_favoritesOnly || entry.IsFavorite) &&
        (_category == null || entry.EffectiveCategory == _category) &&
        (_collection == null || entry.InCollection(_collection)) &&
        MatchesDiscovery(entry);

    private void OpenCard(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ReferenceCard card }) return;
        if (_selecting || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ToggleMark(card.Id);
            return;
        }
        if (_busy) return;
        var start = CanTransition && CardImage(card) is { } tile ? Departure(card.Id, tile.Bounds) : Rect.Empty;
        _originId = card.Id;
        _galleryOffset = GalleryScroll.VerticalOffset;
        GridView.Visibility = Visibility.Collapsed;
        DetailView.Visibility = Visibility.Visible;
        ShowFrame(card.Id);
        Back.Focus();
        if (!start.IsEmpty)
        {
            // Resolve the destination once, after the details column has its final size.
            UpdateLayout();
            if (_selected == card.Id && Preview.IsVisible)
                MoveThumbnail(card, start, SceneBounds(Preview), Preview, 175);
        }
    }

    private void ShowFrame(string id)
    {
        StopTransition();
        ResetFrameTools();
        SuggestedTags.Children.Clear();
        _selected = id;
        var entry = Selected!;
        _loadFailed = false;
        _compactInfo = false;
        _statusTimer.Stop();
        ResetGalleryStatus();
        DetailMove.Content = _trash ? "Восстановить" : "В корзину";
        DetailScroll.ScrollToTop();
        Preview.Source = GetThumbnail(entry.Id);
        ImageError.Visibility = Visibility.Collapsed;
        ResetZoom();
        RefreshDetail(rebuildSequence: _sequence.Length == 0);
        AppErrors.Watch(LoadPreviewAsync(entry), nameof(LoadPreviewAsync));
    }

    private void LeaveViewer()
    {
        StopTransition();
        ResetFrameTools();
        if (_expanded) SetExpanded(false);
        _loading?.Cancel();
        _loading = null;
        _selected = _originId = null;
        _sequence = [];
        Preview.Source = null;
        DetailView.Visibility = Visibility.Collapsed;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
    }

    private async Task LoadPreviewAsync(ReferenceEntry entry)
    {
        var id = entry.Id;
        // Only one full-resolution bitmap is being decoded, even when an arrow is held down.
        _loading?.Cancel();
        using var request = new CancellationTokenSource();
        _loading = request;
        try
        {
            await _decoder.WaitAsync(request.Token);
            try
            {
                // The next frame may be outside the realized grid. Show its
                // small preview while decoding the full PNG for zoom and tools.
                if (Preview.Source == null && !_decoding.Contains(id))
                {
                    var small = await Task.Run(() => ImageCodec.ReadPreview(_store,entry), request.Token);
                    if (request.IsCancellationRequested) return;
                    if (small != null)
                    {
                        Remember(id,small);
                        Preview.Source = small;
                    }
                }
                var image = await Task.Run(() => ImageCodec.Load(_store.Original(id)), request.Token);
                if (request.IsCancellationRequested) return;
                Preview.Source = image;
                _original = image.Format == PixelFormats.Bgra32 ? image :
                    new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                PickerButton.IsEnabled = RegionButton.IsEnabled = true;
                UpdateImageLayout();
            }
            finally { _decoder.Release(); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException)
        {
            if (request.IsCancellationRequested) return;
            AppErrors.Record(ex);
            _loadFailed = true;
            ImageError.Visibility = Preview.Source == null ? Visibility.Visible : Visibility.Collapsed;
            UpdateDetailStatus();
        }
        finally { if (_loading == request) _loading = null; }
    }

    private void RefreshDetail(bool rebuildSequence = true)
    {
        if (Selected is not { } entry) return;
        // An edited frame may just have left the filter. Keep it open until the user moves on.
        if (rebuildSequence)
            _sequence = MatchingEntries(entry.Id).Select(item => item.Id).ToArray();
        _position = Array.IndexOf(_sequence, entry.Id);
        FrameCounter.Text = $"{_position + 1} / {_sequence.Length}";
        PreviousFrame.IsEnabled = NextFrame.IsEnabled = _sequence.Length > 1;
        DetailFavorite.DataContext = entry;
        PrepareCategoryEditor(entry.Id);
        DetailName.Text = entry.Title;
        UpdateCollectionsLabel(entry);
        var ratio = DisplayRatio(entry.Width, entry.Height);
        DetailMeta.Text = $"{entry.Width} × {entry.Height}  ·  " + (ratio.Length > 0 ? ratio + "  ·  " : "") +
            entry.SavedAt.ToLocalTime().ToString("dd.MM.yyyy");
        DisplayPalette(entry);
        ShowFullText();
        RetryButton.Visibility = !_trash && entry.Analysis is AnalysisState.Failed or AnalysisState.NoLanguage
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshFields(entry);
        UpdateViewerChrome();
        UpdateDetailStatus();
    }

    private void UpdateViewerChrome()
    {
        if (_selected == null) return;
        UpdateTextHeight();
        var compact = CompactViewer;
        bool visible = compact ? _compactInfo : !_hideInfo;
        InfoPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        InfoPanel.Width = compact ? double.NaN : Math.Clamp(ActualWidth * .30, 286, 355);
        Grid.SetColumn(InfoPanel, compact ? 0 : 1);
        if (compact) InfoPanel.SetResourceReference(BackgroundProperty, "PanelBrush");
        else InfoPanel.ClearValue(BackgroundProperty);
        if (compact && visible && _tool != Tool.None) SetTool(Tool.None);
        ImageStage.Visibility = compact && visible ? Visibility.Collapsed : Visibility.Visible;
        BackLabel.Visibility = ActualWidth >= 690 ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(Navigation, ActualWidth < 740 ? 1 : 0);
        Grid.SetColumnSpan(Navigation, ActualWidth < 740 ? 1 : 3);
        PreviousFrame.Width = NextFrame.Width = ActualWidth < 520 ? 29 : 36;
        FrameCounter.FontSize = ActualWidth < 520 ? 12 : 13;
        HeaderCopy.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        InfoToggle.ToolTip = visible ? "Скрыть сведения" : "Показать сведения";
        InfoToggle.SetResourceReference(ForegroundProperty, visible ? "AccentBrush" : "MutedBrush");
        if (visible) InfoToggle.SetResourceReference(BackgroundProperty, "HoverBrush");
        else InfoToggle.ClearValue(BackgroundProperty);
        UpdateEscapeHint();
    }

    private void ToggleInfo(object sender, RoutedEventArgs e)
    {
        StopTransition();
        if (CompactViewer) _compactInfo = !_compactInfo;
        else _hideInfo = !_hideInfo;
        UpdateViewerChrome();
        UpdateDetailStatus();
    }

    private void ToggleExpanded(object sender, RoutedEventArgs e) => SetExpanded(!_expanded);

    private void SetExpanded(bool expand)
    {
        if (expand)
        {
            _previousState = WindowState;
            _previousHideInfo = _hideInfo;
        }
        _expanded = expand;
        _hideInfo = expand || _previousHideInfo;
        _compactInfo = false;
        WindowState = expand ? WindowState.Maximized : _previousState;
        ExpandToggle.Content = expand ? "\uE73F" : "\uE740";
        ExpandToggle.ToolTip = expand ? "Вернуть размер окна (F11)" : "Развернуть просмотр (F11)";
        UpdateViewerChrome();
    }

    private void UpdateEscapeHint() => EscapeHint.Text = _tool != Tool.None ? "Esc · отменить" : CompactViewer && _compactInfo ? "Esc · к кадру" :
        _zoom != null ? "Esc · вписать" : _expanded ? "Esc · вернуть окно" : "Esc · к галерее";

    private void StepFrame(int delta)
    {
        if (_sequence.Length < 2) return;
        var next = _sequence[(_position + delta + _sequence.Length) % _sequence.Length];
        if (Selected is { } current && !MatchesFilter(current)) _sequence = [];
        ShowFrame(next);
    }

    private void PreviousReference(object sender, RoutedEventArgs e) => StepFrame(-1);
    private void NextReference(object sender, RoutedEventArgs e) => StepFrame(1);

    private void HandleViewerKey(KeyEventArgs e)
    {
        if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat) SetExpanded(!_expanded);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
        {
            SaveDetails(this, e);
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C)
        {
            CopyImage(this, e);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        switch (e.Key)
        {
            case Key.I: if (!e.IsRepeat && ImageStage.IsVisible) TogglePicker(this,e); break;
            case Key.T: if (!e.IsRepeat && ImageStage.IsVisible) ToggleText(this,e); break;
            case Key.Left: StepFrame(-1); break;
            case Key.Right: StepFrame(1); break;
            case Key.D0: case Key.NumPad0: ResetZoom(); break;
            case Key.D1: case Key.NumPad1: ShowOriginalSize(this, e); break;
            case Key.OemPlus: case Key.Add: IncreaseZoom(this, e); break;
            case Key.OemMinus: case Key.Subtract: DecreaseZoom(this, e); break;
            default: return;
        }
        e.Handled = true;
    }

    private void UpdateDetailStatus()
    {
        if (Selected is not { } entry) return;
        DetailStatus.Text = _tool == Tool.Picker ? "Клик · скопировать цвет     Колесо · масштаб" :
            _drawing ? "Выдели прямоугольник с текстом" :
            _tool == Tool.Text ? "Можно скопировать весь текст или часть" :
            _loadFailed ? "Не удалось открыть оригинал" :
            _drafts.ContainsKey(entry.Id) ? "Есть несохранённые изменения" :
            entry.Analysis switch
            {
                AnalysisState.Pending => "Анализирую изображение…",
                AnalysisState.Failed => "Ошибка распознавания текста",
                AnalysisState.NoLanguage => "Языки распознавания Windows недоступны",
                _ => CompactViewer ? (_compactInfo ? "Ctrl+S · сохранить" : "Колесо · масштаб") :
                    "← →  Листать     ·     Колесо  Масштаб     ·     Ctrl+C  Копировать"
            };
    }

    // Only keep modified fields. OCR can still supply tags while a note is being edited.
    private sealed record Draft(string? Tags, string? Note, string? Source);
    private readonly Dictionary<string, Draft> _drafts = new();
    private readonly HashSet<string> _saving = new();
    private bool _filling;

    private void RefreshFields(ReferenceEntry entry)
    {
        _drafts.TryGetValue(entry.Id, out var draft);
        PrepareTagInput(entry.Id);
        _filling = true;
        try
        {
            SetText(Tags, draft?.Tags ?? string.Join(", ", entry.Tags));
            SetText(Note, draft?.Note ?? entry.Note);
            SetText(SourceUrl, draft?.Source ?? entry.Source);
        }
        finally { _filling = false; }
        UpdateEditControls(entry.Id);

        static void SetText(TextBox field, string text)
        {
            if (field.Text != text) field.Text = text;
        }
    }

    private void UpdateEditControls(string id)
    {
        bool saving = _saving.Contains(id);
        Tags.IsReadOnly = Note.IsReadOnly = SourceUrl.IsReadOnly = saving;
        TagField.IsEnabled = !saving;
        SaveEdits.IsEnabled = ResetEdits.IsEnabled = !saving;
        DraftBar.Visibility = _drafts.ContainsKey(id) ? Visibility.Visible : Visibility.Collapsed;
        SourceLink.Visibility = IsWebAddress(SourceUrl.Text.Trim()) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EditChanged(object sender, TextChangedEventArgs e)
    {
        if (_filling || Selected is not { } entry) return;
        if (sender == Tags) SuggestTags();
        var draft = new Draft(Tags.Text == string.Join(", ", entry.Tags) ? null : Tags.Text,
            Note.Text == entry.Note ? null : Note.Text, SourceUrl.Text == entry.Source ? null : SourceUrl.Text);
        if (draft is (null, null, null)) _drafts.Remove(entry.Id);
        else _drafts[entry.Id] = draft;
        UpdateEditControls(entry.Id);
        UpdateDetailStatus();
    }

    private void DiscardEdits(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry || _saving.Contains(entry.Id)) return;
        SuggestedTags.Children.Clear();
        TagInput.Clear();
        _drafts.Remove(entry.Id);
        RefreshFields(entry);
        UpdateDetailStatus();
    }

    private void SaveDetails(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(SaveDetailsAsync(sender, e), nameof(SaveDetails));

    private async Task SaveDetailsAsync(object sender, RoutedEventArgs e)
    {
        // A tag still being typed is part of what the user means to save.
        CommitTagInput();
        if (_selected is not { } id || !_drafts.TryGetValue(id, out var draft)) return;
        var source = draft.Source?.Trim();
        if (source is { Length: > 0 } && !IsWebAddress(source))
        {
            if (!InfoPanel.IsVisible) ToggleInfo(sender, e);
            Report("Укажи http:// или https:// в ссылке");
            SourceUrl.Focus();
            return;
        }
        if (!_saving.Add(id)) return;
        SuggestedTags.Children.Clear();
        UpdateEditControls(id);
        var tags = draft.Tags?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            var updated = await _store.UpdateAsync(id, entry => entry with
            {
                ManualTags = tags ?? entry.ManualTags, Note = draft.Note?.Trim() ?? entry.Note, Source = source ?? entry.Source
            });
            _drafts.Remove(id);
            EntryUpdated?.Invoke(updated);
            if (_selected == id) Report("Изменения сохранены");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            if (_selected == id) Report("Не удалось сохранить изменения");
        }
        finally
        {
            _saving.Remove(id);
            if (_selected == id) UpdateEditControls(id);
        }
    }

    private void ExportImage(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(ExportImageAsync(sender, e), nameof(ExportImage));

    private async Task ExportImageAsync(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry) return;
        var dialog = new SaveFileDialog { Filter = "Изображение PNG|*.png", FileName = $"Reference-{entry.SavedAt.ToLocalTime():yyyyMMdd-HHmmss}.png" };
        if (dialog.ShowDialog(this) != true) return;
        var destination = dialog.FileName;
        if (_entries.Any(item => string.Equals(destination, _store.Original(item.Id), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(destination, _store.Thumbnail(item.Id), StringComparison.OrdinalIgnoreCase)))
        {
            Report("Выбери другой файл, чтобы сохранить оригинал");
            return;
        }
        try
        {
            await Task.Run(() => File.Copy(_store.Original(entry.Id), destination, overwrite: true));
            if (_selected == entry.Id) Report("Изображение сохранено");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            Report("Не удалось сохранить изображение");
        }
    }

    // Only show proportions people recognise. Search keeps the exact reduced ratio.
    private static readonly (int W, int H)[] CommonRatios =
        [(1,1), (5,4), (4,3), (3,2), (16,10), (16,9), (2,1), (21,9), (4,5), (3,4), (2,3), (10,16), (9,16), (9,21)];

    internal static string DisplayRatio(int width, int height)
    {
        if (width <= 0 || height <= 0) return "";
        foreach (var (w, h) in CommonRatios)
            if ((long)width * h == (long)height * w) return $"{w}:{h}";
        double value = (double)width / height;
        var nearest = CommonRatios.MinBy(r => Math.Abs(Math.Log(value * r.H / r.W)));
        return Math.Abs(value * nearest.H / nearest.W - 1) <= 0.02 ? $"≈{nearest.W}:{nearest.H}" : "";
    }
}
