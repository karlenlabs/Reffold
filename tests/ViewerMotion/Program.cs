using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;

// Run in its own process. No hooks, taskbar changes or personal library data.
internal static class ViewerMotion
{
    private sealed class TestApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }

    [STAThread]
    public static int Main()
    {
        var app = new TestApp();
        app.InitializeComponent();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { await Run(); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }

    private static async Task Run()
    {
        string path = Directory.CreateDirectory(Path.Combine("work","motion-"+Guid.NewGuid().ToString("N"))).FullName;
        Console.WriteLine(path);
        var args = Environment.GetCommandLineArgs();
        bool measure = args.Contains("--measure");
        var settings = new PocketSettings(path);
        var store = new LibraryStore(Path.Combine(path,"Library"));
        if (args.Length > 1 && Directory.Exists(args[1]))
        {
            foreach (var entry in new LibraryStore(Path.GetFullPath(args[1])).Load())
            {
                string to = Path.Combine(store.Root,entry.Id);
                Directory.CreateDirectory(to);
                foreach (var name in new[] {"image.png","preview.png","reference.json"})
                    File.Copy(Path.Combine(args[1],entry.Id,name), Path.Combine(to,name));
            }
        }
        else
        {
            for (int i=0;i<8;i++)
            {
                int w = 880+i*26, h = 530+i*31;
                var pixels = Enumerable.Repeat(unchecked((int)0xff7970ef) + i*6898,w*h).ToArray();
                var bitmap = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
                bitmap.Freeze();
                await store.AddAsync(bitmap,DateTimeOffset.UtcNow.AddMinutes(-i));
            }
        }
        var entries = store.Load();
        var skins = Application.Current.Resources.MergedDictionaries;
        skins.Add(new SkinResources(TaskbarSkin.Graphite));
        var view = new GalleryWindow(store,preferences:settings);
        view.UpdateEntries(entries);
        view.Open();
        view.Width = 1000;
        view.Height = 720;
        async Task Settle()
        {
            for(int i=0;i<200;i++)
            {
                await Task.Delay(14);
                view.UpdateLayout();
                await view.Dispatcher.InvokeAsync(()=>{}, DispatcherPriority.ApplicationIdle);
                if (view.CountLabel.Text!="Поиск…" && view.PendingThumbnails==0) return;
            }
            throw new TimeoutException();
        }
        await Settle();
        // Synthetic Click events carry no device. Set only the isolated test dispatcher's
        // device marker, without injecting keys or moving the desktop pointer.
        void Device(InputDevice device) => typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice))!
            .SetValue(InputManager.Current, device);
        Device(Mouse.PrimaryDevice);
        Console.WriteLine($"Motion={settings.Animate} input={InputManager.Current.MostRecentInputDevice} DPI={VisualTreeHelper.GetDpi(view).PixelsPerInchX}");
        T Part<T>(int index, string name) where T:FrameworkElement =>
            (T)view.Cards.ItemTemplate.FindName(name,(ContentPresenter)view.Cards.ItemContainerGenerator.ContainerFromIndex(index));
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Open(int index=1) => Click(Part<Button>(index,"Open"));
        void Back() => Click(view.Back);
        bool Moving() => view.MovingImage.Source!=null;
        Rect Current() => view.MovingImage.RenderTransform.TransformBounds(
            new Rect(0,0,view.MovingImage.Source.Width,view.MovingImage.Source.Height));
        void Escape() => view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(view),
            Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        async Task Finish()
        {
            for (int attempt=0;attempt<80 && Moving();attempt++) await Task.Delay(14);
            Check(!Moving() && view.Preview.Opacity==1 && view.InfoPanel.Opacity==1 && view.MovingImage.RenderTransform.Value.IsIdentity,"cleanup");
        }
        var intervals = new List<double>();
        var timer = new Stopwatch();
        TimeSpan? last = null;
        void Record(object? _, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (last == now) return;
            if (last.HasValue) intervals.Add((now - last.Value).TotalMilliseconds);
            last = now;
        }
        async Task Measure(Action action)
        {
            last = null;
            int first = intervals.Count;
            CompositionTarget.Rendering += Record;
            try
            {
                timer.Restart();
                action();
                double elapsed = timer.Elapsed.TotalMilliseconds;
                if (!Moving()) throw new InvalidOperationException("Missing transition");
                while (Moving() && timer.ElapsedMilliseconds < 1500) await Task.Delay(5);
                if (Moving()) throw new TimeoutException();
                Console.WriteLine($"dispatch={elapsed:F1}ms total={timer.ElapsedMilliseconds}ms samples={intervals.Count-first}");
            }
            finally { CompositionTarget.Rendering -= Record; }
        }
        if (!settings.Animate)
        {
            Open();
            Check(!Moving() && view.DetailView.IsVisible,"No motion under Windows restriction");
            Back();
            Check(!Moving() && view.GridView.IsVisible,"Instant return");
            view.Close();
            return;
        }
        if (measure)
        {
            for (int i=0;i<6;i++)
            {
                await Measure(()=>Open(1));
                await Task.Delay(90);
                await Measure(Back);
                await Task.Delay(100);
            }
            intervals.Sort();
            Console.WriteLine($"n={intervals.Count} median={intervals[intervals.Count/2]:F2}ms p95={intervals[(int)(.95*intervals.Count)]:F2}ms max={intervals.Last():F2}ms");
            view.Close();
            return;
        }

        Device(Keyboard.PrimaryDevice);
        Open();
        Check(!Moving() && view.DetailView.IsVisible,"No motion on keyboard open");
        Back();
        Check(!Moving() && view.GridView.IsVisible,"No motion on keyboard return");
        Device(Mouse.PrimaryDevice);
        foreach (var skin in Enum.GetValues<TaskbarSkin>())
        {
            skins[0] = new SkinResources(skin);
            view.Masonry = skin == TaskbarSkin.Frost;
            await Settle();
            var card = (GalleryWindow.ReferenceCard)view.Cards.Items[1];
            Open();
            Check(Moving() && view.DetailView.IsVisible && view.MovingImage.Source==card.Thumbnail &&
                !view.MovingImage.IsHitTestVisible && view.Preview.Opacity==0, "Opening via thumbnail "+skin);
            await Finish();
            Back();
            Check(Moving() && view.GridView.IsVisible && Part<Border>(1,"ThumbnailLayer").Opacity==0, "Return "+skin);
            await Finish();
            Check(Part<Border>(1,"ThumbnailLayer").Opacity==1 && view.GalleryScroll.VerticalOffset==0,"Card restored");
        }
        Open();
        await Task.Delay(46);
        Rect before = Current();
        Back();
        Console.WriteLine($"Reverse {before} -> {(Moving()?Current():Rect.Empty)}");
        Check(Moving() && Math.Abs(Current().X-before.X)<1 && Math.Abs(Current().Height-before.Height)<1,"Reverse without jumping");
        await Task.Delay(30);
        Open();
        await Task.Delay(60);
        Check(Moving() && view.DetailView.IsVisible,"Previous completion cannot cancel new transition");
        await Finish();
        Escape();
        Check(!Moving() && view.GridView.IsVisible,"Escape is immediate");
        await Settle();
        Open();
        Click(view.NextFrame);
        Check(!Moving() && view.Preview.Opacity==1 && view.DetailView.IsVisible,"Next frame interrupts");
        Back();
        Check(!Moving(),"No return to unrelated thumbnail");
        await Settle();
        Open();
        settings.SetBehavior(new(Animations:false));
        Check(!Moving() && view.Preview.Opacity==1 && view.InfoPanel.Opacity==1,"Turning off animations interrupts");
        Back();
        await Settle();
        Open();
        Check(!Moving() && view.DetailView.IsVisible,"No motion when disabled");
        Back();
        settings.SetBehavior(new());
        view.Width = 460;
        view.Height = 360;
        view.Masonry = false;
        await Settle();
        Open(0);
        Check(Moving(),"Compact viewer");
        view.Height = 470;
        await Settle();
        Check(!Moving() && view.Preview.Opacity==1,"Resize interrupts");
        Back();
        await Finish();
        view.GalleryScroll.ScrollToVerticalOffset(45);
        await Settle();
        double offset = view.GalleryScroll.VerticalOffset;
        Open(0);
        Check(!Moving() && view.DetailView.IsVisible,"Clipped source opens instantly");
        Back();
        await Settle();
        Check(!Moving() && Math.Abs(view.GalleryScroll.VerticalOffset-offset)<1,"Scroll restored");
        view.GalleryScroll.ScrollToVerticalOffset(208);
        await Settle();
        offset = view.GalleryScroll.VerticalOffset;
        Open(2);
        Check(Moving(),"Visible thumbnail on scrolled page");
        await Finish();
        Back();
        Check(Moving() && Math.Abs(view.GalleryScroll.VerticalOffset-offset)<1,"Return to scrolled thumbnail");
        await Finish();
        view.GalleryScroll.ScrollToTop();
        await Settle();
        Open(0);
        view.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,0,120){RoutedEvent=UIElement.PreviewMouseWheelEvent});
        Check(!Moving() && view.Preview.Opacity==1,"Wheel interrupts without waiting");
        Escape();
        await Settle();
        Open(0);
        view.Close();
        Check(!Moving() && view.ThumbnailBytes==0 && view.Preview.Source==null,"Collapse releases images");
    }
}
