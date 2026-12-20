using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ReferencePocket;

namespace ReferencePocket
{
    internal sealed partial class LibraryStore
    {
        internal Action? ArchiveOpened { get; set; }
        partial void ExportCheckpoint() => ArchiveOpened?.Invoke();
    }
}

internal static partial class LibraryIntegrity
{
    private static async Task ExportConcurrency()
    {
        var path = Directory.CreateDirectory(Path.Combine("work", "zip-" + Guid.NewGuid().ToString("N"))).FullName;
        var store = new LibraryStore(Path.Combine(path, "library"));
        store.Load();
        var now = DateTimeOffset.UtcNow;
        var first = (await store.AddAsync(Image(11), now)).Entry.Id;
        var second = (await store.AddAsync(Image(12), now)).Entry.Id;
        await store.UpdateAsync(first, e => e with { Note = "before" });
        await store.UpdateAsync(second, e => e with { DeletedAt = now });
        var destination = Path.Combine(path, "snapshot.zip");
        using var paused = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        store.ArchiveOpened = () =>
        {
            paused.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("export stalled");
        };
        var export = store.ExportAsync(destination);
        Task purge;
        var timeout = TimeSpan.FromSeconds(5);
        try
        {
            Check(paused.Wait(timeout), "archive created with snapshot");
            await store.UpdateAsync(first, e => e with { Note = "after", DeletedAt = now }).WaitAsync(timeout);
            await store.UpdateAsync(second, e => e with { DeletedAt = null }).WaitAsync(timeout);
            purge = store.PurgeAsync(first);
            Check(!purge.IsCompleted && File.Exists(store.Original(first)), "purge waits without removing the original");
            var pasted = await store.AddAsync(Image(13), now).WaitAsync(timeout);
            Check(pasted.Added && !export.IsCompleted && File.Exists(store.Original(pasted.Entry.Id)),
                "paste commits while export and purge are pending");
            var imported = await ImageImport.RunAsync(store, [], Image(14)).WaitAsync(timeout);
            Check(imported.Added.Count == 1 && !export.IsCompleted, "drop completes before export resumes");
            Check((await store.AddAsync(Image(12), now).WaitAsync(timeout)).Entry.DeletedAt == null,
                "duplicate sees latest trash state during export");
        }
        finally { resume.Set(); }
        var report = await export.WaitAsync(timeout);
        await purge.WaitAsync(timeout);
        Check(report.Complete && report.Saved == 1 && store.Find(first) == null, "purge resumes after copy");
        var restored = Path.Combine(path, "restored");
        ZipFile.ExtractToDirectory(destination, restored);
        var saved = new LibraryStore(restored).Load().Single();
        Check(saved.Id == first && saved.Note == "before" && saved.DeletedAt == null && saved.Revision == 1,
            "ZIP preserves initial membership, revision, note and trash state");
        Check(Matches(Path.Combine(restored, first, "image.png"), first), "snapshot PNG intact after concurrent purge");
        store.ArchiveOpened = () => throw new IOException("simulated write failure");
        var old = File.ReadAllBytes(destination);
        try { await store.ExportAsync(destination); throw new Exception("injected failure ignored"); }
        catch (IOException) { }
        Check(old.SequenceEqual(File.ReadAllBytes(destination)) && !Directory.EnumerateFiles(path, ".pocket-*.zip").Any(),
            "export failure preserves previous archive and removes temporary file");
        await store.UpdateAsync(second, e => e with { DeletedAt = now }).WaitAsync(timeout);
        await store.PurgeAsync(second).WaitAsync(timeout);
        store.ArchiveOpened = null;
        Check((await store.ExportAsync(destination).WaitAsync(timeout)).Saved == 2, "failed export releases both gates");
    }
}
