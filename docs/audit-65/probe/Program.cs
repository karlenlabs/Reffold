using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;
using System.Threading.Tasks;
using System.Globalization;
using System.Text.Json;
using System.Security.Cryptography;
using System.IO.Compression;

internal static partial class Probe
{
    private sealed class Harness: App { protected override void OnStartup(StartupEventArgs args) {} }
    [STAThread] public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string path = Directory.CreateDirectory(Path.GetFullPath("work/audit65/run-"+Guid.NewGuid().ToString("N"))).FullName;
        Console.WriteLine(path);
        if (args is ["seed"]) { Seed(path); return 0; }
        var app = new Harness();
        app.InitializeComponent();
        app.Resources.MergedDictionaries.Add(new SkinResources(TaskbarSkin.Pocket));
        Dispatcher.CurrentDispatcher.InvokeAsync(async () => {
            try
            {
                if (args is ["storage"]) await Storage(path);
                else if (args is ["cycles"]) await Cycles(path);
                else throw new ArgumentException("Expected seed, storage or cycles");
                app.Shutdown(0);
            }
            catch(Exception e){Console.Error.WriteLine(e); app.Shutdown(1);}
        });
        return app.Run();
    }

    private static BitmapSource Sample(int i, int w=128, int h=80)
    {
        var pixels = new int[w*h];
        Array.Fill(pixels,unchecked((int)0xff6253b0)+i);
        Array.Fill(pixels,unchecked((int)0xffc7bcfa),w*(h/4),w*(h/4));
        var image = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
        image.Freeze();
        return image;
    }

    static void Check(bool test, string name)
    {
        if(!test) throw new Exception(name);
        Console.WriteLine("PASS: "+name);
    }

    private static void Seed(string path)
    {
        var text=string.Concat(Enumerable.Repeat("Recently played 23 09 2026 Soft Signal настройка шрифта интерфейс навигация избранное Плейлист ",5));
        var store=new LibraryStore(path);
        var now=DateTimeOffset.UtcNow;
        var clock=Stopwatch.StartNew();
        var options=new JsonSerializerOptions{WriteIndented=true};
        long bytes=0;
        for(int i=0;i<10000;i++)
        {
            var image=Sample(i);
            var pair=ImageCodec.Encode(image);
            string id=Convert.ToHexString(SHA256.HashData(pair.Png)).ToLowerInvariant();
            var entry=new ReferenceEntry {Id=id, Text=text+i, Width=image.PixelWidth, Height=image.PixelHeight,
                Visual=VisualProfile.Analyze(image), SavedAt=now.AddMinutes(-i), Category=i%3==0?"Сайты":"Медиаплееры",
                Analysis=AnalysisState.Ready, AutoTags=["интерфейс","сиреневый"]};
            var json=JsonSerializer.SerializeToUtf8Bytes(entry,options);
            Directory.CreateDirectory(Path.Combine(path,id));
            File.WriteAllBytes(store.Original(id),pair.Png);
            File.WriteAllBytes(store.Thumbnail(id),pair.Thumbnail);
            File.WriteAllBytes(Path.Combine(path,id,"reference.json"),json);
            bytes+=json.Length+pair.Png.Length+pair.Thumbnail.Length;
            if(i%2000==1999) Console.WriteLine($"written={i+1} ms={clock.ElapsedMilliseconds}");
        }
        clock.Restart();
        var loaded=store.Load();
        Console.WriteLine($"Load ms={clock.ElapsedMilliseconds} files=30000 bytes={bytes}");
        Check(loaded.Count==10000 && store.UnreadableCount==0 && loaded.All(x=>x.Visual!=null && x.Analysis==AnalysisState.Ready),"10000 distinct indexed entries");
    }



}
