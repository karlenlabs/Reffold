using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReferencePocket;

internal static class DiagnosticsTest
{
    const string Secret = "PRIVATE-NOTE-123";
    private sealed class ForwardStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
        public override long Position { get => base.Position; set => throw new NotSupportedException(); }
    }

    static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine("PASS: " + label);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (args is ["--fatal", var folder])
        {
            using var hooks = new AppErrors(app, new ErrorJournal(folder), _ => { }, _ => { });
            // Let the real AppDomain event run, then exit the disposable test host
            // without a Windows crash dialog. No explicit log flush in this process.
            AppDomain.CurrentDomain.UnhandledException += (_, _) => Environment.Exit(73);
            var thread = new Thread(() => throw new InvalidOperationException(Secret));
            thread.Start();
            thread.Join();
            return 2;
        }
        app.Dispatcher.InvokeAsync(async () =>
        {
            try { await Run(app); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AbandonTask() => _ = Task.FromException(new IOException(Secret));

    static async Task ThrowAfterYield()
    {
        await Task.Yield();
        throw new InvalidOperationException(Secret + "\nhttps://example.test/private", new IOException(Secret));
    }

    static async Task Run(Application app)
    {
        var root = Directory.CreateDirectory(Path.GetFullPath("work/diagnostics-" + Guid.NewGuid().ToString("N"))).FullName;
        var log = new ErrorJournal(Path.Combine(root, "logs"));
        string file = Path.Combine(log.Folder, "Reffold.log");
        string Read() { log.Flush(); return File.ReadAllText(file); }
        int notices = 0, stops = 0;
        bool offer = false;
        void Stop(bool immediate) { stops++; offer = immediate; }
        Check(!log.CrashPending && !Directory.Exists(log.Folder), "clean startup does not create a marker directory");
        using (var hooks = new AppErrors(app, log, _ => notices++, Stop))
        {
            AppErrors.Watch(Task.CompletedTask, "Success");
            AppErrors.Watch(Task.FromCanceled(new CancellationToken(true)), "Cancelled");
            log.Flush();
            Check(!Directory.Exists(log.Folder), "normal work and cancellation create no log");
            var task = ThrowAfterYield();
            AppErrors.Watch(task, "DelayedFailure");
            for (int i = 0; i < 200 && notices == 0; i++) await Task.Delay(10);
            Check(notices == 1 && stops == 0 && Read().Contains("DelayedFailure"), "asynchronous failure reported immediately");
            var text = Read();
            Check(text.Contains("InvalidOperationException") && text.Contains("IOException") &&
                text.Contains("ThrowAfterYield") && text.Contains("0x") && text.Contains("Reffold/"), "exception types, stack, codes and version present");
            Check(!text.Contains(Secret) && !text.Contains("example.test") && !text.Contains(root) &&
                !text.Contains(".cs:") && File.ReadAllLines(file).Length == 1, "exception messages and source paths omitted");
            _ = app.Dispatcher.BeginInvoke(new Action(() => throw new IOException(Secret)));
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(Read().Contains("Dispatcher") && stops == 0 && notices == 1, "real WPF dispatcher survives IO fault and throttles notices");

            var library = new LibraryStore(Path.Combine(root, "library"));
            library.Load();
            var invalid = Path.Combine(root, Secret + ".png");
            File.WriteAllText(invalid, Secret);
            var valid = Path.Combine(root, "good.png");
            var image = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
            image.Freeze();
            File.WriteAllBytes(valid, ImageCodec.Encode(image).Png);
            var read = typeof(ImageCodec).GetMethod("ReadChecked", BindingFlags.Static | BindingFlags.NonPublic)!
                .CreateDelegate<Func<Stream, BitmapSource>>();
            var png = File.ReadAllBytes(valid);
            using (var seekable = new MemoryStream(png))
                Check(ImageCodec.Encode(read(seekable)).Png.SequenceEqual(png), "seekable PNG round trip keeps pixels");
            using (var forward = new ForwardStream(png))
                Check(ImageCodec.Encode(read(forward)).Png.SequenceEqual(png), "forward-only PNG round trip keeps pixels");
            var imported = await ImageImport.RunAsync(library, [invalid, valid]);
            Check(imported.Failed == 1 && imported.Added.Count == 1 && Read().Contains("Import.Decode") &&
                !Read().Contains(Secret), "bad file logged privately and next image imported");
            var id = imported.Added.Single();
            await library.UpdateAsync(id, entry => entry with { Note = Secret });
            Check(new LibraryStore(library.Root).Load().Single().Note == Secret, "metadata writable after recoverable UI failure");
            Check(AppErrors.OpenFolder() == log.Folder, "log folder points to private test directory");

            AbandonTask();
            for (int i = 0; i < 4 && !Read().Contains("UnobservedTask"); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(30);
            }
            Check(Read().Contains("UnobservedTask") && stops == 0, "real unobserved task event recorded");
            Check(!log.CrashPending, "recoverable operations do not request recovery");
            AppErrors.Watch(Task.FromException(new OutOfMemoryException(Secret)), "CriticalTask");
            Check(stops == 1 && File.ReadAllText(file).Contains("CriticalTask"), "simulated memory exhaustion requests stop with immediate log");
            Check(!offer && log.CrashPending, "critical failure defers the notice to the next start");
            log.AcknowledgeCrash();
            Check(!new ErrorJournal(log.Folder).CrashPending, "acknowledged failure is not shown again");
        }
        stops = 0;
        using (var hooks = new AppErrors(app, log, _ => { }, Stop))
        {
            for (int i = 0; i < 4; i++) _ = app.Dispatcher.BeginInvoke(new Action(() => throw new IOException()));
            await Dispatcher.Yield(DispatcherPriority.Background);
            AppErrors.Watch(Task.FromException(new InvalidOperationException()), "RepeatedStop", true);
            Check(stops == 1 && offer && log.CrashPending, "repeated dispatcher faults request only one recovery process");
            log.AcknowledgeCrash();
        }
        stops = 0;
        offer = false;
        using (var hooks = new AppErrors(app, log, _ => { }, Stop))
        {
            _ = app.Dispatcher.BeginInvoke(new Action(() => throw new NullReferenceException(Secret)));
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(stops == 1 && Read().Contains("NullReferenceException"), "unsafe dispatcher error never resumes normal work");
            var marker = Path.Combine(log.Folder, "Reffold.crash");
            Check(offer && new ErrorJournal(log.Folder).CrashPending && File.ReadAllText(marker) == "Reffold/1",
                "managed crash offers restart and persists only a fixed token");
            File.WriteAllText(marker, Secret);
            log.MarkCrash();
            log.AcknowledgeCrash();
            Check(!log.CrashPending && File.ReadAllText(marker) == Secret, "unrelated marker contents are ignored and preserved");
        }
        var path = Path.Combine(root, "личная папка & test");
        var command = CrashRecovery.Command(path);
        Check(!command.UseShellExecute && command.FileName == Environment.ProcessPath &&
            command.ArgumentList.SequenceEqual(new[]{"--recover", Environment.ProcessId.ToString(), "--library", path}) &&
            CrashRecovery.Command(null).ArgumentList.Count == 2, "only this executable and the exact library argument can be restarted");
        Check(!CrashRecovery.WaitForPrevious("bad", log) && !CrashRecovery.WaitForPrevious("0", log) &&
            !CrashRecovery.WaitForPrevious(Environment.ProcessId.ToString(), log), "invalid and self restart targets fail closed");
        var unavailable = Path.Combine(root, "not-a-directory");
        File.WriteAllText(unavailable, "keep");
        var blocked = new ErrorJournal(unavailable);
        blocked.Record("Blocked", new IOException());
        blocked.Flush();
        blocked.Record("Fatal", new InvalidOperationException(), true);
        blocked.MarkCrash();
        blocked.AcknowledgeCrash();
        Check(!blocked.CrashPending && !blocked.HasLog, "an unavailable journal cannot break recovery");
        Check(File.ReadAllText(unavailable) == "keep", "failed diagnostics never replace unrelated files or throw");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            log.Record("Locked", new IOException());
            log.Flush();
        }
        log.Record("Retry", new IOException());
        Check(Read().Contains("Retry"), "writer resumes when log is unlocked");

        var rotation = new ErrorJournal(Path.Combine(root, "rotation"));
        var label = new string('x', 3900);
        for (int i = 0; i < 260; i++)
        {
            rotation.Record(label, new IOException());
            if (i % 16 == 0) rotation.Flush();
        }
        rotation.Flush();
        var files = new DirectoryInfo(rotation.Folder).GetFiles();
        Check(files.Length == 3 && files.All(f => f.Length <= ErrorJournal.Limit), "three bounded log files after repeated rotation");
        Parallel.For(0, 1000, i => rotation.Record("Parallel", new IOException(Secret)));
        rotation.Flush();
        Check(Directory.GetFiles(rotation.Folder).SelectMany(File.ReadLines).All(line =>
            line.Contains("Reffold/") && !line.Contains(Secret)), "concurrent logging keeps whole private entries");

        var childFolder = Path.Combine(root, "child");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--fatal");
        start.ArgumentList.Add(childFolder);
        using var child = Process.Start(start)!;
        if (!child.WaitForExit(15000)) { child.Kill(); throw new TimeoutException(); }
        var fatal = File.ReadAllText(Path.Combine(childFolder, "Reffold.log"));
        Check(child.ExitCode == 73 && fatal.Contains("AppDomain.Fatal") && !fatal.Contains(Secret),
            "fatal exception on dedicated thread logged before child process termination");
        Check(new ErrorJournal(childFolder).CrashPending, "terminating AppDomain leaves a notice for the next launch");
    }
}
