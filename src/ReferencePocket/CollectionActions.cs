using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ReferencePocket;

public partial class GalleryWindow
{
    internal event Action? CollectionChanged;
    internal event Action<string>? VisualRequested;
    private readonly HashSet<string> _marked = new(StringComparer.Ordinal);
    private string[] _undo = [];
    private bool _trash;
    private bool _selecting;
    private bool _busy;
    private bool _stopImport;
    private int _matchCount;

    private IEnumerable<ReferenceEntry> MatchingEntries(string? include = null)
    {
        var matches = _entries.Where(entry => entry.Id == include || MatchesFilter(entry));
        if (_similar is { } anchor)
            return matches.Select(entry => (Entry: entry, Difference: VisualProfile.Difference(anchor, entry)))
                .Where(pair => pair.Difference <= VisualProfile.SimilarityLimit || pair.Entry.Id == include)
                .OrderBy(pair => pair.Difference).Select(pair => pair.Entry);
        return _trash ? matches.OrderByDescending(entry => entry.DeletedAt) : matches;
    }

    private void UpdateCollectionHeader()
    {
        CollectionTitle.Text = _trash ? "Корзина" : _collection ?? "Галерея";
        SortHint.Text = _trash ? "Сначала недавно удалённые" : "Сначала новые";
        SearchHint.Text = _trash ? "Найти в корзине" : "Найти референс";
        CountLabel.Visibility = ActualWidth >= 560 && !_collectionEmpty ? Visibility.Visible : Visibility.Collapsed;
        SelectImages.Visibility = _collectionEmpty ? Visibility.Collapsed : Visibility.Visible;
        AddImage.Visibility = !_trash && ActualWidth >= 635 ? Visibility.Visible : Visibility.Collapsed;
        // The narrowest header and the trash header have no room; settings remain in the ⋯ menu.
        SettingsButton.Visibility = !_trash && ActualWidth >= 560 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTrash.Visibility = _trash && !_selecting && Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTrash.IsEnabled = _matchCount > 0 && !_busy;
        SelectImages.IsEnabled = _matchCount > 0 && !_busy;
        SelectImages.Content = _selecting ? "Отмена" : "Выбрать";
    }

    private void UpdateFooterHint()
    {
        bool occupied = CancelImport.Visibility == Visibility.Visible || StopIndex.Visibility == Visibility.Visible ||
            UndoMove.Visibility == Visibility.Visible || ImportDetails.Visibility == Visibility.Visible;
        GridEscapeHint.Visibility = occupied ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetImportFailures(IReadOnlyList<ImportFailure> failures)
    {
        IssuesList.ItemsSource = failures;
        IssuesTitle.Text = $"Ошибки импорта · {failures.Count}";
        ImportDetails.ToolTip = IssuesTitle.Text;
        LastImportIssues.Visibility = ImportDetails.Visibility = failures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ImportIssues.IsVisible)
        {
            if (failures.Count == 0) HideImportIssues(this, new RoutedEventArgs());
            else IssuesList.ScrollIntoView(failures[0]);
        }
        UpdateFooterHint();
    }

    private void ShowImportIssues(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected != null || IssuesList.Items.Count == 0) return;
        GridView.Visibility = Visibility.Hidden;
        ImportIssues.Visibility = Visibility.Visible;
        IssuesList.ScrollIntoView(IssuesList.Items[0]);
        DismissIssues.Focus();
    }

    private void HideImportIssues(object sender, RoutedEventArgs e)
    {
        ImportIssues.Visibility = ImportDetails.Visibility = Visibility.Collapsed;
        GridView.Visibility = Visibility.Visible;
        ResetGalleryStatus();
        Search.Focus();
    }

    private void ResetGalleryStatus()
    {
        UndoMove.Visibility = Visibility.Collapsed;
        UpdateFooterHint();
        if (ImportDetails.Visibility == Visibility.Visible)
        {
            GalleryStatus.Text = IssuesTitle.Text;
            return;
        }
        GalleryStatus.Text = _trash ? "Кадры хранятся до ручной очистки" : "Ctrl+V · вставить     Ctrl+O · импорт";
    }

    private void ToggleSelection(object sender, RoutedEventArgs e)
    {
        if (_selecting) EndSelection();
        else
        {
            _selecting = true;
            UpdateSelection(_matchCount);
        }
    }

    private void ToggleMark(string id)
    {
        _selecting = true;
        if (!_marked.Add(id)) _marked.Remove(id);
        UpdateSelection(_matchCount);
    }

    private void MarkAll(object sender, RoutedEventArgs e)
    {
        _selecting = true;
        if (_marked.Count == _matchCount) _marked.Clear();
        else _marked.UnionWith(MatchingEntries().Select(entry => entry.Id));
        UpdateSelection(_matchCount);
        SelectAll.Focus();
    }

    private void EndSelection()
    {
        if (!_selecting) return;
        _marked.Clear();
        _selecting = false;
        UpdateSelection(_matchCount);
    }

    private void UpdateSelection(int count)
    {
        _matchCount = count;
        if (count == 0) _selecting = false;
        UpdateCollectionHeader();
        SelectionBar.Visibility = _selecting ? Visibility.Visible : Visibility.Collapsed;
        Footer.Visibility = _selecting ? Visibility.Collapsed : Visibility.Visible;
        SelectAll.Content = _marked.Count == count ? "Снять все" : "Все";
        SelectionCount.Text = $"Выбрано {_marked.Count}";
        MoveMarked.Content = _trash ? "Восстановить" : "В корзину";
        PurgeMarked.Visibility = _trash ? Visibility.Visible : Visibility.Collapsed;
        CollectMarkedButton.Visibility = _trash ? Visibility.Collapsed : Visibility.Visible;
        CollectMarkedButton.IsEnabled = _marked.Count > 0;
        MoveMarked.IsEnabled = PurgeMarked.IsEnabled = _marked.Count > 0;
        foreach (var card in Cards.Items.OfType<ReferenceCard>())
            card.SetSelection(_selecting, _marked.Contains(card.Id));
    }

    private bool HandleCollectionKey(KeyEventArgs e)
    {
        if (_busy) return e.Key == Key.Delete && Keyboard.FocusedElement is not TextBox;
        if (e.Key == Key.Escape && _selecting)
        {
            EndSelection();
            return true;
        }
        if (_selected is null && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            if (!e.IsRepeat) PickImages(this, e);
            return true;
        }
        if (Keyboard.FocusedElement is TextBox) return false;
        if (_selected is null && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.A && _matchCount > 0)
            {
                if (!e.IsRepeat && _marked.Count < _matchCount) MarkAll(this, e);
                return true;
            }
            if (e.Key == Key.Z && _undo.Length > 0 && !_selecting)
            {
                if (!e.IsRepeat) UndoTrash(this, e);
                return true;
            }
        }
        if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None || e.IsRepeat) return false;
        var id = _selected ?? (Keyboard.FocusedElement as Button)?.DataContext switch
        {
            ReferenceCard card => card.Id,
            _ => null
        };
        var ids = _selecting ? _marked.ToArray() : id is null ? [] : new[] { id };
        if (ids.Length == 0) return false;
        if (_trash) ConfirmPurge(ids);
        else AppErrors.Watch(ChangeAsync(ids, Change.Trash), nameof(ChangeAsync));
        return true;
    }

    private enum Change { Trash, Restore, Purge }

    private void MoveOne(object sender, RoutedEventArgs e)
    {
        var id = sender is Button { DataContext: ReferenceCard card } ? card.Id : _selected;
        if (id != null) AppErrors.Watch(ChangeAsync([id], _trash ? Change.Restore : Change.Trash), nameof(ChangeAsync));
    }

    private void MoveSelection(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(ChangeAsync(_marked.ToArray(), _trash ? Change.Restore : Change.Trash), nameof(ChangeAsync));

    private void UndoTrash(object sender, RoutedEventArgs e) => AppErrors.Watch(ChangeAsync(_undo, Change.Restore), nameof(ChangeAsync));

    private void DeleteMarked(object sender, RoutedEventArgs e) => ConfirmPurge(_marked.ToArray());

    private void ClearTrash(object sender, RoutedEventArgs e) =>
        ConfirmPurge(_entries.Where(entry => entry.DeletedAt.HasValue).Select(entry => entry.Id).ToArray());

    private void ConfirmPurge(string[] ids)
    {
        if (!_trash || _busy || ids.Length == 0) return;
        if (_exporting)
        {
            Report("Дождись завершения экспорта, чтобы очистить корзину");
            return;
        }
        var prompt = $"Удалить навсегда {ReferenceSearch.CountText(ids.Length)} из корзины?\n\nВосстановить изображения, теги и заметки будет невозможно.";
        if (MessageBox.Show(this, prompt, App.ProductName, MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            AppErrors.Watch(ChangeAsync(ids, Change.Purge), nameof(ChangeAsync));
    }

    private async Task ChangeAsync(string[] ids, Change action)
    {
        if (_busy || ids.Length == 0) return;
        _busy = true;
        EndSelection();
        if (_selected != null) ReturnToGrid();
        GridView.IsEnabled = false;
        var completed = new List<string>();
        string? blockedFolder = null;
        var now = DateTimeOffset.UtcNow;
        try
        {
            ResetGalleryStatus();
            Report("Обновляю коллекцию…", temporary: false);
            foreach (var id in ids)
            {
                try
                {
                    if (action == Change.Purge)
                        await Task.Run(() => _store.PurgeAsync(id));
                    else
                        await _store.UpdateAsync(id, entry => entry with { DeletedAt = action == Change.Trash ? now : null });
                    completed.Add(id);
                }
                catch (UnsafePurgeException ex) { blockedFolder ??= ex.DirectoryPath; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppErrors.Record(ex); }
                if (action == Change.Purge && _store.Find(id) is null)
                {
                    RemoveThumbnail(id);
                    _drafts.Remove(id);
                }
            }
            _undo = action == Change.Trash ? completed.ToArray() : _undo.Except(ids).ToArray();
        }
        finally
        {
            GridView.IsEnabled = true;
            _busy = false;
            CollectionChanged?.Invoke();
        }
        if (action == Change.Restore) AnalyzePending(completed);
        var label = action switch { Change.Trash => "В корзине", Change.Restore => "Восстановлено", _ => "Удалено навсегда" };
        var errors = ids.Length - completed.Count;
        Report($"{label} · {completed.Count}" + (errors == 0 ? "" : $"   Ошибок · {errors}"));
        if (blockedFolder != null && IsVisible &&
            MessageBox.Show(this, "В папке кадра есть посторонние или защищённые файлы. Кадр оставлен в корзине.\n\nОткрыть папку для проверки?",
                "Удаление остановлено", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes)
            OpenWithWindows(blockedFolder);
        if (action == Change.Trash && completed.Count > 0)
        {
            GridEscapeHint.Visibility = Visibility.Collapsed;
            UndoMove.Visibility = Visibility.Visible;
            if (IsActive) UndoMove.Focus();
        }
    }

    private void AnalyzePending(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            if (_store.Find(id) is not { DeletedAt: null } item) continue;
            if (item.Analysis == AnalysisState.Pending) AnalysisRequested?.Invoke(id);
            else if (item.Visual == null) VisualRequested?.Invoke(id);
        }
    }

    private void PickImages(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(PickImagesAsync(sender, e), nameof(PickImages));

    private async Task PickImagesAsync(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected != null) return;
        var dialog = new OpenFileDialog
        {
            Title = "Импорт изображений",
            Multiselect = true,
            Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|Все файлы|*.*"
        };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FileNames);
    }

    private void DragFiles(object sender, DragEventArgs e)
    {
        if (HandleFrameDragOver(e)) return;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = !DraggingOut && !_busy && _selected is null && !ImportIssues.IsVisible ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropFiles(object sender, DragEventArgs e)
    {
        // Frames dropped on a collection are handled synchronously, before OLE returns.
        if (HandleFrameDrop(e)) return;
        AppErrors.Watch(DropFilesAsync(sender, e), nameof(DropFiles));
    }

    private async Task DropFilesAsync(object sender, DragEventArgs e)
    {
        if (DraggingOut || _busy || _selected != null || ImportIssues.IsVisible)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        e.Effects = e.AllowedEffects & DragDropEffects.Copy;
        if (e.Effects != DragDropEffects.None) await ImportAsync(paths);
    }

    private void StopImport(object sender, RoutedEventArgs e) => _stopImport = true;

    internal async Task ImportAsync(string[] paths)
    {
        if (_busy || _selected != null || ImportIssues.IsVisible || paths.Length == 0) return;
        _busy = true;
        _stopImport = false;
        SetImportFailures([]);
        EndSelection();
        ResetDiscovery();
        _trash = _favoritesOnly = false;
        _category = null;
        _collection = null;
        _limit = PageSize;
        Search.Clear();
        RenderGrid(resetScroll: true);
        ResetGalleryStatus();
        CancelImport.Visibility = Visibility.Visible;
        Cards.IsEnabled = FilterScroll.IsEnabled = AddImage.IsEnabled = false;
        GridEscapeHint.Visibility = Visibility.Collapsed;
        ImageImport result;
        try
        {
            result = await ImageImport.RunAsync(_store, paths, proceed: position =>
            {
                if (_stopImport) return false;
                Report($"Импорт · {position} из {paths.Length}", temporary: false);
                return true;
            });
        }
        finally
        {
            _busy = false;
            CancelImport.Visibility = Visibility.Collapsed;
            Cards.IsEnabled = FilterScroll.IsEnabled = AddImage.IsEnabled = true;
            CollectionChanged?.Invoke();
        }
        AnalyzePending(result.Added.Concat(result.Repaired));
        SetImportFailures(result.Failures);
        Report(result.Summary());
    }
}
