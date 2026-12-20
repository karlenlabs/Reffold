using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ReferencePocket;

// Tags are edited as chips, but the hidden Tags box still holds the canonical
// "a, b, c" value. Drafts, saving and change detection keep working on that text.
public partial class GalleryWindow
{
    private string? _tagInputFor;

    private static string[] SplitTags(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void TagsChanged(object sender, TextChangedEventArgs e)
    {
        RenderTagChips();
        EditChanged(sender, e);
    }

    // A half-typed tag belongs to the frame it was typed for.
    private void PrepareTagInput(string id)
    {
        if (_tagInputFor == id) return;
        _tagInputFor = id;
        TagInput.Clear();
    }

    private void RenderTagChips()
    {
        // The inline input is always the last child; chips are rebuilt in front of it.
        while (TagChips.Children.Count > 1) TagChips.Children.RemoveAt(0);
        int index = 0;
        foreach (var tag in SplitTags(Tags.Text))
            TagChips.Children.Insert(index++, CreateTagChip(tag));
    }

    private FrameworkElement CreateTagChip(string tag)
    {
        var label = new TextBlock
        {
            Text = tag, FontSize = 12, MaxWidth = 180, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
        var remove = new Button
        {
            Content = "\uE711", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 8,
            MinHeight = 0, MinWidth = 0, Width = 18, Height = 18, Padding = new Thickness(0),
            Margin = new Thickness(3, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, Cursor = Cursors.Hand, ToolTip = "Убрать тег",
            VerticalAlignment = VerticalAlignment.Center
        };
        remove.SetResourceReference(ForegroundProperty, "MutedBrush");
        AutomationProperties.SetName(remove, "Убрать тег " + tag);
        remove.Click += (_, _) => RemoveTag(tag);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(remove);
        var chip = new Border
        {
            Child = row, CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 1, 3, 1),
            Margin = new Thickness(0, 2, 5, 2), MinHeight = 24, ToolTip = tag
        };
        chip.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
        AutomationProperties.SetName(chip, tag);
        return chip;
    }

    // Adds tags in order, skipping blanks and case-insensitive duplicates.
    private bool AddTags(IEnumerable<string> incoming)
    {
        if (Tags.IsReadOnly) return false;
        var tags = SplitTags(Tags.Text).ToList();
        bool changed = false;
        foreach (var raw in incoming)
        {
            var tag = raw.Trim();
            if (tag.Length == 0 || tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase))) continue;
            tags.Add(tag);
            changed = true;
        }
        if (!changed) return true;
        var value = string.Join(", ", tags);
        if (value.Length > Tags.MaxLength)
        {
            Report("Слишком много тегов");
            return false;
        }
        Tags.Text = value;
        return true;
    }

    private void CommitTagInput()
    {
        SuggestedTags.Children.Clear();
        if (TagInput.Text.Trim().Length == 0)
        {
            TagInput.Clear();
            return;
        }
        if (AddTags(TagInput.Text.Split(','))) TagInput.Clear();
    }

    private void RemoveTag(string tag)
    {
        if (Tags.IsReadOnly) return;
        Tags.Text = string.Join(", ", SplitTags(Tags.Text).Where(t => !string.Equals(t, tag, StringComparison.Ordinal)));
        TagInput.Focus();
    }

    private void TagInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Back || TagInput.Text.Length > 0 || Tags.IsReadOnly) return;
        var tags = SplitTags(Tags.Text);
        if (tags.Length == 0) return;
        // Return the last tag to the input, so a typo is fixed rather than retyped.
        Tags.Text = string.Join(", ", tags[..^1]);
        TagInput.Text = tags[^1];
        TagInput.CaretIndex = TagInput.Text.Length;
        e.Handled = true;
    }

    private void TagInputText(object sender, TextCompositionEventArgs e)
    {
        if (e.Text != ",") return;
        CommitTagInput();
        e.Handled = true;
    }

    private void TagInputChanged(object sender, TextChangedEventArgs e) => SuggestTags();

    private void TagInputLeft(object sender, KeyboardFocusChangedEventArgs e)
    {
        // A suggestion click completes the tag itself.
        if (e.NewFocus is Button button && SuggestedTags.Children.Contains(button)) return;
        CommitTagInput();
    }

    private void FocusTagInput(object sender, MouseButtonEventArgs e)
    {
        if (TagInput.IsKeyboardFocused || !TagField.IsEnabled) return;
        TagInput.Focus();
        TagInput.CaretIndex = TagInput.Text.Length;
        e.Handled = true;
    }
}
