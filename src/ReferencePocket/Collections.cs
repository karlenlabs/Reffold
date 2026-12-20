using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ReferencePocket;

// User collections: a rail section, drop targets for cards, and "add to collection"
// menus on cards, in the viewer and for a selection.
public partial class GalleryWindow
{
    internal const string FrameIdsFormat = "Reffold.FrameIds";
    private string? _collection;
    private Button? _dropHover;

    // Marks a rail button as a place where dragged cards can be dropped.
    private sealed record CollectionDrop(string Name);

    private void AddCollectionFilters(ReferenceEntry[] active, bool focus)
    {
        var names = _store.CollectionNames();
        if (_collection != null && !names.Contains(_collection, StringComparer.OrdinalIgnoreCase)) _collection = null;
        AddRailHeading("Подборки");
        foreach (var name in names)
            AddFilter(null, active.Count(entry => entry.InCollection(name)), focus, collection: name);
        var create = new Button
        {
            // The list is built before the window knows its width, so one title serves both layouts.
            Content = new FilterInfo("Новая подборка", null, "\uE710"),
            Style = (Style)FindResource("FilterButton")
        };
        AutomationProperties.SetName(create, "Новая подборка");
        create.Click += (_, _) => AppErrors.Watch(CreateCollectionAsync(), nameof(CreateCollectionAsync));
        Filters.Children.Add(create);
    }

    private ContextMenu CollectionContextMenu(string name)
    {
        var menu = new ContextMenu();
        menu.Items.Add(MenuAction("Переименовать…", () => AppErrors.Watch(RenameCollectionAsync(name), nameof(RenameCollectionAsync))));
        menu.Items.Add(MenuAction("Удалить подборку…", () => AppErrors.Watch(DeleteCollectionAsync(name), nameof(DeleteCollectionAsync))));
        return menu;
    }

    private static MenuItem MenuAction(string title, Action act, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        item.Click += (_, _) => act();
        return item;
    }

    private string? ValidateCollectionName(string name, string? current = null)
    {
        if (name.Length == 0) return "Введи название";
        if (name.Length > LibraryStore.CollectionNameLimit) return "Не длиннее 40 символов";
        bool sameAsCurrent = current != null && string.Equals(name, current, StringComparison.OrdinalIgnoreCase);
        return !sameAsCurrent && _store.HasCollection(name) ? "Такая подборка уже есть" : null;
    }

    private async Task<string?> CreateCollectionAsync()
    {
        var name = NamePrompt.Ask(this, "Новая подборка", "", "Создать", name => ValidateCollectionName(name));
        if (name == null) return null;
        try
        {
            var created = await _store.CreateCollectionAsync(name);
            CollectionChanged?.Invoke();
            Report($"Подборка «{created}» создана");
            return created;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppErrors.Record(ex);
            Report("Не удалось создать подборку");
            return null;
        }
    }

    private async Task RenameCollectionAsync(string name)
    {
        var renamed = NamePrompt.Ask(this, "Переименовать подборку", name, "Сохранить", value => ValidateCollectionName(value, name));
        if (renamed == null || renamed == name) return;
        try
        {
            int failed = await _store.RenameCollectionAsync(name, renamed);
            if (string.Equals(_collection, name, StringComparison.OrdinalIgnoreCase)) _collection = renamed;
            CollectionChanged?.Invoke();
            Report(failed == 0 ? "Подборка переименована" : $"Переименовано не везде · ошибок {failed}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppErrors.Record(ex);
            Report("Не удалось переименовать подборку");
        }
    }

    private async Task DeleteCollectionAsync(string name)
    {
        var prompt = $"Удалить подборку «{name}»?\n\nКадры останутся в галерее, удалится только подборка.";
        if (MessageBox.Show(this, prompt, App.ProductName, MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            int failed = await _store.DeleteCollectionAsync(name);
            if (failed == 0 && string.Equals(_collection, name, StringComparison.OrdinalIgnoreCase)) _collection = null;
            CollectionChanged?.Invoke();
            Report(failed == 0 ? "Подборка удалена" : $"Удалено не полностью · ошибок {failed}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            Report("Не удалось удалить подборку");
        }
    }

    private async Task SetMembershipAsync(string[] ids, string name, bool member)
    {
        try
        {
            int changed = await _store.SetMembershipAsync(ids, name, member);
            CollectionChanged?.Invoke();
            if (_selected != null && Selected is { } entry) UpdateCollectionsLabel(entry);
            Report(member ? $"В подборке «{name}» · {changed}" : $"Убрано из «{name}» · {changed}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            Report("Не удалось изменить подборку");
        }
    }

    private async Task AddToNewCollectionAsync(string[] ids)
    {
        if (await CreateCollectionAsync() is { } name) await SetMembershipAsync(ids, name, true);
    }

    // Collections as a flat menu section: a mark shows where every chosen frame already is.
    private void FillCollectionItems(ItemCollection items, string[] ids)
    {
        items.Add(MenuAction(ids.Length > 1 ? $"В подборку · {ids.Length}" : "В подборку", () => { }, enabled: false));
        var frames = ids.Select(_store.Find).OfType<ReferenceEntry>().ToArray();
        foreach (var name in _store.CollectionNames())
        {
            bool all = frames.Length > 0 && frames.All(frame => frame.InCollection(name));
            var item = MenuAction((all ? "✓  " : "     ") + name,
                () => AppErrors.Watch(SetMembershipAsync(ids, name, !all), nameof(SetMembershipAsync)));
            if (all) AutomationProperties.SetItemStatus(item, "Добавлено");
            items.Add(item);
        }
        items.Add(MenuAction("     Новая подборка…", () => AppErrors.Watch(AddToNewCollectionAsync(ids), nameof(AddToNewCollectionAsync))));
    }

    private void CardMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Button { DataContext: ReferenceCard card, ContextMenu: { } menu } || _busy)
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        string[] ids = _marked.Contains(card.Id) ? _marked.ToArray() : [card.Id];
        if (_trash)
        {
            menu.Items.Add(MenuAction("Восстановить", () => AppErrors.Watch(ChangeAsync(ids, Change.Restore), nameof(ChangeAsync))));
            return;
        }
        FillCollectionItems(menu.Items, ids);
        if (_collection is { } current)
            menu.Items.Add(MenuAction($"Убрать из «{current}»",
                () => AppErrors.Watch(SetMembershipAsync(ids, current, false), nameof(SetMembershipAsync))));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("В корзину", () => AppErrors.Watch(ChangeAsync(ids, Change.Trash), nameof(ChangeAsync))));
    }

    private void OpenViewerCollections(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } id) return;
        ViewerCollectionsMenu.Items.Clear();
        FillCollectionItems(ViewerCollectionsMenu.Items, [id]);
        ViewerCollectionsMenu.PlacementTarget = CollectionsButton;
        ViewerCollectionsMenu.IsOpen = true;
    }

    private void UpdateCollectionsLabel(ReferenceEntry entry)
    {
        CollectionsButton.Visibility = _trash ? Visibility.Collapsed : Visibility.Visible;
        CollectionsLabel.Text = entry.Collections is { Length: > 0 } own ? string.Join(", ", own) : "Добавить в подборку";
    }

    private void CollectMarked(object sender, RoutedEventArgs e)
    {
        if (_marked.Count == 0 || sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        FillCollectionItems(menu.Items, _marked.ToArray());
        menu.IsOpen = true;
    }

    // Internal drags carry the frame IDs next to the PNG files for other applications.
    private static Button? CollectionTargetAt(object? source)
    {
        for (var node = source as DependencyObject; node != null;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is Button { Tag: CollectionDrop } button) return button;
        return null;
    }

    private void HighlightDrop(Button? target)
    {
        if (ReferenceEquals(_dropHover, target)) return;
        if (_dropHover != null)
        {
            _dropHover.ClearValue(BorderThicknessProperty);
            _dropHover.ClearValue(BorderBrushProperty);
        }
        _dropHover = target;
        if (target == null) return;
        target.BorderThickness = new Thickness(2);
        target.SetResourceReference(BorderBrushProperty, "AccentBrush");
    }

    private bool HandleFrameDragOver(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(FrameIdsFormat)) return false;
        var target = CollectionTargetAt(e.OriginalSource);
        HighlightDrop(target);
        e.Effects = target != null ? e.AllowedEffects & DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
        return true;
    }

    private bool HandleFrameDrop(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(FrameIdsFormat)) return false;
        HighlightDrop(null);
        e.Handled = true;
        if (CollectionTargetAt(e.OriginalSource) is not { Tag: CollectionDrop drop } || e.Data.GetData(FrameIdsFormat) is not string[] ids)
        {
            e.Effects = DragDropEffects.None;
            return true;
        }
        e.Effects = DragDropEffects.Link;
        AppErrors.Watch(SetMembershipAsync(ids, drop.Name, true), nameof(SetMembershipAsync));
        return true;
    }
}
