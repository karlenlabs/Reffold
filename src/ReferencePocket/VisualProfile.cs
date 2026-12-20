using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

// The palette is ordered by coverage. The 8x8 RGB grid stores layout independently of resolution.
internal sealed record VisualProfile(int[] Palette, int? Background, int? Accent, string Theme, byte[] Grid)
{
    public const int CurrentVersion = 1;
    // Weighted pixel differences are in 8-bit channel units, not a probability.
    public const double SimilarityLimit = 55;
    public int Version { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Version == CurrentVersion && Palette is { Length: <= 6 } &&
        Palette.All(c => c is >= 0 and <= 0xffffff) && Grid is { Length: 192 } && Theme != null;

    internal static readonly (string Name, int Color)[] Families =
    [
        ("красный", 0xEB535D), ("оранжевый", 0xF48B39), ("жёлтый", 0xF3CC43),
        ("зелёный", 0x42B876), ("бирюзовый", 0x28BFC0), ("синий", 0x4384F4),
        ("фиолетовый", 0x9162EE), ("розовый", 0xEE75B2),
        ("белый", 0xFAFAFB), ("серый", 0x93959D), ("чёрный", 0x181921)
    ];

    public static string Orientation(int w, int h) => w == h ? "квадратный" :
        w > h ? "горизонтальный" : "вертикальный";

    public static string Ratio(int w, int h)
    {
        if (w <= 0 || h <= 0) return "";
        int a = w, b = h;
        while (b != 0) (a,b) = (b,a % b);
        return $"{w/a}:{h/a}";
    }

    private static int Red(int c) => c >> 16;
    private static int Green(int c) => c >> 8 & 255;
    private static int Blue(int c) => c & 255;
    private static int Pack(int r, int g, int b) => r << 16 | g << 8 | b;
    private static int Chroma(int c) => Math.Max(Red(c), Math.Max(Green(c), Blue(c))) -
        Math.Min(Red(c), Math.Min(Green(c), Blue(c)));

    public static string Family(int color)
    {
        int r = Red(color), g = Green(color), b = Blue(color);
        int high = Math.Max(r, Math.Max(g, b)), range = Chroma(color);
        if (range < 24 || high < 45)
            return Families[high < 65 ? 10 : high > 217 ? 8 : 9].Name;
        double hue = 60.0 * (high == r ? (g-b)/(double)range :
            high == g ? 2 + (b-r)/(double)range : 4 + (r-g)/(double)range);
        if (hue < 0) hue += 360;
        return Families[hue switch
        {
            < 15 or >= 345 => 0, < 43 => 1, < 70 => 2, < 162 => 3,
            < 190 => 4, < 248 => 5, < 300 => 6, _ => 7
        }].Name;
    }

    private static int Distance(int a, int b)
    {
        int dr = Red(a)-Red(b), dg = Green(a)-Green(b), db = Blue(a)-Blue(b);
        return (dr*dr*3 + dg*dg*4 + db*db*2)/9;
    }

    private struct Bucket
    {
        public int Count, Edge, R, G, B;
        public readonly int Color => Pack(R/Count, G/Count, B/Count);
        public void Add(int r, int g, int b, bool edge)
        {
            Count++;
            if (edge) Edge++;
            R += r; G += g; B += b;
        }
    }

    public static VisualProfile Analyze(BitmapSource source)
    {
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = image.PixelWidth, h = image.PixelHeight;
        var pixels = new byte[checked(w*h*4)];
        image.CopyPixels(pixels, checked(w*4), 0);
        var bins = new Bucket[4096];
        var cells = new Bucket[64];
        int visible = 0, dark = 0, light = 0;
        // Fixed sampling budget also covers very thin captures and small icons.
        const int size = 96;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int i = (((2*y+1)*h/(2*size))*w + (2*x+1)*w/(2*size))*4;
            if (pixels[i+3] < 128) continue;
            int r = pixels[i+2], g = pixels[i+1], b = pixels[i];
            bool edge = x < 5 || y < 5 || x >= size-5 || y >= size-5;
            bins[(r>>4)<<8 | (g>>4)<<4 | b>>4].Add(r,g,b,edge);
            cells[y/12*8 + x/12].Add(r,g,b,false);
            int brightness = (54*r + 183*g + 19*b)>>8;
            visible++;
            if (brightness < 84) dark++;
            if (brightness > 165) light++;
        }

        string theme = visible == 0 ? "" : dark >= visible*.68 ? "тёмная тема" :
            light >= visible*.68 ? "светлая тема" : "смешанная тема";
        var palette = new List<int>(6);
        int? background = null, accent = null;
        if (visible > 0)
        {
            var ranked = bins.Where(bin => bin.Count > 0).OrderByDescending(bin => bin.Count).ToArray();
            background = ranked.MaxBy(bin => bin.Edge).Color;
            var dominant = ranked[0].Color;
            palette.Add(dominant);
            double best = 0;
            foreach (var bin in ranked)
            {
                var c = bin.Color;
                if (bin.Count < visible*.004 || Chroma(c) < 40 || Distance(c,dominant) < 24*24) continue;
                var score = Chroma(c) * Math.Sqrt(bin.Count * (double)Distance(c,dominant));
                if (score > best) { best = score; accent = c; }
            }
            foreach (var bin in ranked)
            {
                if (palette.Count == 6) break;
                if (bin.Count < 2 || bin.Count < visible*.002 && palette.Count >= 3) break;
                if (palette.All(c => Distance(c,bin.Color) >= 24*24)) palette.Add(bin.Color);
            }
            foreach (var important in new[] {background,accent})
            {
                if (important is not int c || palette.Contains(c)) continue;
                if (palette.Count == 6) palette.RemoveAt(palette.FindLastIndex(v => v != background && v != dominant));
                palette.Add(c);
            }
        }
        var grid = new byte[192];
        for (int i = 0; i < cells.Length; i++)
        {
            int c = cells[i].Count == 0 ? 0x808080 : cells[i].Color;
            grid[3*i] = (byte)Red(c);
            grid[3*i+1] = (byte)Green(c);
            grid[3*i+2] = (byte)Blue(c);
        }
        return new(palette.ToArray(), background, accent, theme, grid) { Version = CurrentVersion };
    }

    public static double Difference(ReferenceEntry a, ReferenceEntry b)
    {
        var left = a.Visual!;
        var right = b.Visual!;
        int layout = 0, edges = 0;
        for (int i = 0; i < left.Grid.Length; i++)
        {
            int diff = left.Grid[i] - right.Grid[i];
            layout += Math.Abs(diff);
            if (i%24 >= 3) edges += Math.Abs(diff - left.Grid[i-3] + right.Grid[i-3]);
            if (i >= 24) edges += Math.Abs(diff - left.Grid[i-24] + right.Grid[i-24]);
        }
        static double Nearest(int[] from, int[] to)
        {
            double total = 0;
            foreach (var c in from)
            {
                int best = 255*255;
                foreach (var other in to) best = Math.Min(best, Distance(c,other));
                total += Math.Sqrt(best);
            }
            return total / from.Length;
        }
        var colors = (Nearest(left.Palette,right.Palette) + Nearest(right.Palette,left.Palette))/2;
        double aspect = Math.Abs(Math.Atan2(a.Width,a.Height) - Math.Atan2(b.Width,b.Height));
        return .40*layout/192 + .25*edges/336 + .35*colors + 28*aspect;
    }
}
