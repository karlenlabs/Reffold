using System;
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

namespace ReferencePocket
{
    internal sealed partial class LibraryStore
    {
        internal int Comparisons => _differences.Count;
        internal int Verified => _verifiedPixels.Count;
        internal int MetadataReads;
        partial void ReadingMetadata() => Interlocked.Increment(ref MetadataReads);
        internal Action? BeforeHashCommit;
        partial void PixelCheckpoint() => BeforeHashCommit?.Invoke();
        internal int OriginalHashes;
        partial void HashingOriginal() => Interlocked.Increment(ref OriginalHashes);
    }
}

internal static partial class ImageProcessing
{
    private static async Task LegacyIndex(string root)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, "legacy")).FullName;
        const int w = 512, h = 300;
        BitmapSource Frame(int n)
        {
            var pixels = new int[w * h];
            Array.Fill(pixels, unchecked((int)0xffaa9933));
            pixels[n == 99 ? pixels.Length - 1 : 0] ^= n;
            var frame = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            frame.Freeze();
            return frame;
        }
        var images = Enumerable.Range(1, 8).Select(i => ImageCodec.Encode(Frame(i))).ToArray();
        string Meta(string id) => Path.Combine(path, id, "reference.json");
        var ids = images.Select((image,i) =>
        {
            string id = Convert.ToHexStringLower(SHA256.HashData(image.Png));
            var folder = Directory.CreateDirectory(Path.Combine(path, id)).FullName;
            File.WriteAllBytes(Path.Combine(folder, "image.png"), image.Png);
            var entry = new ReferenceEntry { Id=id, Width=w, Height=h, Note="original", Revision=5,
                SavedAt=DateTimeOffset.UnixEpoch.AddDays(-i), IsFavorite=true,
                DeletedAt=i == 1 ? DateTimeOffset.UtcNow : null };
            var json = JsonSerializer.SerializeToNode(entry)!;
            json["Extra"] = "untouched";
            File.WriteAllText(Meta(id), json.ToJsonString());
            return id;
        }).ToArray();
        var db = new LibraryStore(path);
        using var release = new ManualResetEventSlim();
        using var pause = new ManualResetEventSlim();
        var scan = db.LoadInitialAsync(CancellationToken.None, _ =>
        {
            pause.Set();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
        });
        try
        {
            Check(pause.Wait(TimeSpan.FromSeconds(10)), "startup records loaded before publication");
            await db.AddAsync(Frame(21), DateTimeOffset.Now);
            await db.AddAsync(Frame(22), DateTimeOffset.Now);
            Check(db.MetadataReads == 8 && db.Snapshot().Length == 2, "two early pastes share the startup metadata reads");
            Check(db.Comparisons == 8 && db.Verified == 0, "unequal legacy images stop without a full hash");
        }
        finally { release.Set(); }
        await scan;
        var entries = db.Snapshot().Where(e => e.PixelHash == null).ToArray();
        Check(entries.Length == 8 && await db.EnsureBackupsAsync(entries, default) == 0, "legacy backup pass precedes migration");
        using var stop = new CancellationTokenSource();
        var paused = db.BackfillPixelHashesAsync(entries, () => true, stop.Token);
        Check(!paused.IsCompleted && db.Verified == 0, "active use defers background reads");
        stop.Cancel();
        try { await paused; throw new InvalidOperationException(); } catch (OperationCanceledException) { }
        await db.BackfillPixelHashesAsync(entries[..2], () => false, default);
        Check(db.Verified == 2 && db.Comparisons == 6, "first batch persists only its own progress");
        var restart = new LibraryStore(path);
        restart.Load();
        Check(restart.Find(ids[1]) is { DeletedAt: not null, IsFavorite: true, Revision: 5 } trash &&
            trash.PixelHash == images[1].PixelHash, "restart retains trash, favorite, revision and hash");
        var firstJson = JsonNode.Parse(File.ReadAllBytes(Meta(ids[0])))!;
        Check(firstJson["Extra"]!.GetValue<string>() == "untouched" &&
            File.ReadAllBytes(Meta(ids[0])).SequenceEqual(File.ReadAllBytes(Meta(ids[0]) + ".bak")),
            "migration keeps unknown fields and identical backup");
        var result = new ReferenceAnalysis.Result("", [], "", AnalysisState.Ready);
        await restart.UpdateAsync(ids[0], result.Merge);
        await restart.UpdateAsync(ids[0], e => e with { Note = "after analysis" });
        var editedBytes = File.ReadAllBytes(Meta(ids[0]));
        var editedDoc = JsonNode.Parse(editedBytes)!;
        Check(editedDoc["Extra"]?.GetValue<string>() == "untouched" &&
            editedDoc["Note"]?.GetValue<string>() == "after analysis" &&
            editedBytes.SequenceEqual(File.ReadAllBytes(Meta(ids[0]) + ".bak")),
            "analysis and edits retain unknown fields in both documents");

        // Pause after the expensive read, before taking _writes.
        using var resume = new ManualResetEventSlim();
        using var hashed = new ManualResetEventSlim();
        restart.BeforeHashCommit = () => { hashed.Set(); if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); };
        var job = restart.BackfillPixelHashesAsync(entries, () => false, default);
        try
        {
            Check(hashed.Wait(TimeSpan.FromSeconds(10)), "worker reached commit boundary");
            await restart.UpdateAsync(ids[2], e => e with { Note = "edited" }).WaitAsync(TimeSpan.FromSeconds(5));
            await restart.UpdateAsync(ids[3], e => e with { DeletedAt = DateTimeOffset.Now });
            await restart.PurgeAsync(ids[3]);
            File.WriteAllBytes(restart.Original(ids[4]), [1,2,3]);
            var newer = JsonNode.Parse(File.ReadAllBytes(Meta(ids[5])))!;
            newer["Revision"] = 20;
            File.WriteAllText(Meta(ids[5]) + ".bak", newer.ToJsonString());
        }
        finally { resume.Set(); }
        await job;
        var final = new LibraryStore(path);
        final.Load();
        Check(final.Find(ids[2]) is { Note: "edited", Revision: 6 } latest && latest.PixelHash == images[2].PixelHash,
            "concurrent edit wins and includes verified hash");
        Check(!Directory.Exists(Path.Combine(path, ids[3])), "migration never recreates purged data");
        Check(final.Find(ids[4])?.PixelHash == null && final.Find(ids[5])?.PixelHash == null &&
            JsonNode.Parse(File.ReadAllBytes(Meta(ids[5]) + ".bak"))!["Revision"]!.GetValue<int>() == 20,
            "damaged original and conflicting backup are left alone");
        Check(final.Find(ids[7])?.PixelHash == images[7].PixelHash && restart.Verified == 4,
            "resumed pass skips indexed images and continues after failures");

        var late = ImageCodec.Encode(Frame(99));
        var regular = Pixels(Frame(0));
        using var stream = new MemoryStream(late.Png);
        byte[]? buffer = null;
        byte[] expected = new byte[regular.Length * 4];
        Buffer.BlockCopy(regular, 0, expected, 0, expected.Length);
        Check(ImageCodec.ReadStoredPixels(stream, expected, ref buffer, out var mismatch, default) == null &&
            mismatch?.Offset == expected.Length - 4, "last pixel difference found after equal leading blocks");
    }
}
