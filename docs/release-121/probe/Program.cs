using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Run each build in a fresh process against a separate copy of the Load1000 fixture.
var type = Assembly.LoadFrom(Path.GetFullPath(args[0])).GetType("ReferencePocket.LibraryStore", true);
var root = Directory.CreateDirectory(Path.Combine("work", "compare-" + Guid.NewGuid().ToString("N")));
var destination = root.CreateSubdirectory("store");
int count = 0;
foreach (var entry in new DirectoryInfo(args[1]).GetDirectories())
{
    var document = JsonNode.Parse(File.ReadAllBytes(Path.Combine(entry.FullName, "reference.json"))).AsObject();
    if (!document.ContainsKey("Extension")) continue;
    if (document["Id"].GetValue<string>() != entry.Name) throw new InvalidDataException();
    var folder = destination.CreateSubdirectory(entry.Name);
    foreach (var name in new[] { "image.png", "preview.png" })
        File.Copy(Path.Combine(entry.FullName, name), Path.Combine(folder.FullName, name));
    if (args[2] == "legacy") document.Remove("PixelHash");
    else if (document["PixelHash"] == null) throw new InvalidDataException();
    foreach (var name in new[] { "reference.json", "reference.json.bak" })
        File.WriteAllText(Path.Combine(folder.FullName, name), document.ToJsonString());
    count++;
}
if (count != 1000) throw new InvalidDataException();
object Open(string path)
{
    var store = Activator.CreateInstance(type, path);
    type.GetMethod("Load").Invoke(store,null);
    return store;
}
async Task Add(object store, int seed, string label)
{
    const int w=2560,h=1440;
    var pixels = new int[w*h];
    Array.Fill(pixels,unchecked((int)0xff292c38));
    var rng=new Random(seed);
    for(int y=40;y<h-16;y+=28)
        Array.Fill(pixels,unchecked((int)0xff000000)|rng.Next(0xffffff),y*w+64,rng.Next(90,w-128));
    for(int y=90;y<390;y++)
        Array.Fill(pixels,unchecked((int)0xff000000)|(seed+1)*5555,y*w+128,512);
    var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
    image.Freeze();
    var timer = Stopwatch.StartNew();
    await (Task)type.GetMethod("AddAsync").Invoke(store,[image, DateTimeOffset.UtcNow]);
    Console.WriteLine($"{label}: {timer.ElapsedMilliseconds} ms");
}
await Add(Open(root.CreateSubdirectory("warmup").FullName), 1007, "Warmup");
var db = Open(destination.FullName);
await Add(db,1000,"First");
await Add(db,1001,"Next");
await Add(Open(destination.FullName),0,"Exact");
if (destination.GetDirectories().Length != 1002) throw new InvalidDataException();
Console.WriteLine("PASS: two new frames saved and exact duplicate reused");
