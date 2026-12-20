using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;

// Run in its own process. No hooks, taskbar changes or personal library data.
internal static class GalleryPerformance
{
    private sealed class TestApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }

    [STAThread]
    public static int Main()
    {
        var app = new TestApp();
        app.InitializeComponent();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { await Run(); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static async Task Run()
    {
        Application.Current.Resources.MergedDictionaries.Add(new SkinResources(TaskbarSkin.Pocket));
        string path = Path.GetFullPath(Path.Combine("work", "gallery-test-" + Guid.NewGuid().ToString("N")));
        var store = new LibraryStore(path);
        string text = string.Concat(Enumerable.Repeat("Recently played · настройка шрифта и навигация ",10));
        var entries = Enumerable.Range(0,10000).Select(i => new ReferenceEntry
        {
            Id = i.ToString("x64"), Width = 480, Height = 240 + 80 * (i % 4),
            SavedAt = DateTimeOffset.UtcNow.AddMinutes(-i), Text = text + i
        }).ToArray();

        // Unique first pixel allows detection of stale results on fast scroll.
        for (int i = 0; i < 240; i++)
        {
            var entry = entries[i];
            Directory.CreateDirectory(Path.Combine(path, entry.Id));
            var pixels = new int[entry.Width * entry.Height];
            Array.Fill(pixels, unchecked((int)0xff785000) + i);
            var image = BitmapSource.Create(entry.Width, entry.Height, 96, 96, PixelFormats.Bgra32, null, pixels, entry.Width * 4);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(store.Thumbnail(entry.Id));
            png.Save(file);
        }

        var view = new GalleryWindow(store, settings:path);
        view.UpdateEntries(entries);
        view.Open();

        async Task Settle()
        {
            var clock = Stopwatch.StartNew();
            do
            {
                view.UpdateLayout();
                await view.Dispatcher.InvokeAsync(() => {}, DispatcherPriority.ApplicationIdle);
                if (view.PendingThumbnails == 0 && view.CountLabel.Text != "Поиск…") return;
                await Task.Delay(10);
            } while (clock.ElapsedMilliseconds < 10000);
            throw new TimeoutException("Images or search still pending");
        }

        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task InspectViewport()
        {
            await Settle();
            var cards = view.Cards.Items.Cast<GalleryWindow.ReferenceCard>().ToArray();
            int loaded = 0, onScreen = 0;
            foreach (var card in cards)
            {
                if (card.Thumbnail is BitmapSource image)
                {
                    var color = new byte[4];
                    image.CopyPixels(new Int32Rect(0,0,1,1), color,4,0);
                    Check(color[0] == Convert.ToByte(card.Id[^2..],16), "Stale image " + card.Id);
                    loaded++;
                }
                if (view.Cards.ItemContainerGenerator.ContainerFromItem(card) is not FrameworkElement el) continue;
                var origin = el.TranslatePoint(new Point(),view.GalleryScroll);
                if (origin.Y >= view.GalleryScroll.ViewportHeight || origin.Y + el.ActualHeight <= 0) continue;
                onScreen++;
                Check(card.Thumbnail != null,"Blank visible thumbnail");
            }
            Check(onScreen > 0 && loaded > 0 && loaded < cards.Length, "Viewport virtualization failed");
            Check(view.ThumbnailBytes <= GalleryWindow.ThumbnailLimit,"Cache over budget");
            Console.WriteLine($"cards={cards.Length} visible={onScreen} loaded={loaded} cacheBytes={view.ThumbnailBytes}");
        }

        view.Width = 930;
        view.Height = 640;
        view.Search.Text = "missing";
        view.Search.Text = "параметры";
        await Settle();
        Check(view.CountLabel.Text.StartsWith("10000"),"Latest query or synonym missing");
        view.Search.Clear();
        view.Masonry = true;
        await InspectViewport();
        for (int page = 1; page <= 4; page++)
        {
            view.GalleryScroll.ScrollToBottom();
            await InspectViewport();
            double offset = view.GalleryScroll.VerticalOffset;
            var first = view.Cards.Items[0];
            Click(view.More);
            await InspectViewport();
            Check(ReferenceEquals(view.Cards.Items[0],first), "Page rebuilt");
            Check(Math.Abs(view.GalleryScroll.VerticalOffset - offset) < 2, "Scroll jumped");
        }
        Click(view.SelectImages);
        Click(view.SelectAll);
        Check(view.SelectionCount.Text.Contains("10000"), "Select all truncated");
        for (int i=0; i<10; i++)
        {
            view.GalleryScroll.ScrollToVerticalOffset(view.GalleryScroll.ScrollableHeight * ((i * 7) % 10) / 10);
            await Task.Delay(12);
        }
        await InspectViewport();
        Check(view.Cards.Items.Cast<GalleryWindow.ReferenceCard>().All(c => c.IsMarked), "Selection lost");
        Click(view.SelectImages);
        view.Masonry = false;
        view.GalleryScroll.ScrollToTop();
        await InspectViewport();
        view.Search.Text = "noresults";
        await Settle();
        Check(view.Cards.Items.Count == 0, "Empty query");
        view.Close();
        view.Open();
        view.Search.Text = "missing";
        view.Close();
        view.Open();
        view.Search.Text = "updatedrecord";
        var edited = entries.ToArray();
        edited[1] = edited[1] with { Note = "updatedrecord" };
        view.UpdateEntries(edited);
        await Settle();
        Check(view.Cards.Items.Count == 1 && ((GalleryWindow.ReferenceCard)view.Cards.Items[0]).Id == entries[1].Id,
            "Stale search after reopen and edit");
        view.Search.Clear();
        view.Close();
        await Settle();
        Check(view.ThumbnailBytes == 0 && view.Cards.Items.Count == 0, "Images retained after collapse");
        Console.WriteLine("PASS: paging, scrolling, pixels, budget, selection, search, cancellation, collapse");
    }
}
