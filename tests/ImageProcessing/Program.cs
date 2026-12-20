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

internal static partial class ImageProcessing
{
    static void Check(bool success, string description)
    {
        if (!success) throw new InvalidDataException(description);
        Console.WriteLine("PASS: " + description);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var root = Directory.CreateDirectory(Path.GetFullPath("work/images-" + Guid.NewGuid().ToString("N"))).FullName;
            if (args is ["--load-1000"]) Load1000(root).GetAwaiter().GetResult();
            else if (args.Length == 0) Run(root).GetAwaiter().GetResult();
            else return 2;
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static BitmapSource Image(int w = 72, int h = 48, int dpi = 96, bool alpha = false)
    {
        var pixels = new byte[w * h * 4];
        for (int p = 0; p < w * h; p++)
        {
            pixels[4*p] = (byte)(13 * p);
            pixels[4*p+1] = (byte)(p / 17);
            pixels[4*p+2] = (byte)(p / 5);
            pixels[4*p+3] = alpha ? (byte)p : (byte)255;
        }
        var image = BitmapSource.Create(w, h, dpi, dpi, PixelFormats.Bgra32, null, pixels, w * 4);
        image.Freeze();
        return image;
    }

    static int[] Pixels(BitmapSource bitmap)
    {
        var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
        new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    static void Photo(string file, bool jpeg, ushort orientation, BitmapSource? source = null)
    {
        var metadata = new BitmapMetadata(jpeg ? "jpg" : "tiff");
        metadata.SetQuery(jpeg ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}", orientation);
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 95 } : new TiffBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source ?? Image(), null, metadata, null));
        using var output = File.Create(file);
        encoder.Save(output);
    }

    static bool Correct(BitmapSource raw, BitmapSource oriented, int orientation)
    {
        int w = raw.PixelWidth, h = raw.PixelHeight;
        if (oriented.PixelWidth != (orientation >= 5 ? h : w) ||
            oriented.PixelHeight != (orientation >= 5 ? w : h)) return false;
        int[] before = Pixels(raw), after = Pixels(oriented);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int target = orientation switch
            {
                2 => y*w + w-1-x, 3 => (h-1-y)*w + w-1-x, 4 => (h-1-y)*w + x,
                5 => x*h + y, 6 => x*h + h-1-y, 7 => (w-1-x)*h + h-1-y, 8 => (w-1-x)*h + y,
                _ => y*w + x
            };
            if (before[y*w+x] != after[target]) return false;
        }
        return true;
    }

    static async Task Run(string root)
    {
        await LegacyIndex(root);
        var store = new LibraryStore(Path.Combine(root, "photos"));
        store.Load();
        foreach (bool jpeg in new[]{ true, false })
        for (ushort n = 1; n <= 8; n++)
        {
            var name = $"orientation-{n}." + (jpeg ? "jpg" : "tif");
            var file = Path.Combine(root, name);
            Photo(file, jpeg, n);
            var bytes = File.ReadAllBytes(file);
            var raw = ImageCodec.Load(file);
            var oriented = ImageCodec.ReadFile(file);
            Check(oriented.IsFrozen && Correct(raw, oriented, n), $"{name} all pixels");
            var import = await ImageImport.RunAsync(store, [file]);
            var id = import.Added.Single();
            var entry = store.Find(id)!;
            Check(entry.Width == oriented.PixelWidth && entry.Height == oriented.PixelHeight &&
                Correct(raw, ImageCodec.ReadFile(store.Original(id)), n) &&
                Correct(raw, ImageCodec.Load(store.Thumbnail(id)), n) &&
                bytes.SequenceEqual(File.ReadAllBytes(file)) &&
                (await ImageImport.RunAsync(store, [file])).Duplicates == 1, $"{name} normalized PNG, thumbnail and repeat");
        }
        var invalid = Path.Combine(root, "invalid.jpg");
        Photo(invalid, true, 19);
        Check(Correct(ImageCodec.Load(invalid), ImageCodec.ReadFile(invalid), 1), "unknown orientation leaves image unchanged");
        var large = Path.Combine(root, "large.jpg");
        Photo(large, true, 6, Image(1200, 800));
        var portrait = (await ImageImport.RunAsync(store, [large])).Added.Single();
        Check(store.Find(portrait) is { Width: 800, Height: 1200 } &&
            ImageCodec.Load(store.Thumbnail(portrait)) is { PixelWidth: 320, PixelHeight: 480 },
            "orientation applied before thumbnail downscaling");

        var original = Image(400, 333, 144, true);
        var encoded = ImageCodec.Encode(original);
        var hash = encoded.PixelHash;
        Check(hash.Length == 64 && hash == ImageCodec.Encode(Image(400, 333, 96, true)).PixelHash, "DPI independent identity");
        Check(hash != ImageCodec.Encode(Image(333, 400, 144, true)).PixelHash, "same bytes in different shapes differ");
        Check(hash != ImageCodec.Encode(Image(400, 333)).PixelHash, "alpha participates in identity");
        var changed = Pixels(original);
        changed[^1] ^= 1;
        var onePixel = BitmapSource.Create(400, 333, 144, 144, PixelFormats.Bgra32, null, changed, 400 * 4);
        onePixel.Freeze(); // AddAsync encodes this fixture on a worker thread.
        Check(hash != ImageCodec.Encode(onePixel).PixelHash, "one changed color bit produces a distinct identity");
        using (var stream = new MemoryStream(encoded.Png))
            Check(ImageCodec.HashStoredPixels(stream) == hash, "streamed BGRA rows including zero and partial alpha");

        var library = Path.Combine(root, "library");
        var db = new LibraryStore(library);
        db.Load();
        var date = DateTimeOffset.UtcNow.AddYears(-1);
        var added = await db.AddAsync(original, date);
        var standard = added.Entry.Id;
        var meta = Path.Combine(library, standard, "reference.json");
        Check(added.Entry.PixelHash == hash && JsonNode.Parse(File.ReadAllBytes(meta))!["PixelHash"]!.GetValue<string>() == hash &&
            File.ReadAllBytes(meta).SequenceEqual(File.ReadAllBytes(meta + ".bak")), "new hash persisted in both documents");
        Check(standard == Convert.ToHexStringLower(SHA256.HashData(encoded.Png)), "folder ID still hashes encoded original");
        await db.UpdateAsync(standard, e => e with { DeletedAt = date });
        await db.PurgeAsync(standard);

        // Independent, lossless PNG representation with different DPI and interlacing.
        using var buffer = new MemoryStream();
        var encoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.On };
        encoder.Frames.Add(BitmapFrame.Create(original));
        encoder.Save(buffer);
        byte[] other = buffer.ToArray();
        string id2 = Convert.ToHexStringLower(SHA256.HashData(other));
        buffer.Position = 0;
        Check(standard != id2 && ImageCodec.HashStoredPixels(buffer) == hash, "distinct PNG byte streams, identical decoded pixels");
        var folder = Directory.CreateDirectory(Path.Combine(library, id2)).FullName;
        var document = Path.Combine(folder, "reference.json");
        var legacy = new ReferenceEntry { Id = id2, Width = 400, Height = 333, Note = "keep", SavedAt = date, IsFavorite = true };
        File.WriteAllBytes(Path.Combine(folder, "image.png"), other);
        File.WriteAllBytes(Path.Combine(folder, "preview.png"), encoded.Thumbnail);
        File.WriteAllBytes(document, JsonSerializer.SerializeToUtf8Bytes(legacy));
        var baseline = File.ReadAllBytes(document);
        Check(!JsonNode.Parse(baseline)!.AsObject().ContainsKey("PixelHash"), "legacy fixture has no PixelHash");
        db.Load();
        await db.AddAsync(onePixel, date);
        Check(db.Comparisons == 1 && db.Verified == 0, "a differing byte is only a negative hint");
        var differentId = db.Snapshot().Single(e => e.Id != id2).Id;
        await db.UpdateAsync(differentId, e => e with { DeletedAt = date });
        await db.PurgeAsync(differentId);
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => db.AddAsync(original, DateTimeOffset.Now)));
        Check(concurrent.All(r => !r.Added && !r.Repaired && r.Entry.Id == id2 && r.Entry.Note == "keep" && r.Entry.IsFavorite) &&
            db.Snapshot().Length == 1 && baseline.SequenceEqual(File.ReadAllBytes(document)) &&
            other.SequenceEqual(File.ReadAllBytes(db.Original(id2))), "concurrent alternate-encoder duplicates preserve old ID, metadata and original");
        var loading = new LibraryStore(library);
        using var pause = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var scan = loading.LoadInitialAsync(CancellationToken.None, _ => { pause.Set(); release.Wait(TimeSpan.FromSeconds(15)); });
        try
        {
            Check(pause.Wait(TimeSpan.FromSeconds(10)) && !(await loading.AddAsync(original, date)).Added, "duplicate during incomplete startup");
        }
        finally { release.Set(); }
        await scan;
        Check(loading.Snapshot().Single().Id == id2, "startup reconciles live match");
        var edited = await db.UpdateAsync(id2, e => e with { DeletedAt = date });
        Check(edited.PixelHash == hash && edited.Revision == 1, "verified legacy hash persisted on normal edit");
        var reopened = new LibraryStore(library);
        reopened.Load();
        var trash = await reopened.AddAsync(original, DateTimeOffset.Now);
        Check(!trash.Added && trash.Entry.DeletedAt == date && trash.Entry.Id == id2,
            "pixel duplicate does not resurrect trash");
        await reopened.UpdateAsync(id2, e => e with { DeletedAt = null });
        var zip = Path.Combine(root, "export.zip");
        Check((await reopened.ExportAsync(zip)).Saved == 1, "alternate original still passes ZIP integrity");
        ZipFile.ExtractToDirectory(zip, Path.Combine(root, "extracted"));
        var restored = new LibraryStore(Path.Combine(root, "extracted"));
        restored.Load();
        Check((await restored.AddAsync(original, date)).Entry.Id == id2, "pixel identity survives ZIP restore");
        File.WriteAllBytes(restored.Original(id2), [1,2,3]);
        var captured = await restored.AddAsync(original, date);
        Check(captured.Added && captured.Entry.Id == standard && File.ReadAllBytes(restored.Original(id2)).Length == 3,
            "damaged alternate original never hides the new capture or gets overwritten");
        await reopened.UpdateAsync(id2, e => e with { DeletedAt = date });
        await reopened.PurgeAsync(id2);
        Check((await reopened.AddAsync(original, date)).Added, "purge allows reimport");

        var different = Image(400, 333);
        var fake = JsonNode.Parse(File.ReadAllBytes(meta))!;
        fake["PixelHash"] = ImageCodec.Encode(different).PixelHash;
        File.WriteAllText(meta, fake.ToJsonString());
        reopened.Load();
        Check((await reopened.AddAsync(different, date)).Added && reopened.Snapshot().Length == 2,
            "forged pixel hash cannot hide a different image");
        fake["PixelHash"] = "broken";
        File.WriteAllText(meta, fake.ToJsonString());
        reopened.Load();
        Check(reopened.Find(standard)?.PixelHash == null && reopened.UnreadableCount == 0,
            "unrecognized optional hash treated as legacy metadata");
    }
}
