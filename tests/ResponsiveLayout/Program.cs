using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
internal static class ResponsiveLayout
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
    }

    private static async Task Run()
    {
        Application.Current.Resources.MergedDictionaries.Add(new SkinResources(TaskbarSkin.Pocket));
        string path = Path.GetFullPath(Path.Combine("work", "layout-test-" + Guid.NewGuid().ToString("N")));
        var store = new LibraryStore(path);
        Console.WriteLine(path);
        string[] categories = ["Медиаплееры", "Сайты", "Настройки", "Авторизация", "Профиль", "Мессенджеры"];
        var entries = Enumerable.Range(0,10000).Select(i => new ReferenceEntry
        {
            Id = i.ToString("x64"), Width = 480, Height = 300,
            SavedAt = DateTimeOffset.UtcNow.AddMinutes(-i), Category = categories[i % categories.Length],
            Visual = new([0x9162EE], null, null, "", new byte[192]),
            Text = string.Join("\n", Enumerable.Repeat("Recently played · Soft Signal\nUp next · Playlist", 8))
        }).ToArray();
        // An optional directory of sample PNGs makes the captures useful for visual checks.
        var args = Environment.GetCommandLineArgs();
        var samples = args.Length == 2 ? Directory.GetFiles(args[1], "preview.png", SearchOption.AllDirectories) : [];
        for (int i = 0; i < 36; i++)
        {
            var id = entries[i].Id;
            Directory.CreateDirectory(Path.Combine(path, id));
            if (samples.Length > 0) File.Copy(samples[i % samples.Length], store.Thumbnail(id));
            else
            {
                var pixels = Enumerable.Repeat(unchecked((int)0xff7760da),480*300).ToArray();
                var image = BitmapSource.Create(480, 300, 96, 96, PixelFormats.Bgra32, null, pixels, 1920);
                File.WriteAllBytes(store.Thumbnail(id), ImageCodec.Encode(image).Png);
            }
            File.Copy(store.Thumbnail(id), store.Original(id));
        }
        var view = new GalleryWindow(store, settings:path);
        view.UpdateEntries(entries);
        view.Open();

        async Task Layout(int w, int h)
        {
            view.Width = w;
            view.Height = h;
            var timer = Stopwatch.StartNew();
            do
            {
                await Task.Delay(14);
                view.UpdateLayout();
                await view.Dispatcher.InvokeAsync(() => {}, DispatcherPriority.ApplicationIdle);
                if (view.PendingThumbnails == 0 && view.CountLabel.Text != "Поиск…" &&
                    Math.Abs(view.ActualWidth-w)<1 && Math.Abs(view.ActualHeight-h)<1) return;
            } while (timer.ElapsedMilliseconds < 8000);
            throw new TimeoutException($"Layout {w}x{h}");
        }

        void Save(string name, FrameworkElement? element = null)
        {
            element ??= view;
            element.UpdateLayout();
            var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),(int)Math.Ceiling(element.ActualHeight),96,96,PixelFormats.Pbgra32);
            image.Render(element);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(path, name + ".png"));
            png.Save(file);
        }
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Escape() => view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(view),
            Environment.TickCount,Key.Escape) { RoutedEvent=Keyboard.PreviewKeyDownEvent });
        double Left(FrameworkElement el) => el.TranslatePoint(new Point(),view).X;
        double Gap(FrameworkElement a,FrameworkElement b) => Left(b)-Left(a)-a.ActualWidth;
        IInputElement? Hit(FrameworkElement child) => view.InputHitTest(child.TranslatePoint(
            new Point(child.ActualWidth/2, child.ActualHeight/2), view));
        async Task VerifyMenu(Button button, string name, int rows)
        {
            Click(button);
            var menu = button.ContextMenu!;
            try
            {
                await Task.Delay(180);
                menu.UpdateLayout();
                Check(menu.IsOpen && menu.Template.FindName("MenuSurface", menu) is Border surface &&
                      surface.Background == view.FindResource("PanelBrush"), "Unexpected popup background");
                var commands = menu.Items.Cast<MenuItem>().Where(item => item.IsVisible).ToArray();
                Check(commands.Length == rows && commands.All(item => item.ActualWidth > 0 && item.ActualHeight > 0),
                    "Popup commands missing");
                Check(commands.Count(item => item.InputGestureText is "Ctrl+V" or "Ctrl+O") == 2, "Menu shortcuts");
                if (button == view.CollectionMenu)
                    Check(commands.Count(item => item.Header as string == "Открыть папку журнала ошибок" && item.IsEnabled) == 1,
                        "Error journal command unavailable");
                Save(name,menu);
            }
            finally { menu.IsOpen = false; }
        }

        foreach (var skin in Enum.GetValues<TaskbarSkin>())
        {
            Application.Current.Resources.MergedDictionaries[0] = new SkinResources(skin);
            int cases = 0;
            foreach (int width in new[]{460,559,560,634,635,740,1059,1060,1110})
            foreach (int height in new[]{360,539,540,760})
            {
                await Layout(width,height);
                Check(view.CountLabel.Text.Contains("10000"),view.CountLabel.Text);
                if (width >= 1060 && height == 540)
                {
                    foreach (var count in new[] {1,999,1000,10000,99999})
                    {
                        view.CountLabel.Text = ReferenceSearch.CountText(count);
                        view.UpdateLayout();
                        Check(Gap(view.CountLabel,view.SearchBox) >= 12,$"Search at {width}, count {count}");
                    }
                    view.CountLabel.Text = ReferenceSearch.CountText(entries.Length);
                    view.UpdateLayout();
                }
                bool low = width < 1060 && height < 540;
                Check(view.CompactGrip.IsVisible == low, "Unexpected compact drag grip");
                Check(Hit(low ? view.CompactGrip : view.CollectionTitle) == view.GalleryHandle,
                    $"Title or compact grip cannot start window drag at {width}x{height}");
                if (width >= 1060)
                    Check(view.BrandName.Text == App.ProductName && Hit(view.BrandName) == view.GalleryHandle,
                        "Incorrect name or blocked rail drag");
                foreach (FrameworkElement control in new FrameworkElement[] {view.Search,view.AddImage,view.CollectionMenu,view.SelectImages})
                    if (control.IsVisible)
                        Check(Hit(control) is DependencyObject hit && (hit == control || control.IsAncestorOf(hit)),
                            $"Blocked {control.Name} at {width}x{height}");
                Check(view.FilterStrip.IsVisible == low && view.Filters.IsVisible != low,"Filter mode");
                if (width >= 1060) Check(Gap(view.CountLabel, view.SearchBox) >= 12,"Counter touches search");
                else if (!low) Check(Gap(view.TitleBlock,view.HeaderActions) >= 8,"Header overlap");
                if (low || width >= 1060) Check(Gap(view.SearchBox,view.HeaderActions) >= 7,"Actions touch search");
                Check(view.Search.ActualWidth >= 163,"Search clipped");
                Check(view.GalleryScroll.ViewportHeight >= 193,$"Viewport {width}x{height}");
                if ((width,height) is (460,360) or (1060,540) or (635,540))
                {
                    Console.WriteLine($"{skin} {width}x{height} viewport={view.GalleryScroll.ViewportHeight} search={view.Search.ActualWidth} gap={(view.IsWide ? Gap(view.CountLabel,view.SearchBox) : 0)}");
                    Save($"{skin}-{width}");
                }
                cases++;
            }
            Console.WriteLine($"PASS: {cases} sizes for {skin}");
            await VerifyMenu(view.AddImage, $"{skin}-add", 2);
            await VerifyMenu(view.CollectionMenu, $"{skin}-collection", 7);
            Console.WriteLine($"PASS: {skin} menu surfaces, shortcuts, Reffold name and drag zones");
        }

        await Layout(460,360);
        Click(view.FilterToggle);
        await Layout(460,360);
        Save("expanded");
        // Find filters by name: the list now ends with the trash and has rail-only grouping marks.
        Button Filter(string name) => view.Filters.Children.OfType<Button>()
            .First(button => System.Windows.Automation.AutomationProperties.GetName(button) == name);
        Click(Filter("Авторизация"));
        Click((Button)view.ColorDots.Children[6]);
        view.UpdateLayout();
        Check(view.ColorDots.ActualWidth >= 300 && Left(view.ColorDots)+view.ColorDots.ActualWidth < 460,"Colors clipped");
        Escape();
        await Layout(460,360);
        Check(view.IsVisible && !view.Filters.IsVisible && view.FilterDot.IsVisible && view.FilterToggle.ToolTip.ToString()!.Contains("фиолетовый") &&
            view.FilterSummary.Text.Contains("Авторизация"),"Active filters lost");
        Save("filtered");
        await Layout(1060,540);
        Check(view.Filters.IsVisible && view.CountLabel.Text.Contains("1667"),"Resizing reset results");
        Click(Filter("Все"));
        Click(view.ClearColor);
        await Layout(460,360);
        var item = (ContentPresenter)view.Cards.ItemContainerGenerator.ContainerFromIndex(0);
        Click((Button)view.Cards.ItemTemplate.FindName("Open",item));
        await Layout(460,360);
        view.FrameCounter.Text = "10000 / 10000";
        Check(Hit(view.FrameCounter) == view.ViewerHandle && Hit(view.Back) != view.ViewerHandle,
            "Viewer header drag or back button blocked");
        Click(view.TextButton);
        await Layout(460,360);
        Save("viewer");
        Check(Gap(view.Back,view.Navigation)>=0 && Gap(view.Navigation,view.ViewerActions)>=0,"Viewer overlap");
        Check(view.Viewport.ActualHeight >= 65,"Image hidden by text");
        await Layout(880,650);
        void Drag(double delta) => view.TextResize.RaiseEvent(new DragDeltaEventArgs(0,delta){RoutedEvent=Thumb.DragDeltaEvent});
        Drag(-120);
        await Layout(880,650);
        Check(view.ExtractedText.Height==225,"Text not resized");
        Save("resized");
        await Layout(460,360);
        Check(view.ExtractedText.Height==56,"Text not clamped");
        await Layout(880,650);
        Check(view.ExtractedText.Height==225,"Text height lost");
        Drag(500);
        Check(view.ExtractedText.Height==56,"Minimum text height");
        void ResizeKey(Key key) => view.TextResize.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(view),Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        ResizeKey(Key.Up);
        Check(view.ExtractedText.Height==76,"Keyboard resize");
        ResizeKey(Key.Home);
        Check(view.ExtractedText.Height==105,"Reset text height");
        Click(view.RegionButton);
        view.UpdateLayout();
        Check(!view.TextResize.IsVisible,"Resize grip in region mode");
        Click(view.Back);

        var trash = entries.Select(e=>e with {DeletedAt=e.SavedAt}).ToArray();
        view.UpdateEntries(trash);
        await Layout(460,360);
        Click(view.FilterToggle);
        Click(Filter("Корзина"));
        Click(view.FilterToggle);
        await Layout(460,360);
        Save("trash");
        foreach (int width in new[]{460,560,635,1060})
        {
            await Layout(width,560);
            Save("trash-"+width);
            Check(width-Left(view.HeaderActions)-view.HeaderActions.ActualWidth >= 10,"Trash header clipped");
        }
        await Layout(460,360);
        Check(view.Search.ActualWidth >= 155,"Trash search clipped");
        Click(view.SelectImages);
        Click(view.SelectAll);
        await Layout(460,360);
        Save("selection");
        Check(view.SelectionCount.Text.Contains("10000"), "Select all");
        Escape();
        Console.WriteLine("PASS: filters, viewer, resizing, trash and selection");

        view.UpdateEntries([]);
        view.Open();
        await Layout(460,360);
        Save("empty");
        view.CollectionChanged += () => view.UpdateEntries(store.Snapshot());
        string broken = Path.Combine(path,"Повреждённый файл.jpg");
        File.WriteAllText(broken,"broken");
        await view.ImportAsync([broken, Path.Combine(path,"Панорама.png"),store.Original(entries[0].Id)]);
        await Layout(460,360);
        Save("import");
        Check(view.ImportDetails.IsVisible && view.IssuesList.Items.Count==2 && view.Cards.Items.Count==1,"Partial import");
        Check(ImportFailure.Explain(new InvalidDataException(ImageCodec.TooLarge),false).Contains("64") &&
            ImportFailure.Explain(new UnauthorizedAccessException(path),false).Contains("доступ") &&
            ImportFailure.Explain(new IOException(path),true).Contains("сохранить"),"Failure explanations");
        Click(view.ImportDetails);
        await Layout(460,360);
        Save("issues");
        var issues = view.IssuesList.Items.Cast<ImportFailure>().ToArray();
        Check(issues[0].Name == Path.GetFileName(broken) && issues[1].Reason.Contains("не найден") &&
            issues.All(f=>!f.Reason.Contains(path)), "Unsafe or wrong explanation");
        Escape();
        Check(view.IsVisible && view.GridView.IsVisible && !view.ImportIssues.IsVisible,"Esc closed gallery");
        view.LastImportIssues.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(view.ImportIssues.IsVisible,"Details not accessible via menu");
        Click(view.DismissIssues);
        Escape();
        view.SetImportFailures(issues);
        view.Open();
        Check(view.ImportDetails.IsVisible && view.GalleryStatus.Text.Contains("2"),"Hidden-window report lost");
        await view.ImportAsync([store.Original(entries[0].Id)]);
        Check(!view.ImportDetails.IsVisible && view.LastImportIssues.Visibility == Visibility.Collapsed,"Old failures");
        Console.WriteLine("PASS: import details, keyboard and reopening");
        view.Hide();
    }
}
