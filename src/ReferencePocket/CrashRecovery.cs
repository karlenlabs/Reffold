using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace ReferencePocket;

internal static class CrashRecovery
{
    // Only the current executable and the original library are carried over.
    // Never use a command line, program or filename from a crash report.
    internal static ProcessStartInfo Command(string? library)
    {
        var exe = Environment.ProcessPath;
        if (exe == null || Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--recover");
        info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (library != null)
        {
            info.ArgumentList.Add("--library");
            info.ArgumentList.Add(library);
        }
        return info;
    }

    internal static void OfferRestart(ErrorJournal journal, string? library)
    {
        try
        {
            using var child = Process.Start(Command(library)) ?? throw new InvalidOperationException();
        }
        catch (Exception ex)
        {
            // The marker remains for the next manual launch.
            journal.Record("Recovery.Start", ex, urgent: true);
        }
    }

    internal static bool WaitForPrevious(string id, ErrorJournal journal)
    {
        if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ||
            pid <= 0 || pid == Environment.ProcessId) return false;
        try
        {
            using var previous = Process.GetProcessById(pid);
            if (previous.WaitForExit(8000)) return true;
            journal.Record("Recovery.Wait", new TimeoutException(), urgent: true);
        }
        catch (ArgumentException) { return true; } // Already exited.
        catch (Exception ex) { journal.Record("Recovery.Wait", ex, urgent: true); }
        return false;
    }
}
