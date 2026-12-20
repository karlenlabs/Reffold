using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;
using System.Threading.Tasks;
using System.Collections.Generic;

internal static partial class Probe
{
    static async Task Cycles(string path)
    {
        var store=new LibraryStore(Path.Combine(path,"Library"));
        store.Load();
        for(int i=1;i<=8;i++)
        {
            var image=i==1 ? Sample(i,3840,2160) : Sample(i,1160,720);
            var (entry,_)=await store.AddAsync(image,DateTimeOffset.UtcNow.AddMinutes(-i));
            await store.UpdateAsync(entry.Id,e=>e with{Text="Recently played "+i,Note="reference "+i,Analysis=AnalysisState.Ready});
        }
        var view = new GalleryWindow(store,settings:path);
        view.UpdateEntries(store.Snapshot());
        async Task Ready(Func<bool> done)
        {
            var timer=Stopwatch.StartNew();
            while(!done() && timer.ElapsedMilliseconds<8000) await Task.Delay(10);
            if(!done())throw new TimeoutException();
        }
        void Report(int cycle)
        {
            using var p=Process.GetCurrentProcess();
            Console.WriteLine($"cycle={cycle} ws={p.WorkingSet64/1048576d:F1} private={p.PrivateMemorySize64/1048576d:F1} handles={p.HandleCount} cacheBytes={view.ThumbnailBytes} cards={view.Cards.Items.Count} pending={view.PendingThumbnails} hidden={!view.IsVisible}");
        }
        var durations=new List<double>();
        var previews=new List<double>();
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int cycle=1;cycle<=50;cycle++)
        {
            var sw=Stopwatch.StartNew();
            view.Open();
            view.UpdateLayout();
            await Ready(()=>view.PendingThumbnails==0);
            await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            durations.Add(sw.Elapsed.TotalMilliseconds);
            view.Search.Text="Recently played";
            view.UpdateLayout();
            if(view.Cards.Items.Count!=8) throw new Exception("Search changed");
            var first=(ContentPresenter)view.Cards.ItemContainerGenerator.ContainerFromIndex(0);
            sw.Restart();
            Click((Button)view.Cards.ItemTemplate.FindName("Open",first));
            if(cycle%5==0)
            {
                for(int n=0;n<11;n++)Click(view.NextFrame);
                await Ready(()=>view.PickerButton.IsEnabled);
                if(!view.FrameCounter.Text.StartsWith("4 /") || view.Note.Text!="reference 4" ||
                    ((BitmapSource)view.Preview.Source).PixelWidth!=1160)throw new Exception("Stale after navigation");
            }
            else
            {
                await Ready(()=>view.PickerButton.IsEnabled);
                if(((BitmapSource)view.Preview.Source).PixelWidth!=3840)throw new Exception("Wrong full-size frame");
                previews.Add(sw.Elapsed.TotalMilliseconds);
            }
            Click(view.Back);
            view.Close();
            if(view.ThumbnailBytes!=0 || view.Preview.Source!=null || view.MovingImage.Source!=null || view.Cards.Items.Count!=0 || view.IsVisible)
                throw new Exception("Unreleased content");
            await Task.Delay(45);
            if(cycle==1 || cycle%5==0) Report(cycle);
        }
        await Task.Delay(3000);
        Report(51);
        durations.Sort(); previews.Sort();
        Console.WriteLine($"open median={durations[25]:F1}ms p95={durations[47]:F1}ms max={durations[^1]:F1}ms");
        Console.WriteLine($"4K median={previews[20]:F1}ms p95={previews[37]:F1}ms max={previews[^1]:F1}ms");
        Check(true,"50 open/search/view/back/hide cycles including 10 rapid navigation sequences");
        GC.KeepAlive(view);
    }
}
