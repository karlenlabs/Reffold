using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;

// Run in its own process. No hooks, taskbar changes or personal library data.
internal static partial class SettingsTest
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

    private sealed class FakeStartup : ILoginStartup
    {
        public StartupState State;
        public int Writes;
        public bool RejectWrite;
        public StartupState Read() => State;
        public StartupState Set(bool enabled)
        {
            Writes++;
            if (RejectWrite) return StartupState.Unavailable;
            if (State != StartupState.Unavailable) State = enabled ? StartupState.On : StartupState.Off;
            return State;
        }
    }

    private static void VerifyTaskbarScaling()
    {
        // Simulate taskbars above the origin, left and right of the primary display.
        foreach (var scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0 })
        {
            int size = (int)(32 * scale);
            int height = (int)(48 * scale);
            foreach (var left in new[] { -2560, 1920 })
            foreach (var rtl in new[] { false, true })
            {
                var bar = new Native.Rect { Left = left, Right = left + 2560, Top = -height, Bottom = 0 };
                int start = rtl ? bar.Left : bar.Right - 440;
                var tray = new Native.Rect { Left = start, Right = start + 440, Top = bar.Top, Bottom = 0 };
                int neighbor = rtl ? tray.Right : tray.Left - size;
                var battery = new Native.Rect { Left = neighbor, Right = neighbor + size, Top = bar.Top, Bottom = 0 };
                Check(TaskbarPosition.TryPlace(bar, tray, rtl, scale, [battery], out var icon) &&
                    icon.Width == size && icon.Height == size && icon.Top >= bar.Top && icon.Bottom <= bar.Bottom &&
                    icon.Left >= bar.Left && icon.Right <= bar.Right && !icon.Intersects(tray) && !icon.Intersects(battery) &&
                    (rtl ? icon.Left - battery.Right : battery.Left - icon.Right) == (int)Math.Round(12 * scale),
                    $"Taskbar {scale:P0}, left={left}, mirrored={rtl}, icon={size}px");
            }
        }
    }

    private static async Task Run()
    {
        var directory = Directory.CreateDirectory(Path.Combine("work", "settings-" + Guid.NewGuid().ToString("N"))).FullName;
        Console.WriteLine(directory);
        VerifyTaskbarScaling();
        VerifyStartupValues();
        var pref = new SkinPreference(directory);
        var settings = new PocketSettings(directory);
        Check(settings.Options == new Behavior(true,400,true) && settings.SizeIndex == 1 && !settings.Masonry, "Defaults");
        File.WriteAllText(Path.Combine(directory,"gallery.txt"),"2 masonry");
        pref.Save(TaskbarSkin.Graphite);
        settings = new PocketSettings(directory);
        using var pocket = new TaskbarPocket(Dispatcher.CurrentDispatcher, pref, settings);
        ((App)Application.Current).ConnectSkin(pocket);
        var store = new LibraryStore(Path.Combine(directory,"Library"));
        var gallery = new GalleryWindow(store,preferences:settings);
        var strip = new PreviewWindow(pocket,store,()=>{});
        var login = new FakeStartup();
        var view = new SettingsWindow(pocket,login);
        int requests = 0;
        pocket.SettingsRequested += () => requests++;
        gallery.SettingsRequested += () => requests++;
        pocket.HandleMenuChoice(TaskbarInterop.SettingsCommand);
        gallery.AppSettings.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(requests == 2,"Both settings menu commands");
        gallery.Open();
        gallery.Search.Text = "recent";
        view.Show();
        void Toggle(CheckBox box)
        {
            box.IsChecked = !box.IsChecked;
            box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        RadioButton Pick(Panel group, int i) => (RadioButton)group.Children[i];
        async Task Render(string name)
        {
            await view.Dispatcher.InvokeAsync(()=>{}, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),
                96,96,PixelFormats.Pbgra32);
            bmp.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(directory,name+".png"));
            png.Save(file);
        }
        Check(Pick(view.Skins,1).IsChecked == true && view.MasonryToggle.IsChecked == true &&
            Pick(view.Sizes,2).IsChecked == true && gallery.Masonry && gallery.SizeIndex == 2,"Existing preferences");
        Check(view.Skins.Children.Count == 4 && view.Icons.Children.Count == 6, "Four skins and six icons");
        foreach (var skin in Enum.GetValues<TaskbarSkin>())
        {
            Pick(view.Skins,(int)skin).IsChecked = true;
            await Render(skin.ToString());
            Check(pref.Load()==skin && pocket.Skin==skin && gallery.Search.Text=="recent","Live skin " + skin);
        }
        pocket.HandleMenuChoice(TaskbarInterop.FirstSkinCommand);
        Check(Pick(view.Skins,0).IsChecked==true,"Quick skin choice updates settings");
        void ChooseIcon(PocketIcon icon)
        {
            var button = Pick(view.Icons,(int)icon);
            button.IsChecked = true;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        bool Shows(PocketIcon icon)
        {
            var expected = PocketArtwork.Image(icon);
            return pocket.Icon == icon && Pick(view.Icons,(int)icon).IsChecked == true &&
                ReferenceEquals(gallery.Icon, expected) && ReferenceEquals(gallery.HeaderIcon.Source, expected) &&
                ReferenceEquals(strip.PreviewIcon.Source, expected) && ReferenceEquals(view.Icon, expected);
        }
        async Task Settle()
        {
            await view.Dispatcher.InvokeAsync(()=>{}, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            if (view.Status.Text.Contains("перезапуска"))
                throw new Exception($"Warning after setting {pocket.Skin} / {pocket.Icon}, disk skin={pref.Load()}, " +
                    $"disk icon={new PocketSettings(directory).IconFor(pocket.Skin)}");
        }
        await Settle();
        Check(settings.SyncIcon && settings.ManualIcon == null && Shows(PocketIcon.Classic), "Default icon for existing settings");
        Toggle(view.SyncIconToggle);
        Pick(view.Skins,1).IsChecked = true;
        await Settle();
        Check(!settings.SyncIcon && Shows(PocketIcon.Classic),"First unsync retains current icon");
        Toggle(view.SyncIconToggle);
        foreach (var (skin,icon) in new[] {
            (TaskbarSkin.Pocket,PocketIcon.Classic), (TaskbarSkin.Graphite,PocketIcon.Graphite),
            (TaskbarSkin.Frost,PocketIcon.LiquidGlass), (TaskbarSkin.Aurora,PocketIcon.Aurora) })
        {
            pocket.HandleMenuChoice(TaskbarInterop.FirstSkinCommand+(uint)skin);
            await Settle();
            Check(view.SyncIconToggle.IsChecked==true && Shows(icon),"Synchronized quick switch " + skin);
            if (skin == TaskbarSkin.Aurora)
            {
                var savedSkin = new SkinPreference(directory).Load();
                Check(savedSkin == skin && new PocketSettings(directory).IconFor(savedSkin) == icon,
                    "Aurora and synchronized icon after reload");
                Check(gallery.PanelSurface.Background is DrawingBrush { IsFrozen:true } &&
                    strip.Surface.Background == view.FindResource("StripBrush") &&
                    view.Background == gallery.PanelSurface.Background &&
                    gallery.ImageStage.Background != gallery.PanelSurface.Background, "Aurora surfaces and neutral image stage");
            }
        }
        foreach (var icon in Enum.GetValues<PocketIcon>())
        {
            ChooseIcon(icon);
            await Settle();
            var persisted = new PocketSettings(directory);
            Check(view.SyncIconToggle.IsChecked==false && Shows(icon) && !persisted.SyncIcon &&
                persisted.ManualIcon==icon, "Live icon and restart " + icon);
            foreach (var skin in Enum.GetValues<TaskbarSkin>())
            {
                if (skin == TaskbarSkin.Graphite) pocket.HandleMenuChoice(TaskbarInterop.FirstSkinCommand+(uint)skin);
                else Pick(view.Skins,(int)skin).IsChecked = true;
                await Settle();
                Check(pocket.Skin == skin && pref.Load() == skin && Shows(icon) && gallery.Search.Text=="recent" &&
                    persisted.IconFor(skin)==icon, $"Independent {skin} / {icon}");
                if (skin==TaskbarSkin.Graphite && icon==PocketIcon.Aurora) await Render("manual");
            }
        }
        // Use a different skin from the last manual icon to distinguish the two modes.
        pocket.HandleMenuChoice(TaskbarInterop.FirstSkinCommand + (uint)TaskbarSkin.Frost);
        Toggle(view.SyncIconToggle);
        await Settle();
        var savedIcon = new PocketSettings(directory);
        Check(Shows(PocketIcon.LiquidGlass) && savedIcon.SyncIcon && savedIcon.ManualIcon==PocketIcon.Aurora &&
            savedIcon.IconFor(TaskbarSkin.Graphite)==PocketIcon.Graphite, "Restore sync and keep manual choice on disk");
        Toggle(view.SyncIconToggle);
        await Settle();
        Check(Shows(PocketIcon.Aurora), "Return to manual choice");
        Toggle(view.SyncIconToggle);
        pocket.HandleMenuChoice(TaskbarInterop.FirstSkinCommand);
        await Settle();
        Check(Shows(PocketIcon.Classic), "Sync restored across windows");
        ChooseIcon(PocketIcon.Classic);
        await Settle();
        Check(!settings.SyncIcon && Shows(PocketIcon.Classic),"Clicking the current icon pins the choice");
        Toggle(view.SyncIconToggle);
        var writeBlock = Path.Combine(directory,"icon.txt");
        using (File.Open(writeBlock,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            ChooseIcon(PocketIcon.Frost);
            Check(Shows(PocketIcon.Frost) && view.Status.Text.Contains("перезапуска"), "Warning when icon file is locked");
        }
        ChooseIcon(PocketIcon.Frost);
        await Settle();
        Check(new PocketSettings(directory).ManualIcon == PocketIcon.Frost, "Repeat choice retries after write failure");
        Toggle(view.SyncIconToggle);
        RenderIcons(directory);
        Toggle(view.MasonryToggle);
        Pick(view.Sizes,0).IsChecked = true;
        Check(!gallery.Masonry && gallery.SizeIndex==0,"Settings to gallery");
        gallery.Masonry = true;
        gallery.SizeIndex = 1;
        Check(view.MasonryToggle.IsChecked==true && Pick(view.Sizes,1).IsChecked==true,"Gallery to settings");
        typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice))!
            .SetValue(InputManager.Current, Mouse.PrimaryDevice);
        var knob = (Grid)view.PreviewToggle.Template.FindName("Handle",view.PreviewToggle);
        Toggle(view.PreviewToggle);
        if (settings.Animate)
        {
            Check(knob.RenderTransform.Value.OffsetX > 0,"Switch starts at previous position");
            await Task.Delay(45);
        }
        Toggle(view.PreviewToggle);
        Check(knob.RenderTransform.Value.OffsetX <= 1,"Switch reverses toward new state");
        for (int i=0;i<80 && !knob.RenderTransform.Value.IsIdentity;i++) await Task.Delay(14);
        Check(knob.RenderTransform.Value.IsIdentity,"Switch settled");
        Pick(view.Delays,2).IsChecked = true;
        Toggle(view.PreviewToggle);
        strip.OnHover(true);
        strip.Open();
        Check(!view.DelayRow.IsEnabled && !settings.Options.Preview && !strip.IsVisible,"Disabled preview");
        if (view.MotionToggle.IsEnabled) Toggle(view.MotionToggle);
        else settings.SetBehavior(settings.Options with { Animations = false });
        Check(!settings.Animate && !GalleryWindow.MotionAllowed(gallery),"Reduced motion");
        Check(knob.RenderTransform.Value.IsIdentity,"Switch stops with animations disabled");
        await Render("disabled");
        var restored = new PocketSettings(directory);
        Check(restored.Options == new Behavior(false,700,false) && restored.Masonry && restored.SizeIndex==1,
            "Preferences after restart");
        Toggle(view.PreviewToggle);
        Check(view.DelayRow.IsEnabled && Pick(view.Delays,2).IsChecked==true,"Delay kept after enabling");
        Check(login.Writes==0,"No startup changes on open or other edits");
        Toggle(view.StartupToggle);
        Check(login.State == StartupState.On,"Opt-in login");
        Toggle(view.StartupToggle);
        Check(login.State == StartupState.Off,"Opt-out login");
        await VerifyStartupView(view, login, Render);
        login.State = StartupState.Unavailable;
        Toggle(view.StartupToggle);
        Check(!view.StartupToggle.IsEnabled && view.StartupToggle.IsChecked==false,"Startup read/write error");
        view.MaxHeight = 430;
        await Render("small");
        view.SettingsScroll.ScrollToBottom();
        await Render("small-end");
        Check(view.SettingsScroll.VerticalOffset > 0 && view.StartupToggle.TranslatePoint(new Point(),view).Y < view.ActualHeight-60,
            "Short display can scroll to startup");
        view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(view),
            Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        Check(!view.IsVisible && gallery.IsVisible && gallery.Search.Text=="recent","Esc closes only settings");
        gallery.Close();
        string file = Path.Combine(directory,"behavior.json");
        File.WriteAllText(file,"{");
        Check(new PocketSettings(directory).Options==new Behavior(),"Corrupted JSON");
        File.WriteAllText(file,"{\"Delay\":-30,\"Animations\":false}");
        Check(new PocketSettings(directory).Options==new Behavior(true,400,false),"Delay fallback");
        var denied = new PocketSettings(file);
        Check(!denied.SetBehavior(new(false,700,true)) && !denied.Options.Preview,"Session-only state if write fails");
        Check(!denied.SetIcon(false,PocketIcon.Soft) && denied.IconFor(TaskbarSkin.Frost)==PocketIcon.Soft,
            "Icon choice still works for the session on write error");
        File.WriteAllText(Path.Combine(directory,"icon.txt"),"manual 999");
        var fallback = new PocketSettings(directory);
        Check(fallback.SyncIcon && fallback.IconFor(TaskbarSkin.Frost)==PocketIcon.LiquidGlass, "Unknown icon falls back to sync");
    }

    private static void RenderIcons(string directory)
    {
        var visual = new DrawingVisual();
        var variants = Enum.GetValues<PocketIcon>();
        var sources = new System.Collections.Generic.HashSet<string>();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.WhiteSmoke,null,new Rect(0,0,990,456));
            dc.DrawRectangle(Brushes.Black,null,new Rect(0,0,990,232));
            foreach (var icon in variants)
            {
                int x = (int)icon*165;
                dc.DrawImage(PocketArtwork.Image(icon),new Rect(x+18,5,128,128));
                foreach (var light in new[]{ false, true })
                {
                    var first = new TaskbarFrame(0,0,0,1,0,true);
                    var hover = first with {Hover=1};
                    var saved = first with {Badge=1};
                    var pixels = new System.Collections.Generic.HashSet<string>();
                    int i=0;
                    foreach(var (frame,success,drop,photo) in new[]{
                        (first,false,false,false),(hover,false,false,false),(hover,false,false,true),
                        (hover with {Press=1},false,false,true),(first with {Lift=1,Badge=.5,Check=.25},true,false,true),
                        (saved,true,false,false),(saved,false,false,false),(hover,false,true,false) })
                    {
                        var img=TaskbarPocket.RenderSurface(40,1.25,photo?PocketArtwork.Image(PocketIcon.Graphite):null,
                            frame,success,light,TaskbarSkin.Pocket,drop,icon);
                        var data=new byte[40*40*4];
                        img.CopyPixels(data,160,0);
                        var key=Convert.ToBase64String(data);
                        pixels.Add(key);
                        if(!light && i==0) sources.Add(key);
                        dc.DrawImage(img,new Rect(x+2+(i%4)*40,(light?244:140)+44*(i/4),40,40));
                        i++;
                    }
                    Check(pixels.Count==8, $"Distinct hover, photo, press, save, error and drop frames {icon} light={light}");
                }
                dc.DrawImage(PocketArtwork.Image(icon),new Rect(x+20,336,112,112));
            }
        }
        Check(sources.Count==6,"Six distinct taskbar images");
        var sheet=new RenderTargetBitmap(990,456,96,96,PixelFormats.Pbgra32);
        sheet.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(sheet));
        using var file=File.Create(Path.Combine(directory,"icons.png"));
        png.Save(file);
    }
}
