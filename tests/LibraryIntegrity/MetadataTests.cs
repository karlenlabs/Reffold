using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ReferencePocket;

namespace ReferencePocket
{
    internal sealed partial class LibraryStore
    {
        internal string? InterruptAt { get; set; }
        partial void MetadataCheckpoint(string step)
        {
            if (InterruptAt != step) return;
            File.WriteAllText(Path.Combine(Root, "checkpoint"), step);
            Process.GetCurrentProcess().Kill();
            Thread.Sleep(Timeout.Infinite);
        }
    }
}

internal static partial class LibraryIntegrity
{
    private static async Task InterruptWrite(string root, string step)
    {
        var client = new LibraryStore(root) { InterruptAt = step };
        var id = client.Load().Single().Id;
        await client.UpdateAsync(id, e => e with { Note = "after", DeletedAt = DateTimeOffset.UtcNow });
    }

    private static async Task CrashTest(string path, string step)
    {
        var root = Path.Combine(path, step);
        var store = new LibraryStore(root);
        store.Load();
        var id = (await store.AddAsync(Image(42), DateTimeOffset.UtcNow)).Entry.Id;
        await store.UpdateAsync(id, e => e with { Note = "before" });
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var arg in new[] { "--interrupt", root, step }) start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!;
        if (!child.WaitForExit(20000))
        {
            child.Kill();
            throw new TimeoutException(step);
        }
        Check(child.ExitCode != 0 && File.ReadAllText(Path.Combine(root, "checkpoint")) == step, $"writer stopped at {step}");
        var restart = new LibraryStore(root);
        await restart.LoadInitialAsync(CancellationToken.None, _ => { });
        var record = restart.Snapshot().Single();
        bool committed = step == "published";
        Check(record.Note == (committed ? "after" : "before") && record.Revision == (committed ? 2 : 1)
            && record.DeletedAt.HasValue == committed && Matches(restart.Original(id), id), $"complete record after {step} interruption");
        var metadata = Path.Combine(root, id, "reference.json");
        Check(await restart.EnsureBackupsAsync([record], CancellationToken.None) == 0 &&
            File.ReadAllBytes(metadata).SequenceEqual(File.ReadAllBytes(metadata + ".bak")), $"mirror synchronized after {step}");
        if (!committed) await restart.UpdateAsync(id, e => e with { DeletedAt = DateTimeOffset.UtcNow });
        await restart.PurgeAsync(id);
        Check(!Directory.Exists(Path.Combine(root, id)), $"purge recognizes interrupted {step} files");
    }

    private static async Task MetadataTests()
    {
        var path = Directory.CreateDirectory(Path.Combine("work", "metadata-" + Guid.NewGuid().ToString("N"))).FullName;
        var root = Path.Combine(path, "library");
        var store = new LibraryStore(root);
        store.Load();
        var date = DateTimeOffset.UtcNow;
        var id = (await store.AddAsync(Image(40), date)).Entry.Id;
        var main = Path.Combine(root, id, "reference.json");
        var backup = main + ".bak";
        var recovery = Path.Combine(root, ".recovery");
        bool Equal() => File.ReadAllBytes(main).SequenceEqual(File.ReadAllBytes(backup));
        Check(Equal(), "capture publishes an identical backup");
        await store.UpdateAsync(id, e => e with
        {
            Note = "сохранить 🎵", Text = "OCR", ManualTags = ["тег"], IsFavorite = true,
            Source = "https://example.org", DeletedAt = date
        });
        var valid = File.ReadAllBytes(main);
        Check(Equal(), "mirror contains the latest confirmed edit");
        File.WriteAllBytes(main, []);
        var cold = new LibraryStore(root);
        await cold.LoadInitialAsync(CancellationToken.None, _ => { });
        Check(cold.UnreadableCount == 0 && cold.RestoredCount == 1 && cold.Find(id) is
            { Note: "сохранить 🎵", Text: "OCR", ManualTags: ["тег"], IsFavorite: true, Source: "https://example.org", Revision: 1 } entry &&
            entry.DeletedAt == date && entry.SavedAt == date && Equal(), "startup restores empty JSON including trash, favorite, tags, note and dates");
        Check(new FileInfo(Directory.GetFiles(recovery).Single()).Length == 0, "empty damaged file quarantined");
        Check((await cold.ExportAsync(Path.Combine(path, "trash.zip"))).Saved == 0, "restored trash excluded from ZIP");
        File.Delete(main);
        Check(cold.Load().Count == 1 && Equal() && cold.RestoredCount == 1, "missing primary restored");
        var other = (await cold.AddAsync(Image(41), date)).Entry.Id;
        var foreign = File.ReadAllBytes(Path.Combine(root, other, "reference.json"));
        File.WriteAllBytes(main, foreign);
        Check(cold.Load().Count == 2 && Equal() && File.ReadAllBytes(main).SequenceEqual(valid) &&
            Directory.GetFiles(recovery).Any(f => File.ReadAllBytes(f).SequenceEqual(foreign)), "wrong primary ID quarantined byte for byte");
        File.WriteAllText(main, "{");
        File.WriteAllBytes(backup, foreign);
        Check(cold.Load().Count == 1 && cold.UnreadableCount == 1 && File.ReadAllText(main) == "{" &&
            File.ReadAllBytes(backup).SequenceEqual(foreign), "wrong backup ID refused without rewriting files");
        File.WriteAllText(backup, "[]");
        Check(cold.Load().Count == 1 && cold.UnreadableCount == 1 && File.ReadAllText(backup) == "[]",
            "two corrupt documents remain untouched on load");
        File.WriteAllBytes(backup, valid);
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(cold.Load().Count == 1 && cold.UnreadableCount == 1, "locked primary never treated as corruption");
        Check(File.ReadAllText(main) == "{", "no replacement during lock");
        var duplicate = await cold.AddAsync(Image(40), date.AddDays(1));
        Check(duplicate.Repaired && !duplicate.MetadataReset && duplicate.Entry.DeletedAt == date && Equal(),
            "duplicate repairs from backup with no cached record");
        using (File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { await cold.PurgeAsync(id); throw new Exception("locked backup deleted"); }
            catch (IOException) { }
            Check(File.Exists(main) && File.Exists(cold.Thumbnail(id)) && Matches(cold.Original(id), id), "locked backup stops purge before deletion");
        }
        await cold.UpdateAsync(id, e => e with { DeletedAt = null });
        File.WriteAllText(main, "{");
        var archive = Path.Combine(path, "clean.zip");
        var result = await cold.ExportAsync(archive);
        using (var zip = ZipFile.OpenRead(archive))
        {
            using var stream = zip.GetEntry(id + "/reference.json")!.Open();
            using var json = new MemoryStream();
            stream.CopyTo(json);
            Check(result.Complete && result.Saved == 2 && Equal() && json.ToArray().SequenceEqual(File.ReadAllBytes(backup))
                && zip.Entries.All(e => !e.Name.EndsWith(".bak")), "ZIP restores and exports only verified primary metadata");
        }
        File.Delete(backup);
        var before = File.ReadAllBytes(main);
        Check(await cold.EnsureBackupsAsync(cold.Snapshot(), CancellationToken.None) == 0 && Equal() &&
            before.SequenceEqual(File.ReadAllBytes(main)), "legacy backfill leaves primary untouched");
        File.WriteAllText(backup, "bad");
        Check(await cold.EnsureBackupsAsync(cold.Snapshot(), CancellationToken.None) == 0 && Equal() &&
            Directory.GetFiles(recovery).Any(file => File.ReadAllText(file) == "bad"), "damaged backup retained before rebuilding");
        var alternate = System.Text.Json.Nodes.JsonNode.Parse(before)!;
        alternate["Note"] = "alternative";
        File.WriteAllText(backup, alternate.ToJsonString());
        Check(await cold.EnsureBackupsAsync(cold.Snapshot(), CancellationToken.None) == 0 && Equal() &&
            Directory.GetFiles(recovery).Any(file => File.ReadAllText(file) == alternate.ToJsonString()),
            "conflicting metadata at the same revision retained for inspection");
        alternate["Revision"] = 100;
        File.WriteAllText(backup, alternate.ToJsonString());
        Check(await cold.EnsureBackupsAsync(cold.Snapshot(), CancellationToken.None) == 1 &&
            File.ReadAllText(backup) == alternate.ToJsonString() && File.ReadAllBytes(main).SequenceEqual(before),
            "unexpected newer backup never silently overwritten during startup");
        File.WriteAllBytes(backup, before);
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { await cold.UpdateAsync(id, e => e with { Note = "lost" }); throw new Exception("locked write accepted"); }
            catch (IOException) { }
        }
        Check(Equal() && before.SequenceEqual(File.ReadAllBytes(main)) && cold.Find(id)!.Note == "сохранить 🎵",
            "failed update leaves memory and both files intact");
        int warnings = 0;
        cold.BackupFailed += () => warnings++;
        using (File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.None))
            await cold.UpdateAsync(id, e => e with { Note = "committed" });
        Check(warnings == 1 && cold.Find(id)!.Note == "committed" && cold.Load().Single(x => x.Id == id).Note == "committed" &&
            await cold.EnsureBackupsAsync(cold.Snapshot(), CancellationToken.None) == 0 && Equal(),
            "backup failure warns, retains committed edit and resyncs");
        var rev = cold.Find(id)!.Revision;
        await Task.WhenAll(Enumerable.Range(1, 12).Select(i => cold.UpdateAsync(id, e => e with { Note = i.ToString() })));
        Check(Equal() && cold.Load().Single(x => x.Id == id).Revision == rev + 12 &&
            !Directory.EnumerateFiles(Path.Combine(root,id), "*.tmp").Any(), "concurrent edits commit serially without temp files");
        await CrashTest(path, "staged");
        await CrashTest(path, "published");
    }
}
