using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ReferencePocket;

internal sealed record ExportReport(int Saved, int Unavailable, int Damaged, IReadOnlyList<(string Id, string Reason)> Issues)
{
    internal string? SavedPath { get; init; }
    internal bool Complete => Issues.Count == 0;
    internal string Counts => $"Исправных кадров · {Saved}    Недоступно · {Unavailable}    Повреждено · {Damaged}";
}

internal sealed class IncompleteExportException(ExportReport report) : IOException(report.Counts)
{
    internal ExportReport Report { get; } = report;
}

internal sealed partial class LibraryStore
{
    // Always acquire this before _writes. Only permanent deletion and another
    // archive wait for the full copy. Ordinary edits never take this gate.
    private readonly SemaphoreSlim _archive = new(1, 1);
    partial void ExportCheckpoint();

    internal async Task<ExportReport> ExportAsync(string destination, Func<ExportReport, bool>? confirmPartial = null)
    {
        if (IsLoading) throw new IOException("Дождись загрузки коллекции.");
        destination = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выбери файл с расширением .zip.");
        var folder = Path.GetDirectoryName(destination)!;
        var temporary = Path.Combine(folder, $".pocket-{Guid.NewGuid():N}.zip");
        bool created = false;
        try
        {
            ExportReport report;
            await _archive.WaitAsync();
            try
            {
                report = await Task.Run(async () =>
                {
                    var records = await ExportSnapshotAsync().ConfigureAwait(false);
                    using var archive = ZipFile.Open(temporary, ZipArchiveMode.Create);
                    created = true;
                    return await WriteArchiveAsync(archive, records).ConfigureAwait(false);
                });
            }
            finally { _archive.Release(); }

            // Do not hold the collection lock while the user decides.
            if (!report.Complete)
            {
                if (confirmPartial == null) throw new IncompleteExportException(report);
                if (!confirmPartial(report) || report.Saved == 0) return report;
                destination = Path.Combine(folder,
                    $"{Path.GetFileNameWithoutExtension(destination)}-partial-{DateTime.Now:yyyyMMdd-HHmmss-fff}.zip");
            }
            if (report.Saved == 0) return report;
            File.Move(temporary, destination, overwrite: report.Complete);
            created = false;
            return report with { SavedPath = destination };
        }
        finally { if (created) File.Delete(temporary); }
    }

    private async Task<Dictionary<string, ReferenceEntry?>> ExportSnapshotAsync()
    {
        // Include unknown/damaged directories, but never block captures on directory IO.
        var records = new Dictionary<string, ReferenceEntry?>(StringComparer.Ordinal);
        foreach (var id in EntryIds(CancellationToken.None)) records[id] = null;
        await _writes.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var id in _unreadable) records[id] = null;
            foreach (var pair in _entries) records[pair.Key] = pair.Value;
        }
        finally { _writes.Release(); }
        return records;
    }

    private async Task<ExportReport> WriteArchiveAsync(ZipArchive archive, Dictionary<string, ReferenceEntry?> records)
    {
        ExportCheckpoint();
        int saved = 0, unavailable = 0, damaged = 0;
        var issues = new List<(string Id, string Reason)>();
        foreach (var (id, snapshot) in records)
        {
            if (snapshot?.DeletedAt != null) continue;
            FileStream? original = null;
            try
            {
                byte[] json;
                // Only source failures are recoverable. Any failed ZIP write aborts the export.
                try
                {
                    // Repair and read just one document under the writer lock.
                    // Always verify disk data, including after a concurrent edit.
                    await _writes.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        CheckDirectory(Path.Combine(Root, id));
                        var document = ReadOrRestore(id, out _);
                        if (snapshot != null && Find(id)?.Revision != snapshot.Revision)
                            json = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
                        else
                        {
                            if (document.Entry.DeletedAt.HasValue)
                            {
                                if (snapshot == null) continue;
                                throw new JsonException();
                            }
                            json = document.Bytes;
                        }
                    }
                    finally { _writes.Release(); }
                    CheckFile(Original(id));
                    original = File.OpenRead(Original(id));
                    if (!MatchesOriginal(original, id))
                    {
                        damaged++;
                        issues.Add((id, "повреждён оригинал"));
                        continue;
                    }
                    original.Position = 0;
                }
                catch (JsonException)
                {
                    damaged++;
                    issues.Add((id, "повреждены сведения о кадре"));
                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unavailable++;
                    issues.Add((id, "файл отсутствует или недоступен"));
                    continue;
                }

                // Reuse the verified handle so the file cannot be swapped between check and copy.
                using (var output = archive.CreateEntry($"{id}/image.png", CompressionLevel.NoCompression).Open())
                    original.CopyTo(output);
                using (var output = archive.CreateEntry($"{id}/reference.json", CompressionLevel.NoCompression).Open())
                    output.Write(json);
                var preview = Thumbnail(id);
                if (ImageCodec.HasReadablePreview(preview))
                    archive.CreateEntryFromFile(preview, $"{id}/preview.png", CompressionLevel.NoCompression);
                saved++;
            }
            finally { original?.Dispose(); }
        }

        var report = new ExportReport(saved, unavailable, damaged, issues);
        if (!report.Complete)
        {
            using var log = new StreamWriter(archive.CreateEntry("incomplete.txt").Open(), Encoding.UTF8);
            log.WriteLine("Неполная резервная копия");
            log.WriteLine(report.Counts);
            foreach (var issue in issues) log.WriteLine($"{issue.Id} — {issue.Reason}");
        }
        return report;
    }
}
