using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    // Match the 1.2.1.1 fixture. No user paths, image imports or clipboard access.
    private static async Task Load1000(string root)
    {
        const int w = 2560, h = 1440, count = 1000;
        static BitmapSource Frame(int seed)
        {
            var pixels = new int[w*h];
            Array.Fill(pixels, unchecked((int)0xff292c38));
            var rng = new Random(seed);
            for (int y = 40; y < h-16; y += 28)
                Array.Fill(pixels, unchecked((int)0xff000000) | rng.Next(0xffffff), y*w+64, rng.Next(90,w-128));
            for (int y = 90; y < 390; y++)
                Array.Fill(pixels, unchecked((int)0xff000000) | (seed+1)*5555, y*w+128, 512);
            var source = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
            source.Freeze();
            return source;
        }
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        var expected = new Dictionary<string,(string Preview, string Pixels, byte[] Document)>();
        var path = Directory.CreateDirectory(Path.Combine(root,"legacy")).FullName;
        string alternate = "";
        for (int i = 0; i < count; i++)
        {
            var image = Frame(i);
            var (png, preview, hash) = ImageCodec.Encode(image);
            if (i == count-1)
            {
                using var buffer = new MemoryStream();
                var encoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.On };
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(buffer);
                alternate = Hash(buffer.ToArray());
                Check(alternate != Hash(png), "same pixels encoded as a different PNG");
                png = buffer.ToArray();
            }
            var id = Hash(png);
            var folder = Directory.CreateDirectory(Path.Combine(path,id)).FullName;
            var metadata = JsonSerializer.SerializeToUtf8Bytes(new {
                Id=id, SavedAt=DateTimeOffset.UnixEpoch.AddMinutes(i), Width=w, Height=h, Revision=i,
                IsFavorite=i%7==0, Note="Заметка " + i, Extension=i,
                DeletedAt = i%20 == 1 ? DateTimeOffset.UnixEpoch.AddYears(1) : (DateTimeOffset?)null,
                Analysis=1
            });
            File.WriteAllBytes(Path.Combine(folder,"image.png"),png);
            File.WriteAllBytes(Path.Combine(folder,"preview.png"),preview);
            File.WriteAllBytes(Path.Combine(folder,"reference.json"),metadata);
            File.WriteAllBytes(Path.Combine(folder,"reference.json.bak"),metadata);
            expected.Add(id,(Hash(preview),hash,metadata));
            if ((i+1)%100==0) Console.WriteLine($"Generated {i+1} of {count}");
        }

        async Task<LibraryStore> Open(string title)
        {
            var db = new LibraryStore(path);
            var timer = Stopwatch.StartNew();
            await db.LoadInitialAsync(CancellationToken.None,_ => {});
            Console.WriteLine($"{title}: {timer.ElapsedMilliseconds} ms, reads={db.MetadataReads}");
            return db;
        }
        async Task<StoreResult> Insert(LibraryStore db, int seed, string title)
        {
            var frame = Frame(seed);
            var timer = Stopwatch.StartNew();
            var result = await db.AddAsync(frame, DateTimeOffset.UtcNow);
            Console.WriteLine($"{title}: {timer.ElapsedMilliseconds} ms, differences={db.Comparisons}, verified={db.Verified}, full reads={db.OriginalHashes}");
            return result;
        }

        var legacy = await Open("Initial load");
        Check(legacy.Snapshot().Length == count && legacy.Snapshot().All(x => x.PixelHash == null) &&
            legacy.Snapshot().Count(x => x.DeletedAt.HasValue) == 50, "1000 legacy records, 50 in trash, no precomputed hashes");
        Check((await Insert(legacy,1000,"First new frame")).Added,"first new frame saved");
        Check(legacy.OriginalHashes == 0, "first new frame rejects 1000 legacy candidates without reading whole originals");
        Check((await Insert(legacy,1001,"Next new frame")).Added,"subsequent new frame saved");
        var db = await Open("Reopen before migration");
        Check(!(await Insert(db,0,"Exact duplicate")).Added,"exact duplicate reused");
        Check((await Insert(db,999,"Alternate PNG duplicate")).Entry.Id == alternate,"alternate PNG reused before indexing");
        Check(db.OriginalHashes == 1, "only the fully matching legacy original is read for integrity");
        Check((await Insert(db,1002,"New frame after reopening")).Added,"another new frame saved");
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var migration = Stopwatch.StartNew();
        var indexing = db.BackfillPixelHashesAsync(db.Snapshot(), () => false, CancellationToken.None);
        await Task.Delay(1500);
        Check(!indexing.IsCompleted && (await Insert(db,1003,"New during migration")).Added,"concurrent save during indexing");
        await indexing;
        Console.WriteLine($"Throttled migration including concurrent save: {migration.ElapsedMilliseconds} ms, CPU {(process.TotalProcessorTime-cpu).TotalSeconds:F2} s");
        var final = await Open("Reopen after migration");
        Check(final.Snapshot().Length == 1004 && final.UnreadableCount == 0 &&
              final.Snapshot().All(x => x.PixelHash != null), "all 1004 records readable and indexed after restart");
        Check((await Insert(final,1004,"First new after migration")).Added && final.Comparisons == 0 &&
              final.Verified == 0,"first new save after indexing decodes no old originals");
        Check((await Insert(final,999,"Alternate PNG after migration")).Entry.Id == alternate &&
              final.Snapshot().Length == 1005,"alternate duplicate still reuses its original ID");
        foreach (var (id, original) in expected)
        {
            var doc = Path.Combine(path,id,"reference.json");
            var bytes = File.ReadAllBytes(doc);
            var json = JsonNode.Parse(bytes)!.AsObject();
            if (Hash(File.ReadAllBytes(final.Original(id))) != id ||
                Hash(File.ReadAllBytes(final.Thumbnail(id))) != original.Preview ||
                !bytes.SequenceEqual(File.ReadAllBytes(doc+".bak")) ||
                json["PixelHash"]?.GetValue<string>() != original.Pixels ||
                !json.Remove("PixelHash") || !JsonNode.DeepEquals(json,JsonNode.Parse(original.Document)))
                throw new InvalidDataException("Mismatch for " + id);
        }
        Check(expected.Count == count, "2000 PNGs unchanged, 1000 verified hashes, metadata and backups intact");
        process.Refresh();
        Console.WriteLine($"Peak working set including generation: {process.PeakWorkingSet64/1048576.0:F1} MiB");
    }
}
