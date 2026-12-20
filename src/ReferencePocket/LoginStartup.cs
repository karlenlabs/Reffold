using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace ReferencePocket;

internal enum StartupState { Off, On, DisabledByWindows, ApprovalUnknown, OtherCopy, Unavailable }

internal interface ILoginStartup
{
    StartupState Read();
    StartupState Set(bool enabled);
}

internal interface IStartupValues
{
    object? Command { get; }
    object? Approval { get; }
    void Register(string command);
    void Unregister();
}

// Only the named value belonging to this copy can be removed. Never change
// another installation or Windows' separate StartupApproved policy.
internal sealed class LoginStartup : ILoginStartup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Name = "ReferencePocket";
    private readonly string? _exe = Environment.ProcessPath;

    private sealed class WindowsValues(RegistryKey run) : IStartupValues
    {
        public object? Command => run.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        public void Register(string command) => run.SetValue(Name, command, RegistryValueKind.String);
        public void Unregister() => run.DeleteValue(Name, throwOnMissingValue: false);

        public object? Approval
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(Approved, writable: false);
                var value = key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                // REG_NONE can also be returned as byte[]. Only accept REG_BINARY.
                if (value is byte[] && key!.GetValueKind(Name) != RegistryValueKind.Binary)
                    return RegistryValueKind.Unknown;
                return value;
            }
        }
    }

    public StartupState Read() => Access(null);
    public StartupState Set(bool enabled) => Access(enabled);

    private StartupState Access(bool? enabled)
    {
        if (_exe == null || _exe.Length > 258 ||
            string.Equals(Path.GetFileName(_exe), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            return StartupState.Unavailable;
        try
        {
            using var key = enabled == true
                ? Registry.CurrentUser.CreateSubKey(Run)
                : Registry.CurrentUser.OpenSubKey(Run, writable: enabled.HasValue);
            if (key == null) return enabled == true ? StartupState.Unavailable : StartupState.Off;
            return Apply(new WindowsValues(key), "\"" + _exe + "\"", enabled);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            AppErrors.Record(ex);
            return StartupState.Unavailable;
        }
    }

    internal static StartupState Apply(IStartupValues values, string command, bool? enabled)
    {
        StartupState Registration() => values.Command switch
        {
            null => StartupState.Off,
            string current when string.Equals(current, command, StringComparison.OrdinalIgnoreCase) => StartupState.On,
            _ => StartupState.OtherCopy
        };

        var state = Registration();
        if (enabled == true && state == StartupState.Off)
        {
            values.Register(command);
            state = Registration();
        }
        else if (enabled == false && state == StartupState.On)
        {
            values.Unregister();
            state = Registration();
        }
        if (state != StartupState.On) return state;

        try
        {
            // Observed Explorer format: a DWORD followed by a FILETIME.
            // An absent override is normal. Fail visibly on unfamiliar data.
            return values.Approval switch
            {
                null => StartupState.On,
                byte[] { Length: 12 } bytes when bytes is [2 or 6, 0, 0, 0, ..] => StartupState.On,
                byte[] { Length: 12 } bytes when bytes is [3 or 7, 0, 0, 0, ..] => StartupState.DisabledByWindows,
                _ => StartupState.ApprovalUnknown
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            AppErrors.Record(ex);
            return StartupState.ApprovalUnknown;
        }
    }
}
