using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReferencePocket;

internal readonly record struct StoreResult(ReferenceEntry Entry, bool Added, bool Repaired = false, bool MetadataReset = false)
{
    public void Deconstruct(out ReferenceEntry entry, out bool added) => (entry, added) = (Entry, Added);
}

internal sealed partial class LibraryStore
{
    private static bool MatchesOriginal(Stream stream, string id) =>
        Convert.ToHexString(SHA256.HashData(stream)).Equals(id, StringComparison.OrdinalIgnoreCase);

    // Caller holds _writes. Only a normalized PNG with this directory's exact SHA-256 gets here.
    private StoreResult RepairOrReuse(ReferenceEntry incoming, byte[] png, byte[] thumbnail)
    {
        var id = incoming.Id;
        CheckDirectory(Path.Combine(Root, id));
        var cached = Find(id);
        bool metadataLost = false, restored = false;
        ReferenceEntry entry;
        try { entry = ReadOrRestore(id, out restored).Entry; }
        catch (Exception ex) when (ex is FileNotFoundException or JsonException)
        {
            metadataLost = true;
            entry = cached ?? incoming;
        }

        bool originalLost;
        try
        {
            CheckFile(Original(id));
            using var input = File.OpenRead(Original(id));
            originalLost = !MatchesOriginal(input, id);
        }
        catch (FileNotFoundException) { originalLost = true; }

        if (originalLost)
        {
            WriteReplacement(id, Original(id), png, preserve: true);
            // A difference sampled from the damaged file no longer describes this entry.
            _differences.TryRemove(id, out _);
        }
        if (metadataLost)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions);
            WriteReplacement(id, Metadata(id), bytes, preserve: true);
            WriteReplacement(id, Backup(id), bytes, preserve: true);
        }

        // A healthy file found before the startup scan finishes is a duplicate.
        bool repaired = originalLost || metadataLost || restored || (cached == null && !IsLoading);
        if (entry.PixelHash != incoming.PixelHash && incoming.PixelHash != null)
            _verifiedPixels[id] = incoming.PixelHash;
        _entries[id] = entry;
        _unreadable.Remove(id);
        if (repaired || !ImageCodec.HasReadablePreview(Thumbnail(id)))
            TryWritePreview(id, thumbnail);
        return new(entry, false, repaired, metadataLost && cached == null);
    }

    // Damaged user data is retained outside the entry. Previews are disposable.
    private void WriteReplacement(string id, string path, byte[] bytes, bool preserve)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (path == Thumbnail(id)) File.WriteAllBytes(temporary, bytes);
            else WriteDurable(temporary, bytes);
            if (!File.Exists(path))
            {
                File.Move(temporary, path);
                return;
            }
            CheckFile(path);
            if (!preserve)
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            var recovery = Directory.CreateDirectory(Path.Combine(Root, ".recovery")).FullName;
            CheckDirectory(recovery);
            var backup = Path.Combine(recovery, $"{id}-{Guid.NewGuid():N}-{Path.GetFileName(path)}");
            File.Replace(temporary, path, backup);
        }
        finally { File.Delete(temporary); }
    }

    private void TryWritePreview(string id, byte[] bytes)
    {
        try { WriteReplacement(id, Thumbnail(id), bytes, preserve: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal void CacheRecoveredPreview(string id, byte[] bytes)
    {
        // A thumbnail read may race a purge or an import. Never recreate a removed directory.
        if (!_writes.Wait(0)) return;
        try
        {
            if (Find(id) == null) return;
            CheckDirectory(Path.Combine(Root, id));
            TryWritePreview(id, bytes);
        }
        finally { _writes.Release(); }
    }
}
