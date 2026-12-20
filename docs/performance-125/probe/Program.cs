using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
var type = assembly.GetType("ReferencePocket.LibraryStore", true);
var root = Directory.CreateDirectory("work/phase125/bench-" + Guid.NewGuid().ToString("N")).FullName;
var library = Directory.CreateDirectory(Path.Combine(root, "store")).FullName;
var rng = new Random(123);
BitmapSource Frame()
{
    var pixels = new byte[128 * 80 * 4];
    rng.NextBytes(pixels);
    var source = BitmapSource.Create(128,80,96,96,PixelFormats.Bgra32,null,pixels,128*4);
    source.Freeze();
    return source;
}
for(int i=0; i<384; i++)
{
    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(Frame()));
    using var stream = new MemoryStream();
    encoder.Save(stream);
    var png = stream.ToArray();
    var id = Convert.ToHexStringLower(SHA256.HashData(png));
    var dir = Directory.CreateDirectory(Path.Combine(library,id)).FullName;
    File.WriteAllBytes(Path.Combine(dir,"image.png"),png);
    File.WriteAllBytes(Path.Combine(dir,"preview.png"),png);
    File.WriteAllBytes(Path.Combine(dir,"reference.json"),JsonSerializer.SerializeToUtf8Bytes(new {
        Id=id, SavedAt=DateTimeOffset.UnixEpoch, Width=128, Height=80 }));
}
var store = Activator.CreateInstance(type,library);
type.GetMethod("Load").Invoke(store,null);
Task Paste(BitmapSource frame) => (Task)type.GetMethod("AddAsync").Invoke(store,[frame,DateTimeOffset.UtcNow]);
Task Export(string dest) => (Task)type.GetMethod("ExportAsync",BindingFlags.Instance | BindingFlags.NonPublic).Invoke(store,[dest,null]);
await Paste(Frame());
var zip = Path.Combine(root,"report.zip");
await Export(zip);
for(int i=0;i<3;i++)
{
    var incoming = Frame();
    var watch = Stopwatch.StartNew();
    var writing = Export(zip);
    while (!writing.IsCompleted && !Directory.EnumerateFiles(root,".pocket-*.zip").Any(f=>new FileInfo(f).Length > 262144)) await Task.Delay(1);
    if(writing.IsCompleted) throw new Exception("Missed export");
    long begin = watch.ElapsedMilliseconds;
    await Paste(incoming);
    long elapsed = watch.ElapsedMilliseconds - begin;
    bool pending = !writing.IsCompleted;
    await writing;
    Console.WriteLine($"sample={i+1} paste_ms={elapsed} export_still_running={pending} zip_ms={watch.ElapsedMilliseconds} zip_bytes={new FileInfo(zip).Length}");
}
