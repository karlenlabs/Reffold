using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ReferencePocket;

internal sealed class AppErrors : IDisposable
{
    private static volatile AppErrors? _current;
    private readonly Application _app;
    private readonly Action<string> _report;
    private readonly Action<bool> _shutdown;
    private readonly ErrorJournal _log;
    private long _lastNotice, _firstFault;
    private int _faults, _stopping;

    internal AppErrors(Application app, ErrorJournal log, Action<string> report, Action<bool> shutdown)
    {
        _app = app;
        _log = log;
        _report = report;
        _shutdown = shutdown;
        _current = this;
        app.DispatcherUnhandledException += OnDispatcher;
        AppDomain.CurrentDomain.UnhandledException += OnFatal;
        TaskScheduler.UnobservedTaskException += OnUnobserved;
    }

    internal static string? OpenFolder()
    {
        var log = _current?._log;
        if (log == null) return null;
        log.EnsureFolder();
        return log.Folder;
    }

    internal static void Record(Exception error, [CallerMemberName] string operation = "") =>
        _current?._log.Record(operation, error);

    private static bool Critical(Exception error)
    {
        if (error is OutOfMemoryException or AccessViolationException or StackOverflowException
            or BadImageFormatException or TypeInitializationException) return true;
        if (error is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
                if (Critical(inner)) return true;
            return false;
        }
        return error.InnerException != null && Critical(error.InnerException);
    }

    // An isolated task can fail independently of the rest of the UI.
    internal static void Watch(Task task, string operation, bool stopOnFailure = false)
    {
        if (!task.IsCompletedSuccessfully) _ = ObserveAsync(task, operation, stopOnFailure);
    }

    private static async Task ObserveAsync(Task task, string operation, bool stopOnFailure)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) when (task.IsCanceled) { }
        catch (Exception ex)
        {
            var errors = _current;
            if (errors == null) return;
            errors.Handle(task.Exception ?? ex, operation, stopOnFailure);
        }
    }

    private void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        Handle(e.Exception, "UnobservedTask", false);
    }

    private void OnFatal(object sender, UnhandledExceptionEventArgs e)
    {
        // The runtime may be terminating. No dispatcher or UI work here.
        if (e.IsTerminating) _log.MarkCrash();
        if (e.ExceptionObject is Exception error) _log.Record("AppDomain.Fatal", error, urgent: true);
    }

    private void OnDispatcher(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (Volatile.Read(ref _stopping) != 0) return;
        if (e.Exception is OperationCanceledException) { e.Handled = true; return; }
        // Outside a known task boundary only tolerate transient operation failures.
        var now = Environment.TickCount64;
        if (_faults == 0 || now - _firstFault >= 5000) { _firstFault = now; _faults = 0; }
        bool transient = e.Exception is IOException or UnauthorizedAccessException or COMException or Win32Exception;
        Handle(e.Exception, "Dispatcher", !transient || ++_faults > 3);
        e.Handled = true;
    }

    private void Handle(Exception error, string operation, bool stop)
    {
        bool critical = Critical(error);
        stop |= critical;
        _log.Record(operation, error, urgent: stop);
        var dispatcher = _app.Dispatcher;
        if (stop)
        {
            if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
            _log.MarkCrash();
            if (dispatcher.HasShutdownStarted) return;
            if (dispatcher.CheckAccess()) _shutdown(!critical);
            else dispatcher.BeginInvoke(DispatcherPriority.Send, () => _shutdown(!critical));
            return;
        }
        if (dispatcher.HasShutdownStarted) return;
        long now = Environment.TickCount64;
        long last = Volatile.Read(ref _lastNotice);
        if ((last != 0 && now - last < 4000) || Interlocked.CompareExchange(ref _lastNotice, now, last) != last) return;
        dispatcher.BeginInvoke(() =>
        {
            if (Volatile.Read(ref _stopping) != 0) return;
            try { _report("Не удалось выполнить действие. Повтори попытку."); }
            catch (Exception ex) { _log.Record("ReportError", ex); }
        });
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _stopping, 1);
        _app.DispatcherUnhandledException -= OnDispatcher;
        AppDomain.CurrentDomain.UnhandledException -= OnFatal;
        TaskScheduler.UnobservedTaskException -= OnUnobserved;
        _current = null;
        _log.Flush();
    }
}
