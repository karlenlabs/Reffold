using System;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using ReferencePocket;

internal static partial class SettingsTest
{
    // Use the production registration and policy logic without opening HKCU.
    private sealed class StartupValues : IStartupValues
    {
        public object? Command { get; set; }
        public object? Override;
        public bool Denied;
        public int Writes, Reads;
        public object? Approval
        {
            get
            {
                Reads++;
                return Denied ? throw new UnauthorizedAccessException() : Override;
            }
        }
        public void Register(string command) { Writes++; Command = command; }
        public void Unregister() { Writes++; Command = null; }
    }

    private static void VerifyStartupValues()
    {
        const string command = "\"C:\\Reffold Test\\Reffold.exe\"";
        var values = new StartupValues();
        StartupState Apply(bool? enable = null) => LoginStartup.Apply(values, command, enable);
        static byte[] Flag(byte code) => [code, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        var blocked = Flag(3);
        blocked[8] = 123;
        values.Override = blocked;
        Check(Apply() == StartupState.Off && values.Reads == 0, "orphan Windows approval does not register an app");
        Check(Apply(true) == StartupState.DisabledByWindows && values.Writes == 1 && (string?)values.Command == command,
            "registering with a retained Windows block reports disabled");
        Check(Apply(true) == StartupState.DisabledByWindows && values.Writes == 1,
            "repeat enable does not rewrite a blocked command");
        Check(Apply(false) == StartupState.Off && values.Command == null && values.Writes == 2 &&
            ReferenceEquals(values.Override, blocked) && blocked[0] == 3 && blocked[8] == 123,
            "removal keeps the Windows decision intact");
        values.Command = command.ToUpperInvariant();
        values.Override = null;
        Check(Apply() == StartupState.On, "same path ignoring case with no Windows override");
        foreach (byte code in new byte[] { 2, 6, 3, 7 })
        {
            values.Override = Flag(code);
            Check(Apply() == (code is 2 or 6 ? StartupState.On : StartupState.DisabledByWindows),
                $"StartupApproved code {code:X2}");
        }
        foreach (var (name, data) in new (string, object)[] {
            ("empty", Array.Empty<byte>()), ("truncated", new byte[] {2}), ("long", new byte[13]),
            ("unknown flag", Flag(9)), ("string", "02"), ("integer", 3),
            ("unknown high bits", new byte[] {2,1,0,0,0,0,0,0,0,0,0,0}) })
        {
            values.Override = data;
            Check(Apply() == StartupState.ApprovalUnknown, "unknown approval for " + name);
        }
        values.Denied = true;
        Check(Apply() == StartupState.ApprovalUnknown && values.Writes == 2, "approval read denied never reports enabled");
        Check(Apply(false) == StartupState.Off, "explicit unregister works when approval cannot be read");
        var reads = values.Reads;
        foreach (object other in new object[] { "\"D:\\Reffold.exe\"", command + " --library other", 123 })
        {
            values.Command = other;
            Check(Apply() == StartupState.OtherCopy && Apply(false) == StartupState.OtherCopy &&
                Apply(true) == StartupState.OtherCopy && values.Reads == reads && values.Writes == 3 &&
                Equals(values.Command, other), "foreign or invalid command protected " + other.GetType().Name);
        }
    }

    private static async Task VerifyStartupView(SettingsWindow view, FakeStartup login, Func<string, Task> render)
    {
        var activated = typeof(Window).GetMethod("OnActivated", BindingFlags.NonPublic | BindingFlags.Instance)!;
        void ReturnToSettings(StartupState state)
        {
            login.State = state;
            activated.Invoke(view, [EventArgs.Empty]);
        }
        var writes = login.Writes;
        ReturnToSettings(StartupState.DisabledByWindows);
        Check(!view.StartupToggle.IsEnabled && view.StartupToggle.IsChecked == false &&
            view.StartupActions.IsVisible && view.StartupHint.Text.Contains("Отключено в Windows") &&
            AutomationProperties.GetHelpText(view.StartupToggle) == view.StartupHint.Text,
            "Windows block is visible, accessible and switch is off");
        await render("startup-blocked");
        double normalHeight = view.MaxHeight;
        view.MaxHeight = 430;
        await render("startup-short");
        view.SettingsScroll.ScrollToBottom();
        await render("startup-blocked-end");
        Check(view.SettingsScroll.VerticalOffset > 0 &&
            view.StartupToggle.TranslatePoint(new Point(), view).Y > 50 &&
            view.RemoveStartup.TranslatePoint(new Point(0, view.RemoveStartup.ActualHeight), view).Y < view.ActualHeight - 30,
            "blocked startup actions reachable on short display");
        view.MaxHeight = normalHeight;
        ReturnToSettings(StartupState.On);
        Check(view.StartupToggle.IsEnabled && view.StartupToggle.IsChecked == true &&
            view.StartupActions.Visibility == Visibility.Collapsed, "return from Windows reflects re-enable");
        ReturnToSettings(StartupState.OtherCopy);
        Check(!view.StartupToggle.IsEnabled && !view.StartupActions.IsVisible &&
            view.StartupHint.Text.Contains("другая копия"), "no remove action for another copy");
        ReturnToSettings(StartupState.ApprovalUnknown);
        Check(view.StartupToggle.IsChecked == false && !view.StartupToggle.IsEnabled &&
            view.StartupActions.IsVisible && view.StartupHint.Text.Contains("Проверь"), "unknown approval shown separately");
        ReturnToSettings(StartupState.DisabledByWindows);
        Check(login.Writes == writes, "activation never writes startup preferences");
        login.RejectWrite = true;
        view.RemoveStartup.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(view.StartupHint.Text.Contains("Не удалось") && view.StartupHint.Text.Contains("Отключено в Windows") &&
            view.StartupActions.IsVisible && !view.StartupToggle.IsEnabled, "failed removal preserves the Windows block");
        login.RejectWrite = false;
        view.RemoveStartup.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(login.Writes == writes + 2 && login.State == StartupState.Off && view.StartupToggle.IsEnabled &&
            view.StartupToggle.IsChecked == false && !view.StartupActions.IsVisible, "explicit removal returns to opt-in");
        view.SettingsScroll.ScrollToHome();
    }
}
