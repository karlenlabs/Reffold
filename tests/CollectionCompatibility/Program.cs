using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ReferencePocket;

// Compile the same client with each release's actual storage, codec and search code.
internal static class CollectionCompatibility
{
    const int Count = 32;
    const string Edit = "Правка в .NET 10";
    static DateTimeOffset Saved(int i) => new DateTimeOffset(2026, 12, 1, 18, 30, 0, TimeSpan.FromHours(3)).AddMinutes(i);
    static bool Trash(int i) => i % 8 == 7;

    static BitmapSource Sample(int i)
    {
        var (w, h) = i switch
        {
            0 => (1, 1), 1 => (3840, 2160), 2 => (513, 1123), 3 => (960, 500),
            _ => (128 + i * 7, 82 + i * 9)
        };
        var pixels = new byte[w * h * 4];
        for (int y = 0, p = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            pixels[p++] = (byte)(x + i);
            pixels[p++] = (byte)(y + i * 5);
            pixels[p++] = (byte)(x / 8 + y / 16);
            pixels[p++] = i % 3 == 2 ? (byte)(x + y) : (byte)255;
        }
        int dpi = i % 2 == 0 ? 96 : 144;
        var image = BitmapSource.Create(w, h, dpi, dpi, PixelFormats.Bgra32, null, pixels, w * 4);
        image.Freeze();
        return image;
    }

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    static async Task<string> Add(LibraryStore store, int i)
    {
        var source = Sample(i);
        var result = await store.AddAsync(source, Saved(i));
        Check(result.Added, $"Create {i}");
        var profile = VisualProfile.Analyze(source);
        await store.UpdateAsync(result.Entry.Id, e => e with
        {
            DeletedAt = Trash(i) ? Saved(i).AddDays(1) : null,
            IsFavorite = i % 4 == 0, Category = "Медиаплееры",
            AutoTags = ["тёмный", "плеер"], ManualTags = i % 2 == 0 ? ["музыка", "ритм"] : null,
            Text = $"Recently played {i}", Note = $"Синий фон 🎵\n№ {i}",
            Source = $"https://example.org/ref/{i}", Analysis = AnalysisState.Ready, Visual = profile
        });
        return result.Entry.Id;
    }

    static async Task Verify(string path, string[] ids, bool edited, bool exported)
    {
        var store = new LibraryStore(path);
        await store.LoadInitialAsync(CancellationToken.None, _ => { });
        var indices = Enumerable.Range(0, ids.Length).Where(i => !exported || !Trash(i)).ToArray();
        Check(store.UnreadableCount == 0 && store.Snapshot().Select(e => e.Id)
            .SequenceEqual(indices.Reverse().Select(i => ids[i])), "Unreadable, missing, reordered or extra records");
        foreach (var i in indices)
        {
            var id = ids[i];
            var entry = store.Find(id)!;
            var baseline = i == Count ? "new-record" : "seed";
            var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(baseline, id, "reference.json")))!;
            // The 1.1.2 reader intentionally ignores the new optional property.
            if (Environment.Version.Major == 8) expected.AsObject().Remove("PixelHash");
            if (edited && i == 0)
            {
                expected["Note"] = Edit;
                expected["Revision"] = 2L;
            }
            Check(JsonNode.DeepEquals(expected, JsonSerializer.SerializeToNode(entry)), $"Metadata {i}");
            Check(entry.Visual?.Valid == true && entry.SavedAt.EqualsExact(Saved(i)), $"Profile / timestamp {i}");
            Check(ReferenceSearch.Matches(entry, "recently played", "Медиаплееры") &&
                ReferenceSearch.Matches(entry, i % 2 == 0 ? "ритм" : "тёмный", null), $"Search {i}");
            var image = ImageCodec.ReadFile(store.Original(id));
            Check(image.PixelWidth == entry.Width && image.PixelHeight == entry.Height &&
                ImageCodec.ReadPreview(store, entry) != null, $"Decode {i}");
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.Original(id))))
                .Equals(id, StringComparison.OrdinalIgnoreCase), $"Original {i}");
            var duplicate = await store.AddAsync(Sample(i), Saved(i).AddYears(1));
            Check(!duplicate.Added && !duplicate.Repaired && duplicate.Entry.Id == id, $"Duplicate {i}");
            foreach (var name in new[] { "reference.json", "image.png", "preview.png" })
            {
                if (edited && i == 0 && name == "reference.json") continue;
                Check(File.ReadAllBytes(Path.Combine(baseline, id, name)).AsSpan()
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(path, id, name))), $"Modified {name} for {i}");
            }
        }
        Console.WriteLine($"PASS {path}: {indices.Length} entries, metadata, originals, previews, search, duplicate IDs and file bytes");
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            var mode = args.Single();
            Console.WriteLine($"{mode} on .NET {Environment.Version}");
            Check(Environment.Version.Major == (mode == "upgrade" ? 10 : 8), "Unexpected runtime");
            if (mode == "seed")
            {
                Check(!Directory.Exists("seed"), "Use a fresh test directory");
                var original = new LibraryStore("seed");
                original.Load();
                for (int i = 0; i < Count; i++)
                    File.AppendAllText("ids.txt", await Add(original, i) + "\n");
                Console.WriteLine($"PASS created {Count} records including 4 in trash");
                return 0;
            }

            var ids = File.ReadAllLines("ids.txt");
            Check(ids.Length == Count, "Incomplete fixture");
            if (mode == "upgrade")
            {
                await Verify("working", ids, false, false);
                var store = new LibraryStore("working");
                store.Load();
                var zip = Path.GetFullPath("active.zip");
                var export = await store.ExportAsync(zip);
                Check(export.Complete && export.Saved == Count - 4, "Export");
                ZipFile.ExtractToDirectory(zip, "exported");
                await Verify("exported", ids, false, true);
                await store.UpdateAsync(ids[0], e => e with { Note = Edit });
                var added = await Add(store, Count);
                File.WriteAllText("added.txt", added);
                var snapshot = Directory.CreateDirectory(Path.Combine("new-record", added));
                foreach (var file in Directory.GetFiles(Path.Combine(store.Root, added)))
                    File.Copy(file, Path.Combine(snapshot.FullName, Path.GetFileName(file)));
            }
            else if (mode == "rollback")
            {
                await Verify("working", ids.Append(File.ReadAllText("added.txt")).ToArray(), true, false);
                await Verify("exported", ids, false, true);
            }
            else throw new ArgumentException(mode);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
