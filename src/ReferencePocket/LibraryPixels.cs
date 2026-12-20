using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace ReferencePocket;

internal sealed partial class LibraryStore
{
    // A cached byte can only rule out a match. It must never establish one.
    private readonly ConcurrentDictionary<string, (int Offset, byte Value)> _differences = new();
    private readonly ConcurrentDictionary<string, string> _verifiedPixels = new();
    private readonly object _pixelDecode = new();
    private volatile bool _catalogReady;
    private volatile Lazy<(string Id, Lazy<ReferenceEntry?> Record)[]>? _scan;

    // Reading a record can be initiated by the loader or an early paste.
    // Share that work without publishing a partial gallery or waiting for the UI.
    private Lazy<(string Id, Lazy<ReferenceEntry?> Record)[]> CreateScan(CancellationToken stop) =>
        new(() => EntryIds(stop).Select(id => (id, new Lazy<ReferenceEntry?>(() => ReadEntry(id)))).ToArray());

    private IEnumerable<ReferenceEntry> PixelCandidates()
    {
        var scan = _scan;
        if (_catalogReady)
        {
            foreach (var item in _entries) yield return item.Value;
            yield break;
        }

        foreach (var (id, record) in (scan ?? CreateScan(CancellationToken.None)).Value)
            if ((Find(id) ?? record.Value) is { } entry) yield return entry;
    }

    private static bool PixelFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or FileFormatException
            or ExternalException or NotSupportedException or InvalidOperationException or ArgumentException or OverflowException;

    // No disk or decoder work on the dispatcher or under the collection write lock.
    private string? VerifyPixels(string id, byte[]? expected, ref byte[]? buffer, CancellationToken stop)
    {
        lock (_pixelDecode)
        {
            stop.ThrowIfCancellationRequested();
            if (_verifiedPixels.TryGetValue(id, out var cached)) return cached;
            if (expected != null && _differences.TryGetValue(id, out var sample) &&
                sample.Offset < expected.Length && expected[sample.Offset] != sample.Value) return null;

            CheckDirectory(Path.Combine(Root, id));
            var path = Original(id);
            CheckFile(path);
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            // Compare pixels before hashing the whole file. Unrelated frames usually differ
            // within the first rows, so they are rejected without reading the entire original.
            // Only a complete pixel match needs the integrity check that establishes identity.
            var hash = ImageCodec.ReadStoredPixels(input, expected, ref buffer, out var difference, stop);
            if (difference is { } mismatch) _differences[id] = mismatch;
            if (hash == null) return null;
            input.Position = 0;
            HashingOriginal();
            if (!MatchesOriginal(input, id)) return null;
            _verifiedPixels[id] = hash;
            _differences.TryRemove(id, out _);
            return hash;
        }
    }

    private string? FindPixelDuplicate(ReferenceEntry incoming, byte[] pixels)
    {
        string? trashed = null;
        byte[]? buffer = null;
        foreach (var entry in PixelCandidates())
        {
            if (entry.Width != incoming.Width || entry.Height != incoming.Height || entry.Id == incoming.Id) continue;
            if (!_verifiedPixels.TryGetValue(entry.Id, out var hash))
            {
                if (entry.PixelHash != null && entry.PixelHash != incoming.PixelHash) continue;
                if (_differences.TryGetValue(entry.Id, out var prior) &&
                    prior.Offset < pixels.Length && pixels[prior.Offset] != prior.Value) continue;
                try { hash = VerifyPixels(entry.Id, pixels, ref buffer, CancellationToken.None); }
                catch (Exception ex) when (PixelFailure(ex))
                {
                    AppErrors.Record(ex);
                    continue;
                }
            }
            if (hash != incoming.PixelHash) continue;
            if (!entry.DeletedAt.HasValue) return entry.Id;
            trashed ??= entry.Id;
        }
        return trashed;
    }

    partial void PixelCheckpoint();

    // Test assemblies count full-file integrity reads made by pixel verification.
    partial void HashingOriginal();

    // Called after the existing backup pass. Check WPF activity on the caller's
    // dispatcher, then do at most one original and one small commit off-thread.
    internal async Task BackfillPixelHashesAsync(ReferenceEntry[] entries, Func<bool> busy, CancellationToken stop)
    {
        byte[]? buffer = null;
        foreach (var item in entries)
        {
            stop.ThrowIfCancellationRequested();
            if (item.PixelHash != null || Find(item.Id) is not { PixelHash: null }) continue;
            while (busy()) await Task.Delay(1000, stop);
            try
            {
                await Task.Run(async () =>
                {
                    var hash = VerifyPixels(item.Id, null, ref buffer, stop);
                    if (hash == null) return;
                    PixelCheckpoint();
                    await _writes.WaitAsync(stop).ConfigureAwait(false);
                    try
                    {
                        stop.ThrowIfCancellationRequested();
                        PersistPixelHash(item.Id, hash);
                    }
                    finally { _writes.Release(); }
                }, stop);
            }
            catch (Exception ex) when (PixelFailure(ex) || ex is JsonException)
            {
                // A locked or damaged entry can be retried on a later launch.
                AppErrors.Record(ex);
            }
            await Task.Delay(35, stop);
        }
    }

    private void PersistPixelHash(string id, string hash)
    {
        // The user may have edited, deleted or restored the item during decode.
        // Never replace a newer or conflicting backup for an optional migration.
        if (Find(id) is not { PixelHash: null } current) return;
        CheckDirectory(Path.Combine(Root, id));
        CheckFile(Original(id));
        var (entry, bytes) = ReadDocument(id, Metadata(id));
        if (entry.PixelHash != null || entry.Revision != current.Revision) return;
        CheckFile(Backup(id));
        if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(Backup(id)))) return;

        // Preserve fields unknown to this release and the user's edit revision.
        using var reader = new StreamReader(new MemoryStream(bytes));
        var document = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
        document[nameof(ReferenceEntry.PixelHash)] = hash;
        var updated = current with { PixelHash = hash };
        SaveMetadata(updated, JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions));
        _entries[id] = updated;
    }

    // A concurrent edit or purge may have happened during decoding. Under the
    // write lock recheck identity and read the current metadata from disk.
    private StoreResult? ReusePixelDuplicate(string id, byte[] thumbnail)
    {
        if (!Directory.Exists(Path.Combine(Root, id))) return null;
        CheckDirectory(Path.Combine(Root, id));
        CheckFile(Original(id));
        using var input = File.OpenRead(Original(id));
        if (!MatchesOriginal(input, id)) return null;
        ReferenceEntry entry;
        bool restored;
        try { entry = ReadOrRestore(id, out restored).Entry; }
        catch (Exception ex) when (ex is FileNotFoundException or JsonException)
        {
            // Metadata may have become unreadable since the candidate scan.
            // Keep the broken record intact and let the incoming PNG be saved.
            AppErrors.Record(ex);
            return null;
        }
        _entries[id] = entry;
        _unreadable.Remove(id);
        if (!ImageCodec.HasReadablePreview(Thumbnail(id))) TryWritePreview(id, thumbnail);
        return new StoreResult(entry, false, restored);
    }
}
