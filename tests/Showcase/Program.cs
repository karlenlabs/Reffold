using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;

// Builds a throwaway library from sample references and saves 2x screenshots of the
// gallery and the viewer in every skin, for the README and the portfolio case.
// Runs in its own process: no hooks, no taskbar, no personal library data.
// Usage (from the repository root): dotnet run --project tests/Showcase -c Release
internal static class Showcase
{
    private sealed class ShowcaseApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }

    private sealed record Sample(string File, string? Category, string? ManualCategory, string[]? Tags, string? Note,
        string? Source, string[]? Collections, bool Favorite, int Minutes);

    [STAThread]
    public static int Main(string[] args)
    {
        // Defaults: run from the repository root.
        string samples = args.Length > 0 ? args[0] : Path.Combine("tests", "Showcase", "samples");
        string output = args.Length > 1 ? args[1] : Path.Combine("docs", "screens", "1.3");
        var app = new ShowcaseApp();
        app.InitializeComponent();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { await Run(Path.GetFullPath(samples), Path.GetFullPath(output)); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static async Task Run(string samples, string output)
    {
        Directory.CreateDirectory(output);
        Application.Current.Resources.MergedDictionaries.Add(new SkinResources(TaskbarSkin.Pocket));
        string root = Path.GetFullPath(Path.Combine("work", "showcase-" + Guid.NewGuid().ToString("N")));
        Console.WriteLine(root);
        Directory.CreateDirectory(Path.Combine(root, "Library"));
        var store = new LibraryStore(Path.Combine(root, "Library"));
        await store.LoadInitialAsync(CancellationToken.None, _ => { });

        var items = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(Path.Combine(samples, "samples.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        foreach (var name in new[] { "Онбординг банка", "Тёмные интерфейсы", "Типографика" })
            await store.CreateCollectionAsync(name);
        var now = DateTimeOffset.Now;
        foreach (var s in items)
        {
            var image = ImageCodec.ReadFile(Path.Combine(samples, s.File));
            var saved = await store.AddAsync(image, now.AddMinutes(-s.Minutes));
            // The same analysis the app runs after a paste, without OCR.
            var result = ReferenceAnalysis.Describe(VisualProfile.Analyze(image), "", AnalysisState.Ready, saved.Entry);
            await store.UpdateAsync(saved.Entry.Id, e => result.Merge(e) with
            {
                Category = s.Category ?? "", ManualCategory = s.ManualCategory, ManualTags = s.Tags,
                Note = s.Note ?? "", Source = s.Source ?? "", Collections = s.Collections, IsFavorite = s.Favorite
            });
        }

        var preferences = new PocketSettings(Path.Combine(root, "settings"));
        preferences.SetLayout(1, masonry: true);
        // Off screen, so the real mouse pointer cannot leave a hover state on a card.
        var view = new GalleryWindow(store, preferences: preferences)
        {
            Width = 1110, Height = 836
        };
        view.UpdateEntries(store.Snapshot());
        view.Open();
        // Open places the window near the taskbar; move it away from the pointer afterwards.
        view.Left = SystemParameters.VirtualScreenLeft - 4000;
        view.Top = SystemParameters.VirtualScreenTop;
        await Layout(view, 1110, 836);
        // Rebuild the rail once the window knows it is wide.
        view.UpdateEntries(store.Snapshot());
        await Layout(view, 1110, 836);

        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Button Filter(string name) => view.Filters.Children.OfType<Button>()
            .First(button => AutomationProperties.GetName(button) == name);

        Console.WriteLine($"Rail: {view.FilterScroll.ActualWidth:0} wide, {view.Filters.Children.Count} items");
        foreach (FrameworkElement item in view.Filters.Children)
        {
            var at = item.TranslatePoint(new Point(), view);
            Console.WriteLine($"  {AutomationProperties.GetName(item),-18} x={at.X:0} y={at.Y:0} w={item.ActualWidth:0}");
        }
        foreach (var skin in Enum.GetValues<TaskbarSkin>())
        {
            Application.Current.Resources.MergedDictionaries[0] = new SkinResources(skin);
            await Layout(view, 1110, 836);
            Save(view, output, $"gallery-{skin}");
        }

        Click(Filter("Онбординг банка"));
        foreach (var skin in new[] { TaskbarSkin.Aurora, TaskbarSkin.Pocket, TaskbarSkin.Graphite })
        {
            Application.Current.Resources.MergedDictionaries[0] = new SkinResources(skin);
            await Layout(view, 1110, 836);
            Save(view, output, $"collection-{skin}");
        }
        Click(Filter("Все"));
        await Layout(view, 1110, 836);

        foreach (var skin in new[] { TaskbarSkin.Aurora, TaskbarSkin.Pocket, TaskbarSkin.Graphite })
        {
            Application.Current.Resources.MergedDictionaries[0] = new SkinResources(skin);
            await Layout(view, 1110, 836);
            var first = (ContentPresenter)view.Cards.ItemContainerGenerator.ContainerFromIndex(0);
            Click((Button)view.Cards.ItemTemplate.FindName("Open", first));
            await Task.Delay(900);
            await Layout(view, 1110, 836);
            Save(view, output, $"viewer-{skin}");
            Click(view.Back);
            await Task.Delay(300);
            await Layout(view, 1110, 836);
        }
        Console.WriteLine($"Saved to {output}");
    }

    private static async Task Layout(GalleryWindow view, int w, int h)
    {
        view.Width = w;
        view.Height = h;
        var timer = Stopwatch.StartNew();
        do
        {
            await Task.Delay(30);
            view.UpdateLayout();
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (view.PendingThumbnails == 0 && Math.Abs(view.ActualWidth - w) < 1 && Math.Abs(view.ActualHeight - h) < 1)
            {
                await Task.Delay(250);
                return;
            }
        } while (timer.ElapsedMilliseconds < 10000);
        throw new TimeoutException($"Layout {w}x{h}");
    }

    // Twice the window's pixel size, so screenshots stay sharp on high-density screens.
    private static void Save(FrameworkElement element, string folder, string name)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * 2), (int)Math.Ceiling(element.ActualHeight * 2),
            192, 192, PixelFormats.Pbgra32);
        image.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(file);
        Console.WriteLine($"  {name}.png");
    }
}
