using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

internal enum PocketIcon { Classic, Soft, Graphite, LiquidGlass, Frost, Aurora }

internal static class PocketArtwork
{
    internal static PocketIcon DefaultFor(TaskbarSkin skin) => skin switch
    {
        TaskbarSkin.Graphite => PocketIcon.Graphite,
        TaskbarSkin.Frost => PocketIcon.LiquidGlass,
        TaskbarSkin.Aurora => PocketIcon.Aurora,
        _ => PocketIcon.Classic
    };

    internal static bool UsesBadge(PocketIcon icon) => icon is PocketIcon.Classic or PocketIcon.Soft;

    // The full icon and its four animation layers are rasterized from the same SVG.
    // 128 px per tile covers the 32 DIP taskbar surface up to 400% scaling.
    private sealed record Layers(BitmapSource Full, BitmapSource Deck, BitmapSource Photo,
        BitmapSource Face, BitmapSource Mark);
    private static readonly Layers?[] Cache = new Layers[Enum.GetValues<PocketIcon>().Length];
    private static Layers Get(PocketIcon icon) => Cache[(int)icon] ??= Load(icon);
    internal static BitmapSource Image(PocketIcon icon) => Get(icon).Full;

    private static Layers Load(PocketIcon icon)
    {
        using var stream = typeof(PocketArtwork).Assembly.GetManifestResourceStream($"Reffold.Icons.{icon}.png")
            ?? throw new InvalidDataException($"Missing Reffold icon: {icon}");
        var sprite = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        sprite.Freeze();
        int size = sprite.PixelHeight;
        if (sprite.PixelWidth != 5 * size) throw new InvalidDataException($"Invalid Reffold icon: {icon}");
        BitmapSource Tile(int i)
        {
            var tile = new CroppedBitmap(sprite, new Int32Rect(i * size, 0, size, size));
            tile.Freeze();
            return tile;
        }
        return new(Tile(0), Tile(1), Tile(2), Tile(3), Tile(4));
    }

    private static readonly Rect Bounds = new(0,0,32,32);
    private static readonly Geometry AboveGlass = GlassOpening();

    private static Geometry GlassOpening()
    {
        var shape = Geometry.Parse("M0 0 H32 V15 H29 Q29 13.25 26 13.25 H23 C20 13.25 20 16 17 16 H15 C12 16 12 13.25 9 13.25 H6 Q3 13.25 3 15 H0 Z");
        shape.Freeze();
        return shape;
    }

    internal static void Draw(DrawingContext dc, PocketIcon icon, TaskbarFrame frame, ImageSource? latest, bool success)
    {
        var layers = Get(icon);
        double h = frame.Hover, lift = frame.Lift;
        double confirm = success && !UsesBadge(icon) ? frame.Badge : 0;
        double preview = Math.Max(h, success ? frame.Badge : 0);
        if (h == 0 && lift == 0 && confirm == 0 && (latest == null || preview == 0))
        {
            dc.DrawImage(layers.Full, Bounds);
            return;
        }

        // The translucent face already contains the refracted colors of the cards.
        bool glass = icon is PocketIcon.LiquidGlass or PocketIcon.Frost or PocketIcon.Aurora;
        if (glass) dc.PushClip(AboveGlass);
        dc.PushTransform(new ScaleTransform(1 + .045 * h, 1 + .05 * h, 16, 14));
        dc.DrawImage(layers.Deck, Bounds);
        dc.Pop();

        double rise = Math.Min(3.4, 2.15 * h + 2.8 * lift);
        dc.PushTransform(new TranslateTransform(0, -rise));
        dc.PushTransform(new RotateTransform((icon == PocketIcon.Soft ? -9 : -3) * h + 4 * lift, 16, 13));
        dc.DrawImage(layers.Photo, Bounds);
        if (latest != null && preview > 0) DrawPreview(dc, latest, icon, preview);
        dc.Pop();
        dc.Pop();
        if (glass) dc.Pop();

        dc.PushTransform(new TranslateTransform(0, glass ? 0 : .65 * h + .55 * lift));
        dc.DrawImage(layers.Face, Bounds);
        if (confirm < 1)
        {
            dc.PushOpacity(1 - confirm);
            dc.DrawImage(layers.Mark, Bounds);
            dc.Pop();
        }
        if (confirm > 0 && frame.Check > 0)
        {
            var ink = icon switch
            {
                PocketIcon.Graphite => Brushes.Wheat,
                PocketIcon.Frost => Brushes.Indigo,
                _ => Brushes.White
            };
            dc.PushOpacity(confirm);
            DrawCheck(dc, ink, frame.Check);
            dc.Pop();
        }
        dc.Pop();
    }

    private static void DrawPreview(DrawingContext dc, ImageSource latest, PocketIcon icon, double opacity)
    {
        bool tilted = icon == PocketIcon.Soft;
        if (tilted) dc.PushTransform(new RotateTransform(9, 130d/8, 102d/8));
        Rect photo = tilted ? new(8,5.6,16.6,12.5) : new(6.7,icon == PocketIcon.Classic ? 7.5 : 7.1,18.6,11.8);
        var ratio = Math.Min(photo.Width / latest.Width, photo.Height / latest.Height);
        var width = latest.Width * ratio;
        var height = latest.Height * ratio;
        dc.PushOpacity(opacity);
        dc.PushClip(new RectangleGeometry(photo,1.8,1.8));
        dc.DrawRectangle(Brushes.MidnightBlue,null,photo);
        dc.DrawImage(latest, new Rect(photo.X+(photo.Width-width)/2,photo.Y+(photo.Height-height)/2,width,height));
        dc.Pop();
        dc.Pop();
        if (tilted) dc.Pop();
    }

    private static void DrawCheck(DrawingContext dc, Brush ink, double progress)
    {
        var start = new Point(11.9,21.2);
        var corner = new Point(14.9,24.1);
        var end = new Point(20.3,18.9);
        var path = new StreamGeometry();
        using (var figure = path.Open())
        {
            figure.BeginFigure(start, false, false);
            figure.LineTo(start + (corner-start) * Math.Min(1, progress * 3), true, false);
            if (progress > 1.0/3)
                figure.LineTo(corner + (end-corner) * ((progress*3-1)/2), true, false);
        }
        dc.DrawGeometry(null, new Pen(ink, 2.35)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        }, path);
    }
}
