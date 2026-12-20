using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

internal sealed record ReferenceEntry
{
    public required string Id { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PixelHash { get; init; }
    public required DateTimeOffset SavedAt { get; init; }
    public DateTimeOffset? DeletedAt { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public long Revision { get; init; }
    public bool IsFavorite { get; init; }
    // Detected by analysis. The user's choice, if any, is kept separately.
    public string Category { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ManualCategory { get; init; }
    [JsonIgnore]
    public string EffectiveCategory => ManualCategory ?? Category;
    public string[] AutoTags { get; init; } = [];
    public string[]? ManualTags { get; init; }
    // User collections this frame belongs to. Null when none.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Collections { get; init; }
    public bool InCollection(string name) => Collections?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
    public string Text { get; init; } = "";
    public string Note { get; init; } = "";
    public string Source { get; init; } = "";
    public VisualProfile? Visual { get; init; }
    [JsonIgnore]
    public string Orientation => VisualProfile.Orientation(Width, Height);
    public AnalysisState Analysis { get; init; }
    // Older entries may need visual analysis before the idle hash pass.
    // Preserve unrecognized top-level fields on that write and on later edits.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }

    [JsonIgnore]
    public string[] Tags => ManualTags ?? AutoTags;

    [JsonIgnore]
    public string Title => EffectiveCategory.Length == 0 ? "Без категории" : EffectiveCategory;
}

internal enum AnalysisState { Pending, Ready, NoLanguage, Failed }

internal sealed partial class LibraryStore(string root)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly ConcurrentDictionary<string, ReferenceEntry> _entries = new(StringComparer.Ordinal);
    public string Root { get; } = root;
    private readonly HashSet<string> _unreadable = new(StringComparer.Ordinal);
    public int UnreadableCount => _unreadable.Count;
    internal bool IsLoading { get; private set; }

    public string Original(string id) => Path.Combine(Root, id, "image.png");
    public string Thumbnail(string id) => Path.Combine(Root, id, "preview.png");
    private string Metadata(string id) => Path.Combine(Root, id, "reference.json");

    private IEnumerable<string> EntryIds(CancellationToken cancellation)
    {
        Directory.CreateDirectory(Root);
        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            cancellation.ThrowIfCancellationRequested();
            var id = Path.GetFileName(directory);
            if (EntryId().IsMatch(id)) yield return id;
        }
    }

    private ReferenceEntry? ReadEntry(string id)
    {
        try
        {
            CheckDirectory(Path.Combine(Root, id));
            CheckFile(Original(id));
            try { return ReadDocument(id, Metadata(id)).Entry; }
            catch (Exception ex) when (ex is FileNotFoundException or JsonException)
            {
                // Normal parallel reads stay lock-free. Repair must not race a live edit.
                _writes.Wait();
                try
                {
                    CheckDirectory(Path.Combine(Root, id));
                    CheckFile(Original(id));
                    return ReadOrRestore(id, out _).Entry;
                }
                finally { _writes.Release(); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppErrors.Record(ex);
            return null;
        }
    }

    public IReadOnlyList<ReferenceEntry> Load()
    {
        _catalogReady = false;
        _scan = null;
        _verifiedPixels.Clear();
        _differences.Clear();
        _unreadable.Clear();
        _restored = 0;
        _entries.Clear();
        foreach (var id in EntryIds(CancellationToken.None))
        {
            if (ReadEntry(id) is { } entry) _entries[id] = entry;
            else _unreadable.Add(id);
        }
        _catalogReady = true;
        return Snapshot();
    }

    // Startup only. Keep disk reads out of the write lock so a paste or a drop
    // can commit immediately. The live record always wins over a stale disk read.
    internal async Task LoadInitialAsync(CancellationToken cancellation, Action<int> progress)
    {
        if (IsLoading || !_entries.IsEmpty) throw new InvalidOperationException();
        _catalogReady = false;
        var scan = CreateScan(cancellation);
        _scan = scan;
        IsLoading = true;
        try
        {
            await Task.Run(async () =>
            {
                var records = scan.Value;
                int scanned = 0;
                var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = 3 };
                Parallel.For(0, records.Length, options, i =>
                {
                    _ = records[i].Record.Value;
                    int count = Interlocked.Increment(ref scanned);
                    if (count % 256 == 0 || count == records.Length) progress(count);
                });

                await _writes.WaitAsync(cancellation).ConfigureAwait(false);
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    foreach (var (id, record) in records)
                    {
                        if (record.Value is { } entry) _entries.TryAdd(id, entry);
                        else if (!_entries.ContainsKey(id)) _unreadable.Add(id);
                    }
                    _catalogReady = true;
                }
                finally { _writes.Release(); }
            }, cancellation);
        }
        finally { _scan = null; IsLoading = false; }
    }

    public ReferenceEntry[] Snapshot() => _entries.Values.OrderByDescending(entry => entry.SavedAt).ToArray();

    public ReferenceEntry? Find(string id) => _entries.GetValueOrDefault(id);

    private static void CheckDirectory(string directory)
    {
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Ссылка вместо папки кадра.");
    }

    private static void CheckFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Ожидался файл кадра.");
    }

    private static ReferenceEntry ParseMetadata(string id, string json)
    {
        var entry = JsonSerializer.Deserialize<ReferenceEntry>(json, JsonOptions);
        if (entry?.Id != id) throw new JsonException("Идентификатор не совпадает с папкой кадра.");
        if (entry.Revision < 0 || entry.Width <= 0 || entry.Height <= 0 || entry.SavedAt == default ||
            entry.AutoTags?.Contains(null) == true || entry.ManualTags?.Contains(null) == true)
            throw new JsonException("Повреждены сведения о кадре.");
        return entry with
        {
            PixelHash = entry.PixelHash is { Length: 64 } hash && EntryId().IsMatch(hash) ? hash : null,
            Visual = entry.Visual is { Valid: true } ? entry.Visual : null,
            Category = entry.Category ?? "",
            ManualCategory = entry.ManualCategory?.Trim() is { Length: <= 40 } manual ? manual : null,
            Collections = entry.Collections?.Select(CleanCollectionName).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToArray() is { Length: > 0 } collections ? collections : null,
            AutoTags = entry.AutoTags ?? [],
            Text = entry.Text ?? "",
            Note = entry.Note ?? "",
            Source = entry.Source ?? ""
        };
    }

    public async Task<StoreResult> AddAsync(BitmapSource source, DateTimeOffset savedAt)
    {
        var (image, incoming, duplicate) = await Task.Run(() =>
        {
            var encoded = ImageCodec.Encode(source, out var pixels);
            var record = new ReferenceEntry
            {
                Id = Convert.ToHexStringLower(SHA256.HashData(encoded.Png)), PixelHash = encoded.PixelHash,
                SavedAt = savedAt, Width = source.PixelWidth, Height = source.PixelHeight
            };
            var match = Directory.Exists(Path.Combine(Root, record.Id)) ? null : FindPixelDuplicate(record, pixels);
            return (encoded, record, match);
        }).ConfigureAwait(false);
        var id = incoming.Id;
        await _writes.WaitAsync().ConfigureAwait(false);
        try
        {
            var entry = incoming;
            if (Directory.Exists(Path.Combine(Root, id)))
                return await Task.Run(() => RepairOrReuse(entry, image.Png, image.Thumbnail)).ConfigureAwait(false);
            if (duplicate != null && await Task.Run(() => ReusePixelDuplicate(duplicate, image.Thumbnail))
                    .ConfigureAwait(false) is { } existing) return existing;

            var cached = Find(id);
            if (cached != null) entry = cached;
            bool recovered = _unreadable.Contains(id) || cached != null;
            var temporary = Path.Combine(Root, $".capture-{Guid.NewGuid():N}");
            Directory.CreateDirectory(temporary);
            try
            {
                await Task.Run(() =>
                {
                    var json = JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions);
                    WriteDurable(Path.Combine(temporary, "image.png"), image.Png);
                    File.WriteAllBytes(Path.Combine(temporary, "preview.png"), image.Thumbnail);
                    WriteDurable(Path.Combine(temporary, "reference.json"), json);
                    WriteDurable(Path.Combine(temporary, "reference.json.bak"), json);
                    Directory.Move(temporary, Path.Combine(Root, id));
                }).ConfigureAwait(false);
            }
            finally
            {
                if (Directory.Exists(temporary))
                {
                    File.Delete(Path.Combine(temporary, "image.png"));
                    File.Delete(Path.Combine(temporary, "preview.png"));
                    File.Delete(Path.Combine(temporary, "reference.json"));
                    File.Delete(Path.Combine(temporary, "reference.json.bak"));
                    Directory.Delete(temporary);
                }
            }
            _entries[id] = entry;
            _unreadable.Remove(id);
            return new(entry, !recovered, recovered, recovered && cached == null);
        }
        finally { _writes.Release(); }
    }

    public async Task<ReferenceEntry> UpdateAsync(string id, Func<ReferenceEntry, ReferenceEntry> update)
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = Find(id) ?? throw new FileNotFoundException();
            var next = update(current) with
            {
                Revision = current.Revision + 1,
                PixelHash = _verifiedPixels.GetValueOrDefault(id) ?? current.PixelHash
            };
            if (next.Id != id || next.Revision < 0) throw new IOException("Некорректное изменение кадра.");
            await Task.Run(() =>
            {
                CheckDirectory(Path.Combine(Root, id));
                try { ReadDocument(id, Metadata(id)); }
                catch (Exception error) when (error is JsonException or FileNotFoundException)
                {
                    WriteReplacement(id, Metadata(id), JsonSerializer.SerializeToUtf8Bytes(current, JsonOptions), preserve: true);
                }
                SaveMetadata(next);
            }).ConfigureAwait(false);
            _entries[id] = next;
            return next;
        }
        finally { _writes.Release(); }
    }

    // Never delete recursively. An unexpected file or junction keeps the entry in the trash.
    public async Task PurgeAsync(string id)
    {
        await _archive.WaitAsync().ConfigureAwait(false);
        try { await PurgeEntryAsync(id).ConfigureAwait(false); }
        finally { _archive.Release(); }
    }

    private async Task PurgeEntryAsync(string id)
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Find(id)?.DeletedAt is null || !EntryId().IsMatch(id))
                throw new IOException("Кадр отсутствует в корзине.");
            var directory = Path.Combine(Root, id);
            CheckDirectory(directory);
            var leftovers = new List<string>();
            bool hasBackup = false;
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var name = Path.GetFileName(path);
                if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
                    throw new UnsafePurgeException(directory);
                if (name is "image.png" or "preview.png" or "reference.json") continue;
                if (name == "reference.json.bak") { hasBackup = true; continue; }
                if (!TemporaryFile().IsMatch(name)) throw new UnsafePurgeException(directory);
                leftovers.Add(path);
            }
            // Check the original and both metadata files before removing even the preview.
            // Keep the handles until deletion, so another reader cannot take an exclusive lock.
            using (var metadata = File.Open(Metadata(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var original = File.Open(Original(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var backup = hasBackup ? File.Open(Backup(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete) : null)
            {
                foreach (var temporary in leftovers) File.Delete(temporary);
                if (hasBackup) File.Delete(Backup(id));
                File.Delete(Thumbnail(id));
                File.Delete(Original(id));
                File.Delete(Metadata(id));
            }
            _entries.TryRemove(id, out _);
            _verifiedPixels.TryRemove(id, out _);
            _differences.TryRemove(id, out _);
            Directory.Delete(directory);
        }
        finally { _writes.Release(); }
    }

    [GeneratedRegex(@"^(?:reference\.json(?:\.bak)?|image\.png|preview\.png)\.[a-f0-9]{32}\.tmp\z", RegexOptions.CultureInvariant)]
    private static partial Regex TemporaryFile();

    [GeneratedRegex("^[a-f0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex EntryId();
}

internal sealed class UnsafePurgeException(string directory) : IOException("Проверь содержимое папки кадра.")
{
    internal string DirectoryPath { get; } = directory;
}

internal static partial class ReferenceSearch
{
    public static string Normalize(string value) => value.ToLowerInvariant().Replace('ё', 'е');

    public static string CountText(int count)
    {
        var word = (count % 100 is >= 11 and <= 14) ? "кадров" : (count % 10) switch
        {
            1 => "кадр", >= 2 and <= 4 => "кадра", _ => "кадров"
        };
        return count.ToString(CultureInfo.CurrentCulture) + " " + word;
    }

    [GeneratedRegex("[\\p{L}\\p{N}]+", RegexOptions.CultureInvariant)]
    internal static partial Regex Words();
}
