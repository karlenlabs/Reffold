using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;

// Run in its own process. No hooks, taskbar changes or personal library data.
internal static class MemoryIdle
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
        Console.WriteLine("PASS: " + message);
    }

    private static async Task Run()
    {
        var path = Path.GetFullPath(Path.Combine("work", "idle-" + Guid.NewGuid().ToString("N")));
        var store = new LibraryStore(Path.Combine(path, "library"));
        store.Load();
        var entry = (await store.AddAsync(MakeFrame(), DateTimeOffset.UtcNow)).Entry;
        await store.UpdateAsync(entry.Id, e => e with { Text = "Recently played", Analysis = AnalysisState.Ready });
        Application.Current.Resources.MergedDictionaries.Add(new SkinResources(TaskbarSkin.Pocket));
        var view = new GalleryWindow(store, settings: path);
        var busy = true;
        int attempts = 0;
        var memory = new IdleMemory(() => { attempts++; return busy || view.IsWorking; }, TimeSpan.FromMilliseconds(200));
        memory.Watch(view);
        view.UpdateEntries(store.Snapshot());

        static async Task WaitFor(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < 8000) await Task.Delay(20);
            if (!condition()) throw new TimeoutException();
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task OpenFrame()
        {
            view.Open();
            view.Search.Text = "Recently";
            view.UpdateLayout();
            await WaitFor(() => view.PendingThumbnails == 0 && view.Cards.Items.Count == 1);
            var first = (ContentPresenter)view.Cards.ItemContainerGenerator.ContainerFromIndex(0);
            Click((Button)view.Cards.ItemTemplate.FindName("Open", first));
            await WaitFor(() => view.PickerButton.IsEnabled);
            Check(view.Preview.Source is BitmapSource { PixelWidth:3840, PixelHeight:2160 }, "4K frame loaded");
        }

        await OpenFrame();
        view.Note.Text = "черновик";
        view.Tags.Text = "навигация, форма";
        view.SourceUrl.Text = "https://example.org/ref";
        var image = new WeakReference(view.Preview.Source);
        view.Close();
        Check(!view.IsVisible && view.ThumbnailBytes == 0 && view.Cards.Items.Count == 0 &&
            view.Preview.Source == null && view.MovingImage.Source == null, "hidden gallery releases images and cards");
        view.Open();
        await Task.Delay(450);
        Check(attempts == 0, "immediate reopen cancels cleanup");
        view.Close();
        await WaitFor(() => attempts > 0);
        int start = GC.CollectionCount(GC.MaxGeneration);
        await WaitFor(() => attempts >= 2);
        Check(GC.CollectionCount(GC.MaxGeneration) == start, "busy work defers collection");
        busy = false;
        await WaitFor(() => GC.CollectionCount(GC.MaxGeneration) > start && !image.IsAlive);
        Check(!image.IsAlive, "idle collection releases 4K bitmap");
        int settled = attempts;
        await Task.Delay(480);
        Check(attempts == settled, "idle timer stays stopped after collection");
        await OpenFrame();
        Check(view.Note.Text == "черновик" && view.Tags.Text == "навигация, форма" &&
            view.SourceUrl.Text == "https://example.org/ref" && view.DraftBar.IsVisible, "unsaved fields survive cleanup");
        Click(view.SaveEdits);
        await WaitFor(() => !view.IsWorking);
        Check(new LibraryStore(store.Root).Load()[0] is { Note: "черновик", ManualTags: ["навигация", "форма"],
            Source: "https://example.org/ref", Text: "Recently played" }, "draft saves correctly after reopening");
        view.Close();
        memory.Stop();
        await Task.Delay(400);
        Check(attempts == settled, "stop cancels pending cleanup");
    }

    private static BitmapSource MakeFrame()
    {
        var pixels = new int[3840 * 2160];
        Array.Fill(pixels, unchecked((int)0xff6253b0));
        var frame = BitmapSource.Create(3840, 2160, 96, 96, PixelFormats.Bgra32, null, pixels, 3840 * 4);
        frame.Freeze();
        return frame;
    }
}
