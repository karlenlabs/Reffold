using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;

// Run in its own process. No hooks, taskbar changes or personal library data.
internal static class Startup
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

    private static BitmapSource Frame(int index)
    {
        var pixels = new int[96 * 64];
        Array.Fill(pixels, unchecked((int)0xff6253b0) + index);
        var image = BitmapSource.Create(96, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 96 * 4);
        image.Freeze();
        return image;
    }

    private static async Task Until(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.ElapsedMilliseconds < 10000) await Task.Delay(20);
        if (!ready()) throw new TimeoutException();
    }

    private static async Task Run()
    {
        var path = Path.GetFullPath(Path.Combine("work", "startup-" + Guid.NewGuid().ToString("N")));
        var library = Path.Combine(path, "library");
        var seed = new LibraryStore(library);
        seed.Load();
        var ids = new string[110];
        var date = DateTimeOffset.UtcNow.AddDays(-1);
        for (int i = 0; i < ids.Length; i++)
            ids[i] = (await seed.AddAsync(Frame(i), date.AddMinutes(-i))).Entry.Id;
        await seed.UpdateAsync(ids[0], e => e with { Note = "original", IsFavorite = true });
        await seed.UpdateAsync(ids[1], e => e with { DeletedAt = date });
        await seed.UpdateAsync(ids[2], e => e with { Note = "keep tags", ManualTags = ["tag"] });
        File.Delete(seed.Original(ids[2]));
        File.Delete(Path.Combine(library, ids[3], "reference.json.bak"));
        File.WriteAllText(Path.Combine(library, ids[3], "reference.json"), "{");
        var file = Path.Combine(path, "import.png");
        File.WriteAllBytes(file, ImageCodec.Encode(Frame(502)).Png);

        using var pocket = new TaskbarPocket(Dispatcher.CurrentDispatcher, new SkinPreference(path), new PocketSettings(path));
        ((TestApp)Application.Current).ConnectSkin(pocket);
        var store = new LibraryStore(library);
        var view = new GalleryWindow(store, preferences: pocket.Settings);
        var strip = new PreviewWindow(pocket, store, () => { });
        var uiThread = Environment.CurrentManagedThreadId;
        int worker = 0;
        using var resume = new ManualResetEventSlim();
        // Force a race between reading the last old record and publishing the collection.
        var loading = store.LoadInitialAsync(CancellationToken.None, count =>
        {
            if (count != ids.Length) return;
            Interlocked.Exchange(ref worker, Environment.CurrentManagedThreadId);
            if (!resume.Wait(TimeSpan.FromSeconds(25))) throw new TimeoutException("startup test stalled");
        });
        try
        {
            await Until(() => Volatile.Read(ref worker) != 0 || loading.IsCompleted);
            Check(worker != uiThread && store.IsLoading && store.Snapshot().Length == 0, "scan stays off dispatcher without publishing a partial collection");
            strip.UpdateEntries([]);
            Check(strip.EmptyHint.Text.Contains("Загружаю"), "preview explains loading");
            view.UpdateEntries([]);
            view.Open();
            view.ShowLoadProgress(ids.Length);
            Check(view.EmptyTitle.Text.Contains("110") && view.Empty.IsVisible &&
                !view.ExportZip.IsEnabled && !view.AnalyzeLibrary.IsEnabled && !view.SelectImages.IsEnabled,
                "loading state disables collection-wide actions");
            Check(view.AddImage.IsEnabled && view.Search.IsEnabled && view.PasteFromEmpty.IsVisible, "paste, import and search available");
            var destination = Path.Combine(path, "previous.zip");
            File.WriteAllText(destination, "unchanged");
            try { await store.ExportAsync(destination); throw new Exception("export during scan"); }
            catch (IOException) { }
            Check(File.ReadAllText(destination) == "unchanged", "premature export cannot replace previous archive");

            var healthy = await store.AddAsync(Frame(0), date);
            var trashed = await store.AddAsync(Frame(1), date);
            Check(!healthy.Added && !healthy.Repaired && healthy.Entry.IsFavorite, "existing image is a duplicate, not a repair");
            Check(!trashed.Added && !trashed.Repaired && trashed.Entry.DeletedAt == date, "duplicate stays in trash");
            await store.UpdateAsync(ids[0], e => e with { Note = "during scan" });
            var fixedImage = await store.AddAsync(Frame(2), date);
            Check(fixedImage.Repaired && fixedImage.Entry.ManualTags is ["tag"], "repair preserves tags during scan");
            var clipboardImage = Frame(500);
            var captures = await Task.WhenAll(store.AddAsync(clipboardImage, date), store.AddAsync(clipboardImage, date));
            Check(captures.Count(x => x.Added) == 1 && File.Exists(store.Original(captures[0].Entry.Id)),
                "two concurrent captures committed exactly once before scan finishes");
            var dropped = await ImageImport.RunAsync(store, [], Frame(501));
            Check(dropped.Added.Count == 1, "drop bitmap saves while scan is paused");
            view.CollectionChanged += () => view.UpdateEntries(store.Snapshot());
            await view.ImportAsync([file, file]);
            Check(store.Snapshot().Length == 6 && view.Cards.Items.Count == 0, "file import deduplicates without showing an incomplete grid");
            view.Close();
            view.Open();
            view.Search.Text = "during scan";
            Check(view.CountLabel.Text == "Загрузка…" && !view.ExportZip.IsEnabled, "early close and reopen preserve loading mode");
        }
        finally { resume.Set(); }
        await loading;
        var entries = store.Snapshot();
        view.UpdateEntries(entries);
        strip.UpdateEntries(App.ActiveEntries(entries));
        await Until(() => view.Cards.Items.Count == 1 && view.PendingThumbnails == 0);
        Check(view.Search.Text == "during scan" && view.CountLabel.Text == "1 кадр", "early search runs on the completed index");
        Check(!store.IsLoading && view.ExportZip.IsEnabled && view.AnalyzeLibrary.IsEnabled &&
            !strip.EmptyHint.Text.Contains("Загружаю"), "gallery and preview leave loading mode");
        Check(entries.Length == ids.Length + 2 && store.UnreadableCount == 1 && store.Find(ids[2]) != null,
            "all new records retained, repaired record no longer marked unreadable");
        Check(store.Find(ids[0]) is { Note: "during scan", IsFavorite: true }, "stale disk record cannot replace newer edits");
        var restart = new LibraryStore(library).Load();
        Check(entries.Select(e => e.Id).Order().SequenceEqual(restart.Select(e => e.Id).Order()), "disk and live collection agree");
        view.Search.Clear();
        Check(view.CountLabel.Text == "111 кадров", "final count excludes trash");
        view.Close();

        var interrupted = new LibraryStore(library);
        using var stop = new CancellationTokenSource();
        try { await interrupted.LoadInitialAsync(stop.Token, _ => stop.Cancel()); throw new Exception("missing cancellation"); }
        catch (OperationCanceledException) { }
        Check(!interrupted.IsLoading && interrupted.Snapshot().Length == 0, "cancellation leaves no partial snapshot");
        var empty = new LibraryStore(Path.Combine(path, "new"));
        await empty.LoadInitialAsync(CancellationToken.None, _ => { });
        Check(!empty.IsLoading && empty.Snapshot().Length == 0 && Directory.Exists(empty.Root), "first run creates an empty library");
        var broken = new LibraryStore(file);
        try { await broken.LoadInitialAsync(CancellationToken.None, _ => { }); throw new Exception("invalid root accepted"); }
        catch (IOException) { }
        Check(!broken.IsLoading && File.Exists(file), "invalid root reports error without overwriting the file");
    }
}
