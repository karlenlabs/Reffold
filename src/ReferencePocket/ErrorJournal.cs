using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace ReferencePocket;

// Keep diagnostics local. Exception messages, Data and source paths can contain
// clipboard text, OCR results, URLs and filenames. Only record method names.
internal sealed class ErrorJournal(string folder)
{
    internal const int Limit = 256 * 1024;
    private readonly Queue<string> _pending = new();
    private readonly object _disk = new();
    private bool _scheduled;
    private int _skipped;

    internal string Folder { get; } = folder;
    internal string LogPath => Path.Combine(Folder, "Reffold.log");
    private string NoticePath => Path.Combine(Folder, "Reffold.crash");
    private static ReadOnlySpan<byte> Notice => "Reffold/1"u8;

    internal void MarkCrash()
    {
        try
        {
            EnsureFolder();
            using var file = new FileStream(NoticePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(Notice);
            file.Flush(flushToDisk: true);
        }
        catch (Exception) { /* Already pending, or the journal is unavailable. */ }
    }

    private bool RegularFile(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
            (File.GetAttributes(Folder) & FileAttributes.ReparsePoint) == 0;
    }

    internal bool HasLog
    {
        get { try { return RegularFile(LogPath); } catch (Exception) { return false; } }
    }

    internal bool CrashPending
    {
        get
        {
            try
            {
                if (!RegularFile(NoticePath)) return false;
                using var file = File.OpenRead(NoticePath);
                if (file.Length != Notice.Length) return false;
                Span<byte> data = stackalloc byte[Notice.Length];
                file.ReadExactly(data);
                return data.SequenceEqual(Notice);
            }
            catch (Exception) { return false; }
        }
    }

    internal void AcknowledgeCrash()
    {
        try { if (CrashPending) File.Delete(NoticePath); }
        catch (Exception) { /* Keep the notice if the disk is read-only. */ }
    }

    internal void Record(string operation, Exception error, bool urgent = false)
    {
        try
        {
            var line = Describe(operation, error);
            if (urgent)
            {
                lock (_disk) Append(line, true);
                return;
            }
            lock (_pending)
            {
                if (_pending.Count >= 32) { _skipped++; return; }
                _pending.Enqueue(line);
                if (!_scheduled)
                    _scheduled = ThreadPool.QueueUserWorkItem(_ => Flush());
            }
        }
        catch (Exception) { /* Diagnostics must never cause a second failure. */ }
    }

    private static string Describe(string operation, Exception error)
    {
        var version = typeof(App).Assembly.GetName().Version;
        var line = new StringBuilder(512);
        line.Append($"{DateTime.UtcNow:O} Reffold/{version} .NET/{Environment.Version} pid={Environment.ProcessId} {operation}");
        for (int depth = 0; depth < 4; depth++)
        {
            line.Append($" | {error.GetType().FullName} 0x{error.HResult:X8}");
            if (error is not OutOfMemoryException)
            {
                var trace = new StackTrace(error, false);
                for (int i = 0; i < Math.Min(12, trace.FrameCount); i++)
                {
                    var method = trace.GetFrame(i)?.GetMethod();
                    if (method != null) line.Append($" > {method.DeclaringType?.FullName}.{method.Name}");
                }
            }
            if (error.InnerException == null) break;
            error = error.InnerException;
        }
        return line.ToString(0, Math.Min(4096, line.Length)).Replace('\r', ' ').Replace('\n', ' ');
    }

    internal void Flush()
    {
        lock (_disk)
        {
            while (true)
            {
                string line;
                lock (_pending)
                {
                    if (_pending.Count == 0) { _scheduled = false; return; }
                    line = _pending.Dequeue();
                    if (_skipped > 0) { line += $" | skipped={_skipped}"; _skipped = 0; }
                }
                try { Append(line, false); }
                catch (Exception) { /* A read-only folder or a full disk must not block the app. */ }
            }
        }
    }

    internal void EnsureFolder()
    {
        var directory = Directory.CreateDirectory(Folder);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Недоступная папка журнала.");
    }

    private void Append(string line, bool urgent)
    {
        EnsureFolder();
        var path = LogPath;
        var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
        var file = new FileInfo(path);
        if (file.Exists)
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return;
            if (file.Length + bytes.Length > Limit)
            {
                if (File.Exists(path + ".1")) File.Move(path + ".1", path + ".2", true);
                File.Move(path, path + ".1", true);
            }
        }
        using var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        output.Write(bytes);
        if (urgent) output.Flush(flushToDisk: true);
    }
}
