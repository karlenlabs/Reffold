using System.Windows;
using System.Windows.Media;

namespace ReferencePocket;

// Replacing this one application dictionary updates existing windows, templates and filter buttons.
internal sealed class SkinResources : ResourceDictionary
{
    internal SkinResources(TaskbarSkin skin, PocketIcon? icon = null)
    {
        bool frost = skin == TaskbarSkin.Frost;
        bool pocket = skin == TaskbarSkin.Pocket;
        this["IsFrost"] = frost;
        this["PocketIcon"] = PocketArtwork.Image(icon ?? PocketArtwork.DefaultFor(skin));
        this["ControlRadius"] = new CornerRadius(frost ? 20 : pocket ? 12 : 9);
        this["FieldRadius"] = new CornerRadius(frost ? 12 : pocket ? 11 : 8);
        this["CardRadius"] = new CornerRadius(frost ? 20 : pocket ? 15 : 12);
        this["CoverRadius"] = frost ? new CornerRadius(15) :
            pocket ? new CornerRadius(14,14,0,0) : new CornerRadius(11,11,0,0);
        this["CardInset"] = new Thickness(frost ? 5 : 0);
        this["StripRadius"] = new CornerRadius(frost ? 22 : pocket ? 18 : 13);
        this["TileRadius"] = new CornerRadius(frost ? 12 : pocket ? 10 : 7);
        this["ActionRadius"] = new CornerRadius(frost ? 16 : 9);
        this["FavoriteBrush"] = Solid(frost ? "#8FEFEF" : pocket ? "#FF9A8B" : "#EFD1A0");
        this["ActionBrush"] = Solid(pocket ? "#E22A204B" : frost ? "#DA1C2147" : "#E21A1B20");

        switch (skin)
        {
            case TaskbarSkin.Aurora:
                this["ControlRadius"] = new CornerRadius(14);
                this["FieldRadius"] = new CornerRadius(13);
                this["CardRadius"] = new CornerRadius(18);
                this["CoverRadius"] = new CornerRadius(14);
                this["CardInset"] = new Thickness(4);
                this["StripRadius"] = new CornerRadius(23);
                this["TileRadius"] = new CornerRadius(12);
                this["ActionRadius"] = new CornerRadius(14);
                this["PanelBrush"] = AuroraBackground(false);
                this["StripBrush"] = AuroraBackground(true);
                this["RailBrush"] = Gradient("#96182A50", "#A7100F31", "#9D27184D");
                this["SurfaceBrush"] = Gradient("#A841487C", "#BB292357", "#A53B285F");
                this["FieldBrush"] = Solid("#AA100D32");
                this["CanvasBrush"] = Solid("#12121A");
                this["HoverBrush"] = Solid("#35AFC9FF");
                this["LineBrush"] = Solid("#42CCCEFF");
                this["EdgeBrush"] = Gradient("#C2FDFF", "#959CFF", "#805ADD", "#FF9CEB");
                this["InkBrush"] = Solid("#FBFAFF");
                this["MutedBrush"] = Solid("#D6D5F6");
                this["AccentBrush"] = Solid("#8EEDFF");
                this["AccentInkBrush"] = Solid("#120D36");
                this["FavoriteBrush"] = Solid("#FFA6E4");
                this["ActionBrush"] = Solid("#E81D153D");
                this["PrimaryBrush"] = Gradient("#7DF7FF", "#B6B4FF", "#FFA4E8");
                this["SelectedBrush"] = Gradient("#89E7FF", "#BBB6FF");
                this["SelectedInkBrush"] = this["AccentInkBrush"];
                break;
            case TaskbarSkin.Graphite:
                this["PanelBrush"] = Solid("#1B1C21");
                this["RailBrush"] = Solid("#14151A");
                this["StripBrush"] = Gradient("#303138", "#1B1C21", "#222328");
                this["SurfaceBrush"] = Gradient("#33353D", "#27282F");
                this["FieldBrush"] = Solid("#28292F");
                this["CanvasBrush"] = Solid("#16171B");
                this["HoverBrush"] = Solid("#20EFD1A0");
                this["LineBrush"] = Solid("#20FFFFFF");
                this["EdgeBrush"] = Gradient("#98999F", "#453F39", "#877458");
                this["InkBrush"] = Solid("#F4F3F1");
                this["MutedBrush"] = Solid("#B6B5BC");
                this["AccentBrush"] = Solid("#EFD1A0");
                this["AccentInkBrush"] = Solid("#2A2216");
                this["PrimaryBrush"] = Gradient("#DFBF91", "#FFEBC5", "#DAB789");
                this["SelectedBrush"] = Solid("#20E8C486");
                this["SelectedInkBrush"] = this["AccentBrush"];
                break;
            case TaskbarSkin.Frost:
                this["PanelBrush"] = Gradient("#60547D", "#303358", "#294A64");
                this["GlassBrush"] = Gradient("#CD584976", "#BB22254C", "#C4234964");
                this["RailBrush"] = Solid("#48181634");
                this["StripBrush"] = Gradient("#EE67537F", "#E72D3056", "#EF2D5772");
                this["SurfaceBrush"] = Gradient("#795F6086", "#80333255", "#80343959");
                this["FieldBrush"] = Solid("#61110D35");
                this["CanvasBrush"] = Solid("#55151938");
                this["HoverBrush"] = Solid("#30FFFFFF");
                this["LineBrush"] = Solid("#45FFFFFF");
                this["EdgeBrush"] = Gradient("#F5FFFFFF", "#58CEDEFF", "#DFFFE7F6");
                this["InkBrush"] = Brushes.White;
                this["MutedBrush"] = Solid("#EAEBFE");
                this["AccentBrush"] = Solid("#D8F7FF");
                this["AccentInkBrush"] = Solid("#302951");
                this["PrimaryBrush"] = Gradient("#DEFAFF", "#F6F1FF", "#FFE4F2");
                this["SelectedBrush"] = this["PrimaryBrush"];
                this["SelectedInkBrush"] = this["AccentInkBrush"];
                break;
            default:
                this["PanelBrush"] = Solid("#F9F8FF");
                this["RailBrush"] = Gradient("#EAE4FF", "#F2EFFE", "#DEF5F2");
                this["StripBrush"] = Gradient("#EAE4FF", "#F9F8FF", "#DEF5F2");
                this["SurfaceBrush"] = Brushes.White;
                this["FieldBrush"] = Brushes.White;
                this["CanvasBrush"] = Solid("#ECE8F9");
                this["HoverBrush"] = Solid("#1A673DA9");
                this["LineBrush"] = Solid("#23673DA9");
                this["EdgeBrush"] = Gradient("#BBA8EF", "#D1C9EB", "#94CBC7");
                this["InkBrush"] = Solid("#251F3D");
                this["MutedBrush"] = Solid("#675E80");
                this["AccentBrush"] = Solid("#6741C9");
                this["AccentInkBrush"] = Brushes.White;
                this["PrimaryBrush"] = Gradient("#865FED", "#6540C7");
                this["SelectedBrush"] = Solid("#7247D4");
                this["SelectedInkBrush"] = Brushes.White;
                break;
        }
        this["WindowEdgeBrush"] = skin == TaskbarSkin.Aurora
            ? Gradient("#AD9DF6FF", "#525868CD", "#556A4ACB", "#99FF85EC")
            : this["LineBrush"];
    }

    // Keep the color in the corners. The canvas behind a reference stays neutral.
    private static Brush AuroraBackground(bool strip)
    {
        var layers = new DrawingGroup();
        using (var dc = layers.Open())
        {
            var area = new Rect(0, 0, 1, 1);
            dc.DrawRectangle(Gradient("#171B49", "#161132", "#211747"), null, area);
            void Light(double x, double y, double width, double height, string tint)
            {
                var color = Parse(tint);
                var at = new Point(x, y);
                var glow = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B))
                {
                    Center = at, GradientOrigin = at, RadiusX = width, RadiusY = height
                };
                dc.DrawRectangle(glow, null, area);
            }
            Light(0.23, -0.10, 0.60, 0.74, strip ? "#CA5432EE" : "#805431DD");
            Light(-0.04, 0.08, 0.42, 0.59, strip ? "#AB14CDE8" : "#8716CBEF");
            Light(1.02, 0.02, 0.50, 0.64, strip ? "#B0EC38D1" : "#94E735C7");
            Light(0.65, 1.16, 0.72, 0.55, strip ? "#BD7240F8" : "#754233DF");
        }
        var brush = new DrawingBrush(layers) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static Brush Solid(string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        return brush;
    }

    private static Brush Gradient(params string[] colors)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(1,1) };
        for (var i = 0; i < colors.Length; i++)
            brush.GradientStops.Add(new GradientStop(Parse(colors[i]), (double)i / (colors.Length - 1)));
        brush.Freeze();
        return brush;
    }
}
