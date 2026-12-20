using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ReferencePocket;

internal static partial class LibraryIntegrity
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--interrupt", var root, var step])
        {
            InterruptWrite(root, step).GetAwaiter().GetResult();
            return;
        }
        Run().GetAwaiter().GetResult();
        MetadataTests().GetAwaiter().GetResult();
        ExportConcurrency().GetAwaiter().GetResult();
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("PASS: " + description);
    }

    private static BitmapSource Image(int index)
    {
        int width = index == 4 ? 600 : 128;
        int height = index == 4 ? 960 : 80;
        var pixels = new int[width * height];
        Array.Fill(pixels, unchecked((int)0xff6253b0) + index);
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    private static bool Matches(string path, string id)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant() == id;
    }

    private static async Task Run()
    {
        var path = Directory.CreateDirectory(Path.Combine("work", "library-integrity-" + Guid.NewGuid().ToString("N"))).FullName;
        var root = Path.Combine(path, "library");
        var store = new LibraryStore(root);
        store.Load();
        var ids = new string[10];
        string Meta(int i) => Path.Combine(root, ids[i], "reference.json");
        string Original(int i) => store.Original(ids[i]);
        string Preview(int i) => store.Thumbnail(ids[i]);
        string Source(int i) => Path.Combine(path, $"{i}.png");
        var date = DateTimeOffset.UtcNow.AddDays(-12);
        for (int i = 1; i <= 9; i++)
        {
            var added = await store.AddAsync(Image(i), date);
            ids[i] = added.Entry.Id;
            File.Copy(Original(i), Source(i));
        }
        await store.UpdateAsync(ids[9], e => e with { DeletedAt = date });
        foreach (var i in new[] { 3, 6 })
            await store.UpdateAsync(ids[i], e => e with
            {
                Note = "keep", ManualTags = ["tag"], IsFavorite = true, Source = "source",
                Text = "OCR", Analysis = AnalysisState.Ready
            });

        var backup = Path.Combine(path, "backup.zip");
        var clean = await store.ExportAsync(backup);
        var before = File.ReadAllBytes(backup);
        bool Intact() => before.SequenceEqual(File.ReadAllBytes(backup)) &&
            !Directory.EnumerateFiles(path, ".pocket-*.zip").Any();
        Check(clean.Complete && clean.Saved == 8 && clean.SavedPath == backup, "clean export excludes trash");

        File.Delete(Meta(2) + ".bak"); // Legacy entry without a usable fallback.
        File.WriteAllText(Meta(2), "{");
        File.Delete(Original(3));
        File.WriteAllText(Preview(4), "broken");
        File.Delete(Preview(5));
        File.Copy(Source(1), Original(6), true); // Valid PNG under the wrong hash.
        var current = new LibraryStore(root);
        current.Load();
        Check(current.UnreadableCount == 2, "restart isolates bad JSON and missing original");

        try { await current.ExportAsync(backup); throw new Exception("incomplete export accepted"); }
        catch (IncompleteExportException e)
        {
            Check(e.Report is { Saved: 5, Unavailable: 1, Damaged: 2 } && Intact(),
                "silent export refuses partial replacement and cleans up");
        }
        var cancel = await current.ExportAsync(backup, _ => false);
        Check(cancel.SavedPath == null && Intact(), "declining keeps old ZIP byte for byte");
        var partial = await current.ExportAsync(backup, _ => true);
        Check(!partial.Complete && partial.SavedPath != backup && Intact(), "confirmation publishes a separate ZIP");
        using (var zip = ZipFile.OpenRead(partial.SavedPath!))
        {
            Check(zip.Entries.Count(e => e.Name == "image.png") == 5 &&
                new[] { 2, 3, 6, 9 }.All(i => zip.Entries.All(e => !e.FullName.StartsWith(ids[i]))) &&
                zip.GetEntry(ids[4] + "/preview.png") == null, "partial copy excludes damaged files and trash");
            using var reader = new StreamReader(zip.GetEntry("incomplete.txt")!.Open());
            var report = reader.ReadToEnd();
            Check(new[] { 2, 3, 6 }.All(i => report.Contains(ids[i])), "partial manifest identifies all omissions");
        }

        Check(ImageCodec.AnalysisImage(Original(4), Preview(4)).PixelHeight == 480, "analysis falls back to original");
        Check(ImageCodec.ReadPreview(current, current.Find(ids[4])!, 80)?.PixelHeight == 80 &&
            ImageCodec.Load(Preview(4)).PixelHeight == 480, "taskbar repairs corrupt portrait at full thumbnail size");
        Check(ImageCodec.ReadPreview(current, current.Find(ids[5])!) != null && File.Exists(Preview(5)),
            "missing preview rebuilt");
        var repair = await ImageImport.RunAsync(current, [Source(2), Source(3), Source(6)]);
        Check(repair is { Failed: 0, Duplicates: 0, MetadataReset: 1 } && repair.Repaired.Count == 3 &&
            current.UnreadableCount == 0 && current.Snapshot().Length == 9, "three repairs without extra records");
        var recovery = Directory.GetFiles(Path.Combine(root, ".recovery"));
        Check(recovery.Length == 2 && recovery.Any(f => File.ReadAllText(f) == "{") &&
            recovery.Any(f => Matches(f, ids[1])), "replaced metadata and overwritten PNG retained byte for byte");
        var again = new LibraryStore(root);
        again.Load();
        Check(new[] { 3, 6 }.All(i => again.Find(ids[i]) is
            { Note: "keep", IsFavorite: true, ManualTags: ["tag"], Source: "source", Text: "OCR", Analysis: AnalysisState.Ready } e &&
            e.SavedAt == date && e.Revision == 1), "metadata preserved after restart");
        var duplicate = await ImageImport.RunAsync(again, [Source(3), Source(6), Source(9)]);
        Check(duplicate.Duplicates == 2 && duplicate.Trashed == 1 && duplicate.Repaired.Count == 0, "healthy duplicates unchanged");

        File.WriteAllText(Original(9), "damaged");
        var trashed = await again.AddAsync(Image(9), DateTimeOffset.UtcNow);
        Check(trashed.Repaired && trashed.Entry.DeletedAt == date && Matches(Original(9), ids[9]), "repair keeps trash state");
        File.WriteAllText(Meta(3), "not json");
        var hot = await again.AddAsync(Image(3), DateTimeOffset.UtcNow);
        Check(hot.Repaired && hot.Entry.Note == "keep", "loaded metadata reused if disk JSON fails during session");
        File.WriteAllText(Original(6), "broken");
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => again.AddAsync(Image(6), date)));
        Check(concurrent.Count(x => x.Repaired) == 1 && Matches(Original(6), ids[6]), "concurrent repairs serialize");

        using (File.Open(Original(1), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var busy = await again.ExportAsync(backup, _ => false);
            Check(busy.Unavailable == 1 && Intact(), "locked source protects earlier ZIP");
            var blocked = await ImageImport.RunAsync(again, [Source(1)]);
            Check(blocked.Failed == 1 && blocked.Repaired.Count == 0, "locked original is never replaced");
        }
        using (File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { await again.ExportAsync(backup); throw new Exception("locked destination replaced"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Check(Intact(), "locked destination leaves no staged file");
        var final = await again.ExportAsync(backup);
        var restored = Path.Combine(path, "restored");
        ZipFile.ExtractToDirectory(backup, restored);
        var loaded = new LibraryStore(restored);
        Check(final.Complete && loaded.Load().Count == 8 &&
            ids.Skip(1).Take(8).All(id => Matches(loaded.Original(id), id)), "restored ZIP matches all eight hashes");

        var temp = Meta(9) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var unknown = Meta(9) + ".interrupted.tmp";
        File.WriteAllText(temp, "unfinished");
        File.WriteAllText(unknown, "unknown");
        try { await again.PurgeAsync(ids[9]); throw new Exception("foreign file removed"); }
        catch (UnsafePurgeException) { }
        Check(File.Exists(temp) && File.Exists(unknown) && File.Exists(Original(9)), "purge preflights every file");
        File.Move(unknown, Path.Combine(path, "kept"));
        await again.PurgeAsync(ids[9]);
        Check(!Directory.Exists(Path.Combine(root, ids[9])), "purge handles only known temporary names");

        var orphan = Directory.CreateDirectory(Path.Combine(root, new string('b', 64))).FullName;
        File.WriteAllText(Path.Combine(orphan, "reference.json"), "{");
        var changed = await again.ExportAsync(backup, _ => false);
        Check(changed.Damaged == 1 && changed.SavedPath == null, "export detects new broken directory since launch");

        var empty = new LibraryStore(Path.Combine(path, "empty"));
        empty.Load();
        before = File.ReadAllBytes(backup);
        var none = await empty.ExportAsync(backup);
        Check(none.SavedPath == null && Intact(), "empty library never replaces an existing backup");
        var only = (await empty.AddAsync(Image(1), date)).Entry;
        File.Delete(empty.Original(only.Id));
        var unavailable = await empty.ExportAsync(backup, _ => true);
        Check(unavailable is { SavedPath: null, Unavailable: 1 } && Intact() &&
            Directory.GetFiles(path, "*-partial-*.zip").Length == 1, "no ZIP if all records are damaged");
        try { await again.ExportAsync(Original(1)); throw new Exception("export over an original allowed"); }
        catch (IOException) { }
        Check(Matches(Original(1), ids[1]), "non-ZIP destination rejected");
    }
}
