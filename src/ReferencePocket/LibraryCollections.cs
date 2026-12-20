using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace ReferencePocket;

// Membership lives in each reference.json, next to the tags, so it survives the
// trash and ZIP export. collections.json only keeps the order and empty collections.
internal sealed partial class LibraryStore
{
    internal const int CollectionNameLimit = 40;
    private readonly object _collectionFile = new();
    private List<string>? _collectionOrder;
    private string CollectionsPath => Path.Combine(Root, "collections.json");

    internal static string? CleanCollectionName(string? name) =>
        name?.Trim() is { Length: > 0 and <= CollectionNameLimit } clean ? clean : null;

    internal IReadOnlyList<string> CollectionNames()
    {
        lock (_collectionFile)
        {
            var names = new List<string>(LoadCollectionOrder());
            foreach (var entry in _entries.Values)
                foreach (var name in entry.Collections ?? [])
                    if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
            return names;
        }
    }

    internal bool HasCollection(string name) => CollectionNames().Contains(name, StringComparer.OrdinalIgnoreCase);

    private List<string> LoadCollectionOrder()
    {
        if (_collectionOrder != null) return _collectionOrder;
        var list = new List<string>();
        try
        {
            if (File.Exists(CollectionsPath))
            {
                CheckFile(CollectionsPath);
                foreach (var raw in JsonSerializer.Deserialize<string?[]>(File.ReadAllBytes(CollectionsPath)) ?? [])
                    if (CleanCollectionName(raw) is { } name && !list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable list only loses order and empty collections; membership is per frame.
            AppErrors.Record(ex);
        }
        return _collectionOrder = list;
    }

    private void ChangeCollectionOrder(Func<List<string>, List<string>> change)
    {
        lock (_collectionFile)
        {
            var names = change(CollectionNames().ToList());
            var temporary = $"{CollectionsPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Root);
                WriteDurable(temporary, JsonSerializer.SerializeToUtf8Bytes(names, JsonOptions));
                File.Move(temporary, CollectionsPath, overwrite: true);
            }
            finally { File.Delete(temporary); }
            _collectionOrder = names;
        }
    }

    // Returns the stored spelling when a collection with that name already exists.
    internal Task<string> CreateCollectionAsync(string name) => Task.Run(() =>
    {
        var clean = CleanCollectionName(name) ?? throw new ArgumentException("Пустое название подборки.");
        var existing = CollectionNames().FirstOrDefault(n => string.Equals(n, clean, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;
        ChangeCollectionOrder(names => { names.Add(clean); return names; });
        return clean;
    });

    private static string[]? WithMembership(string[]? own, string name, bool member, string? replacement = null)
    {
        var list = (own ?? []).Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (member) list.Add(replacement ?? name);
        return list.Count == 0 ? null : list.ToArray();
    }

    // Adds or removes several frames. Returns how many changed; failures are recorded.
    internal async Task<int> SetMembershipAsync(IReadOnlyCollection<string> ids, string name, bool member)
    {
        int changed = 0;
        foreach (var id in ids)
        {
            if (Find(id) is not { } entry || entry.InCollection(name) == member) continue;
            try
            {
                await UpdateAsync(id, e => e with { Collections = WithMembership(e.Collections, name, member) }).ConfigureAwait(false);
                changed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppErrors.Record(ex); }
        }
        if (member) await Task.Run(() => ChangeCollectionOrder(names => names)).ConfigureAwait(false);
        return changed;
    }

    // Frames are updated first, so an interrupted rename never hides anyone's membership.
    internal async Task<int> RenameCollectionAsync(string name, string newName)
    {
        var clean = CleanCollectionName(newName) ?? throw new ArgumentException("Пустое название подборки.");
        int failed = 0;
        foreach (var entry in _entries.Values.Where(e => e.InCollection(name)).ToArray())
        {
            try
            {
                await UpdateAsync(entry.Id, e => e with { Collections = WithMembership(e.Collections, name, true, clean) })
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppErrors.Record(ex); failed++; }
        }
        await Task.Run(() => ChangeCollectionOrder(names => names
            .Select(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase) ? clean : n)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList())).ConfigureAwait(false);
        return failed;
    }

    // The frames stay in the collection; only the grouping is removed.
    internal async Task<int> DeleteCollectionAsync(string name)
    {
        int failed = 0;
        foreach (var entry in _entries.Values.Where(e => e.InCollection(name)).ToArray())
        {
            try
            {
                await UpdateAsync(entry.Id, e => e with { Collections = WithMembership(e.Collections, name, false) })
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppErrors.Record(ex); failed++; }
        }
        if (failed == 0)
            await Task.Run(() => ChangeCollectionOrder(names =>
                names.Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)).ToList())).ConfigureAwait(false);
        return failed;
    }
}
