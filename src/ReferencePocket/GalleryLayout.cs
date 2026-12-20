using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Card = ReferencePocket.GalleryWindow.ReferenceCard;

namespace ReferencePocket;

// Equal-height cards fill rows. Natural-height cards go in the shortest column.
public sealed class GalleryPanel : VirtualizingPanel
{
    public static readonly DependencyProperty SizeIndexProperty = DependencyProperty.Register(
        nameof(SizeIndex), typeof(int), typeof(GalleryPanel),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public int SizeIndex { get => (int)GetValue(SizeIndexProperty); set => SetValue(SizeIndexProperty, value); }

    private static DependencyProperty LayoutProperty(string name, object value) =>
        DependencyProperty.Register(name, value.GetType(), typeof(GalleryPanel),
            new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty OffsetProperty = LayoutProperty(nameof(Offset), 0d);
    public static readonly DependencyProperty ViewHeightProperty = LayoutProperty(nameof(ViewHeight), 0d);
    public static readonly DependencyProperty MasonryProperty = LayoutProperty(nameof(Masonry), false);
    public static readonly DependencyProperty InsetProperty = LayoutProperty(nameof(Inset), new Thickness());
    public double Offset { get => (double)GetValue(OffsetProperty); set => SetValue(OffsetProperty, value); }
    public double ViewHeight { get => (double)GetValue(ViewHeightProperty); set => SetValue(ViewHeightProperty, value); }
    public bool Masonry { get => (bool)GetValue(MasonryProperty); set => SetValue(MasonryProperty, value); }
    public Thickness Inset { get => (Thickness)GetValue(InsetProperty); set => SetValue(InsetProperty, value); }

    private Rect[] _slots = [];
    private readonly List<int> _realized = new();

    // The existing ScrollViewer owns pixel scrolling (including the More button).
    // Only the coordinates, not the controls, are needed for offscreen cards.
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 840;
        var owner = ItemsControl.GetItemsOwner(this);
        if (owner == null || owner.Items.Count == 0)
        {
            _slots = [];
            _realized.Clear();
            return new Size(width,0);
        }
        const double gap = 14;
        int index = Math.Clamp(SizeIndex, 0, 2);
        int minimum = index switch { 0 => 154, 2 => 325, _ => 212 };
        int columns = Math.Clamp((int)(width / (minimum + gap)), width >= 390 ? 3 - index : 1, 8 - index * 2);
        double cell = width / columns;
        var measure = new Size(cell, double.PositiveInfinity);
        int count = owner.Items.Count;
        if (_slots.Length != count) _slots = new Rect[count];

        // Keep one template as a size probe for the current skin, font and DPI.
        var first = Realize(0,0);
        first.Measure(measure);
        bool masonry = Masonry;
        double imageWidth = Math.Max(0, cell - gap - 2 - Inset.Left - Inset.Right);
        double ImageHeight(int i) => imageWidth / (masonry ? ((Card)owner.Items[i]).Data.Ratio : 1.55);
        double caption = first.DesiredSize.Height - ImageHeight(0);
        var heights = new double[columns];
        double extent = 0;
        var visible = new List<Card>();
        var needed = new List<int>();
        double top = Offset, bottom = top + (ViewHeight > 0 ? ViewHeight : 550);
        for (int i = 0; i < count; i++)
        {
            int column = 0;
            for (int j = 1; j < columns; j++)
                if (heights[j] < heights[column]) column = j;
            double height = Math.Max(1, caption + ImageHeight(i));
            var slot = _slots[i] = new Rect(column * cell, heights[column], cell, height);
            heights[column] = slot.Bottom;
            extent = Math.Max(extent, slot.Bottom);
            if (count <= 12 || slot.Bottom >= top - 160 && slot.Top <= bottom + 160)
            {
                visible.Add((Card)owner.Items[i]);
                needed.Add(i);
            }
        }
        var generator = ItemContainerGenerator;
        for (int child = InternalChildren.Count - 1; child >= 1; child--)
        {
            var position = new GeneratorPosition(child,0);
            int i = generator.IndexFromGeneratorPosition(position);
            int positionInView = needed.BinarySearch(i);
            if (positionInView >= 0) continue;
            var element = InternalChildren[child];
            if (element.IsKeyboardFocusWithin || element.IsMouseCaptureWithin)
            {
                needed.Insert(~positionInView, i);
                continue;
            }
            generator.Remove(position,1);
            RemoveInternalChildRange(child,1);
        }
        if (needed.Count == 0 || needed[0] != 0) needed.Insert(0,0);
        _realized.Clear();
        _realized.AddRange(needed);
        for (int n = 1; n < needed.Count; n++) Realize(needed[n],n).Measure(measure);
        if (Window.GetWindow(this) is GalleryWindow window) window.RequestThumbnails(visible);
        return new Size(width,extent);
    }

    private UIElement Realize(int index, int child)
    {
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        var position = generator.GeneratorPositionFromIndex(index);
        if (position.Offset == 0 && position.Index >= 0) return children[position.Index];
        using (generator.StartAt(position, GeneratorDirection.Forward, true))
        {
            var element = (UIElement)generator.GenerateNext(out bool created);
            if (created)
            {
                if (child == children.Count) AddInternalChild(element);
                else InsertInternalChild(child,element);
                generator.PrepareItemContainer(element);
            }
            return element;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int n = 0; n < InternalChildren.Count; n++)
            InternalChildren[n].Arrange(_slots[_realized[n]]);
        return finalSize;
    }
}

public sealed class GalleryCover : Grid
{
    public static readonly DependencyProperty AspectRatioProperty = DependencyProperty.Register(
        nameof(AspectRatio), typeof(double), typeof(GalleryCover),
        new FrameworkPropertyMetadata(1.55, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double AspectRatio { get => (double)GetValue(AspectRatioProperty); set => SetValue(AspectRatioProperty, value); }

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsFinite(constraint.Width)) return base.MeasureOverride(constraint);
        var size = new Size(constraint.Width, constraint.Width / AspectRatio);
        base.MeasureOverride(size);
        return size;
    }
}
