using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ReferencePocket;

internal sealed partial class LibraryStore
{
    private string Backup(string id) => Metadata(id) + ".bak";
    private int _restored;
    internal int RestoredCount => Volatile.Read(ref _restored);
    internal event Action? BackupFailed;

    private static void WriteDurable(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }

    partial void ReadingMetadata();

    private (ReferenceEntry Entry, byte[] Bytes) ReadDocument(string id, string path)
    {
        ReadingMetadata();
        CheckFile(path);
        var bytes = File.ReadAllBytes(path);
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true));
            return (ParseMetadata(id, reader.ReadToEnd()), bytes);
        }
        catch (DecoderFallbackException ex) { throw new JsonException("Повреждён текст описания.", ex); }
    }

    // Only missing or invalid data warrants a repair. Sharing violations and access
    // errors must never cause a rollback. Caller holds _writes and rechecks the primary.
    private (ReferenceEntry Entry, byte[] Bytes) ReadOrRestore(string id, out bool restored)
    {
        restored = false;
        try { return ReadDocument(id, Metadata(id)); }
        catch (Exception error) when (error is FileNotFoundException or JsonException)
        {
            (ReferenceEntry Entry, byte[] Bytes) copy;
            try { copy = ReadDocument(id, Backup(id)); }
            catch (Exception ex) when (ex is FileNotFoundException or JsonException)
            {
                if (error is JsonException || ex is JsonException)
                    throw new JsonException("Нет исправного описания кадра.", error);
                throw;
            }

            // A live edit can be newer than a mirror interrupted by a crash.
            if (Find(id) is { } current && current.Revision > copy.Entry.Revision)
                copy = (current, JsonSerializer.SerializeToUtf8Bytes(current, JsonOptions));
            WriteReplacement(id, Metadata(id), copy.Bytes, preserve: true);
            restored = true;
            Interlocked.Increment(ref _restored);
            return copy;
        }
    }

    // Test assemblies implement this partial method to stop a writer at exact boundaries.
    partial void MetadataCheckpoint(string step);

    private void SaveMetadata(ReferenceEntry entry, byte[]? bytes = null)
    {
        var id = entry.Id;
        var path = Metadata(id);
        var backup = Backup(id);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        var mirror = $"{backup}.{Guid.NewGuid():N}.tmp";
        bytes ??= JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions);
        try
        {
            // Reserve both files before committing, so a full disk leaves the old pair intact.
            WriteDurable(temporary, bytes);
            WriteDurable(mirror, bytes);
            MetadataCheckpoint("staged");
            File.Move(temporary, path, overwrite: true);
            MetadataCheckpoint("published");
            // The primary is committed. A subsequent backup failure cannot undo that edit.
            try
            {
                if (File.Exists(backup)) CheckFile(backup);
                File.Move(mirror, backup, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppErrors.Record(ex);
                BackupFailed?.Invoke();
            }
        }
        finally
        {
            File.Delete(temporary);
            File.Delete(mirror);
        }
    }

    // Backfill older collections and resync interrupted commits after publishing
    // the gallery. Never use a stale snapshot to replace a more recent edit.
    internal Task<int> EnsureBackupsAsync(ReferenceEntry[] entries, CancellationToken stop) => Task.Run(async () =>
    {
        int failed = 0;
        foreach (var entry in entries)
        {
            stop.ThrowIfCancellationRequested();
            var id = entry.Id;
            await _writes.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                if (Find(id) == null) continue;
                CheckDirectory(Path.Combine(Root, id));
                var path = Metadata(id);
                var backup = Backup(id);
                CheckFile(path);
                bool exists = File.Exists(backup);
                if (exists)
                {
                    CheckFile(backup);
                    if (File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(backup))) continue;
                }
                var document = ReadDocument(id, path);
                bool preserve = false;
                if (exists)
                {
                    try
                    {
                        var previous = ReadDocument(id, backup);
                        if (previous.Entry.Revision > document.Entry.Revision) { failed++; continue; }
                        // Equal revisions with different bytes could be a manual edit or
                        // silent corruption. Retain the alternate version for inspection.
                        preserve = previous.Entry.Revision == document.Entry.Revision;
                    }
                    catch (JsonException) { preserve = true; }
                }
                WriteReplacement(id, backup, document.Bytes, preserve);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { AppErrors.Record(ex); failed++; }
            finally { _writes.Release(); }
        }
        return failed;
    }, stop);
}
