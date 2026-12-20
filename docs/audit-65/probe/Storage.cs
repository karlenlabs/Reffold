using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Cryptography;
using ReferencePocket;

internal static partial class Probe
{
    static async Task Storage(string path)
    {
        var root=Path.Combine(path,"test");
        var store=new LibraryStore(root);
        store.Load();
        for(int i=1;i<=8;i++) await store.AddAsync(Sample(i),DateTimeOffset.UtcNow);
        string Id(int i)=>Convert.ToHexString(SHA256.HashData(ImageCodec.Encode(Sample(i)).Png)).ToLowerInvariant();
        string Meta(int i)=>Path.Combine(root,Id(i),"reference.json");
        var archive=Path.Combine(path,"test.zip");
        await store.ExportAsync(archive);
        byte[] before=File.ReadAllBytes(archive);
        using (var locked=File.Open(Meta(1),FileMode.Open,FileAccess.Read,FileShare.None))
        {
            try { await store.ExportAsync(archive); throw new Exception("Export ignored lock"); }
            catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) {}
            Check(File.ReadAllBytes(archive).SequenceEqual(before) && Directory.GetFiles(path,".pocket-*.zip").Length==0,"Interrupted export leaves earlier backup intact");
            try { await store.UpdateAsync(Id(1),e=>e with{Note="blocked"}); throw new Exception("Edit ignored lock"); }
            catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) {}
        }
        Check(store.Find(Id(1))!.Note=="" && new LibraryStore(root).Load().Single(e=>e.Id==Id(1)).Note=="","Blocked edit left metadata intact");
        await Task.WhenAll(Enumerable.Range(1,24).Select(i=>store.UpdateAsync(Id(1),e=>e with{Note=e.Note+"x"})));
        Check(store.Find(Id(1))!.Note.Length==24,"Concurrent edits serialized");
        var copies=await Task.WhenAll(Enumerable.Range(1,12).Select(i=>store.AddAsync(Sample(50),DateTimeOffset.UtcNow)));
        Check(copies.Count(c=>c.Added)==1,"12 simultaneous captures stored once");
        await store.UpdateAsync(Id(50),e=>e with{DeletedAt=DateTimeOffset.UtcNow});
        File.WriteAllText(Path.Combine(root,Id(50),"unknown.txt"),"unexpected");
        try { await store.PurgeAsync(Id(50)); throw new Exception("Unexpected purge"); } catch(Exception ex) when (ex is IOException or UnauthorizedAccessException){}
        Check(File.Exists(store.Original(Id(50))) && store.Find(Id(50))!.DeletedAt.HasValue,"Unexpected file prevents permanent deletion");

        // Deliberately change only the test records created above.
        File.WriteAllText(Meta(2),"{");
        File.Move(store.Original(Id(3)),Path.Combine(path,"saved-3.png"));
        File.WriteAllText(store.Thumbnail(Id(4)),"broken");
        File.Move(store.Thumbnail(Id(5)),Path.Combine(path,"saved-5.png"));
        File.WriteAllText(store.Original(Id(6)),"broken");
        Directory.CreateDirectory(Path.Combine(root,".capture-unfinished"));
        File.WriteAllText(Meta(7)+".interrupted.tmp","{");
        var again=new LibraryStore(root);
        var loaded=again.Load();
        Console.WriteLine($"Restart: loaded={loaded.Count} unreadable={again.UnreadableCount} active={App.ActiveEntries(loaded).Length}");
        Check(again.Find(Id(2))==null && again.Find(Id(3))==null && again.Find(Id(7))!=null,"Invalid metadata and missing original isolated on restart");
        Check(ImageCodec.ReadPreview(again,again.Find(Id(5))!)!=null,"Missing preview falls back to original");
        Console.WriteLine($"Corrupt preview: readable={ImageCodec.ReadPreview(again,again.Find(Id(4))!)!=null} originalWidth={ImageCodec.Load(again.Original(Id(4))).PixelWidth}");
        foreach(int i in new[]{2,3,6})
        {
            string file=Path.Combine(path,$"reimport{i}.png");
            File.WriteAllBytes(file,ImageCodec.Encode(Sample(i)).Png);
            var result=await ImageImport.RunAsync(again,[file]);
            Console.WriteLine($"Reimport {i}: added={result.Added.Count}, duplicates={result.Duplicates}, failed={result.Failed} reason={result.Failures.FirstOrDefault()?.Reason}");
        }
        Console.WriteLine($"Corrupt original: previewReadable={ImageCodec.ReadPreview(again,again.Find(Id(6))!)!=null}, stillCorrupt={File.ReadAllText(again.Original(Id(6)))=="broken"}");
        string second=Path.Combine(path,"after.zip");
        await again.ExportAsync(second);
        using (var zip=ZipFile.OpenRead(second))
        {
            Console.WriteLine($"Export after restart: originals={zip.Entries.Count(f=>f.Name=="image.png")}, validOriginal2Included={zip.GetEntry(Id(2)+"/image.png")!=null}, corruptBytes6={zip.GetEntry(Id(6)+"/image.png")?.Length}");
            int intact=0;
            for(int i=1;i<=8;i++)
            {
                var member=zip.GetEntry(Id(i)+"/image.png");
                if(member==null) continue;
                using var input=member.Open();
                if(Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant()==Id(i)) intact++;
            }
            Console.WriteLine($"Original hashes after simulated damage: {intact}/8");
        }
        var restore=Path.Combine(path,"restored");
        ZipFile.ExtractToDirectory(archive,restore);
        var clean=new LibraryStore(restore);
        Check(clean.Load().Count==8 && Enumerable.Range(1,8).All(i=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(clean.Original(Id(i))))).ToLowerInvariant()==Id(i)), "Clean backup restored all 8 original hashes");
        await again.UpdateAsync(Id(7),e=>e with{DeletedAt=DateTimeOffset.UtcNow});
        try{await again.PurgeAsync(Id(7));Console.WriteLine("Orphan temp: purge succeeded");}
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException){Console.WriteLine("Orphan temp: purge blocked, restorable="+File.Exists(again.Original(Id(7))));}
    }
}
