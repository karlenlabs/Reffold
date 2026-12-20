using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Concurrent;

var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
var type = assembly.GetType("ReferencePocket.LibraryStore", true);
var root = Directory.CreateDirectory(Path.Combine("work/phase1211", "trial-" + Guid.NewGuid().ToString("N"))).FullName;
var library = Directory.CreateDirectory(Path.Combine(root, "store")).FullName;
const int w=2560,h=1440;
BitmapSource Frame(int seed)
{
    var pixels = new int[w*h];
    Array.Fill(pixels,unchecked((int)0xff292c38));
    var rng=new Random(seed);
    for(int y=40;y<h-16;y+=28)
        Array.Fill(pixels,unchecked((int)0xff000000)|rng.Next(0xffffff),y*w+64,rng.Next(90,w-128));
    for(int y=90;y<390;y++)
        Array.Fill(pixels,unchecked((int)0xff000000)|(seed+1)*5555,y*w+128,512);
    var source=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
    source.Freeze();
    return source;
}
object Open(string folder)
{
    var store=Activator.CreateInstance(type,folder);
    type.GetMethod("Load").Invoke(store,null);
    return store;
}
ConcurrentDictionary<string,string> Cache(object store) => (ConcurrentDictionary<string,string>)type.GetField("_verifiedPixels",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(store);
async Task Measure(object store, int seed,string title)
{
    var image=Frame(seed);
    var sw=Stopwatch.StartNew();
    await (Task)type.GetMethod("AddAsync").Invoke(store,[image,DateTimeOffset.UtcNow]);
    sw.Stop();
    Console.WriteLine($"{title}: {sw.ElapsedMilliseconds} ms, verified={Cache(store).Count}");
}
Console.WriteLine(root);
await Measure(Open(Path.Combine(root,"warmup")),131,"empty warmup");
var encode = assembly.GetType("ReferencePocket.ImageCodec", true).GetMethod("Encode");
for (int i = 0; i < 100; i++) {
    var (png,preview,_) = ((byte[],byte[],string))encode.Invoke(null,[Frame(i)]);
    var id = Convert.ToHexStringLower(SHA256.HashData(png));
    var dir=Directory.CreateDirectory(Path.Combine(library,id)).FullName;
    File.WriteAllBytes(Path.Combine(dir,"image.png"),png);
    File.WriteAllBytes(Path.Combine(dir,"preview.png"),preview);
    var json=JsonSerializer.SerializeToUtf8Bytes(new { Id=id, SavedAt=DateTimeOffset.UnixEpoch, Width=w, Height=h });
    File.WriteAllBytes(Path.Combine(dir,"reference.json"),json);
    File.WriteAllBytes(Path.Combine(dir,"reference.json.bak"),json);
}
Console.WriteLine("100 synthetic legacy images ready");
var first=Open(library);
await Measure(first,101,"new on legacy");
await Measure(first,102,"new next");
var second=Open(library);
await Measure(second,0,"exact PNG after reopening");
await Measure(second,103,"new after reopening");
var migrate = type.GetMethod("BackfillPixelHashesAsync",BindingFlags.Instance | BindingFlags.NonPublic);
if (migrate != null)
{
    var pending = type.GetMethod("Snapshot").Invoke(second, null);
    var watch = Stopwatch.StartNew();
    await (Task)migrate.Invoke(second,[pending, (Func<bool>)(() => false), CancellationToken.None]);
    var files = Directory.GetFiles(library, "reference.json", SearchOption.AllDirectories);
    if(files.Length != 103 || !files.All(f => File.ReadAllText(f).Contains("PixelHash") &&
        File.ReadAllBytes(f).SequenceEqual(File.ReadAllBytes(f + ".bak")))) throw new Exception("incomplete migration");
    Console.WriteLine($"migration with throttle: {watch.ElapsedMilliseconds} ms, 103 hash pairs");
    await Measure(Open(library),104,"first new after migration and restart");
}

