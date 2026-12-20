using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ReferencePocket;

// The detected category stays in Category; the user's choice lives in ManualCategory
// and survives re-analysis. "As detected" simply clears the manual choice.
public partial class GalleryWindow
{
    private string? _categoryEditFor;
    private bool _closingCategoryEditor;

    private void OpenCategoryMenu(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry) return;
        CategoryMenu.Items.Clear();
        var current = entry.EffectiveCategory;
        var names = ReferenceAnalysis.CategoryNames
            .Concat(_entries.Select(item => item.EffectiveCategory))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCulture);
        foreach (var name in names)
            CategoryMenu.Items.Add(CategoryItem(name, name == current, () => SetCategory(entry.Id, name)));
        CategoryMenu.Items.Add(CategoryItem("Без категории", current.Length == 0, () => SetCategory(entry.Id, "")));
        CategoryMenu.Items.Add(new Separator());
        // Start editing after the menu has closed and handed focus back to its target.
        CategoryMenu.Items.Add(CategoryItem("Новая категория…", false, () =>
            Dispatcher.BeginInvoke(() => StartCategoryEditor(entry), System.Windows.Threading.DispatcherPriority.Background)));
        if (entry.ManualCategory != null)
        {
            var detected = entry.Category.Length > 0 ? entry.Category : "без категории";
            CategoryMenu.Items.Add(CategoryItem($"Как определил Reffold · {detected}", false, () => SetCategory(entry.Id, null)));
        }
        CategoryMenu.PlacementTarget = CategoryPicker;
        CategoryMenu.IsOpen = true;
    }

    private static MenuItem CategoryItem(string title, bool current, Action choose)
    {
        var item = new MenuItem { Header = title, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal };
        if (current) System.Windows.Automation.AutomationProperties.SetItemStatus(item, "Выбрано");
        item.Click += (_, _) => choose();
        return item;
    }

    private void SetCategory(string id, string? manual) =>
        AppErrors.Watch(SetCategoryAsync(id, manual), nameof(SetCategory));

    private async Task SetCategoryAsync(string id, string? manual)
    {
        try
        {
            var updated = await _store.UpdateAsync(id, entry => entry with { ManualCategory = manual });
            if (_selected == id) DetailName.Text = updated.Title;
            EntryUpdated?.Invoke(updated);
            if (_selected == id) Report(manual == null ? "Категория определяется автоматически" : "Категория изменена");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            if (_selected == id) Report("Не удалось изменить категорию");
        }
    }

    private void StartCategoryEditor(ReferenceEntry entry)
    {
        if (_selected != entry.Id) return;
        _categoryEditFor = entry.Id;
        CategoryEditor.Text = entry.EffectiveCategory;
        CategoryPicker.Visibility = Visibility.Collapsed;
        CategoryEditor.Visibility = Visibility.Visible;
        CategoryEditor.Focus();
        CategoryEditor.SelectAll();
    }

    // Enter and Escape arrive through the window's tunnelling key handler first.
    private bool HandleCategoryEditorKey(KeyEventArgs e)
    {
        if (!CategoryEditor.IsKeyboardFocused) return false;
        if (e.Key == Key.Enter) CloseCategoryEditor(commit: true);
        else if (e.Key == Key.Escape) CloseCategoryEditor(commit: false);
        else return false;
        return true;
    }

    private void CategoryEditorLeft(object sender, KeyboardFocusChangedEventArgs e) => CloseCategoryEditor(commit: true);

    private void CloseCategoryEditor(bool commit)
    {
        if (_closingCategoryEditor || CategoryEditor.Visibility != Visibility.Visible) return;
        _closingCategoryEditor = true;
        try
        {
            var id = _categoryEditFor;
            var name = CategoryEditor.Text.Trim();
            _categoryEditFor = null;
            CategoryEditor.Visibility = Visibility.Collapsed;
            CategoryPicker.Visibility = Visibility.Visible;
            if (commit && id != null && name.Length > 0 && _store.Find(id) is { } entry && name != entry.EffectiveCategory)
                SetCategory(id, name);
            if (_selected != null) CategoryPicker.Focus();
        }
        finally { _closingCategoryEditor = false; }
    }

    // A half-typed name belongs to the frame it was typed for.
    private void PrepareCategoryEditor(string id)
    {
        if (_categoryEditFor != null && _categoryEditFor != id) CloseCategoryEditor(commit: false);
    }
}
