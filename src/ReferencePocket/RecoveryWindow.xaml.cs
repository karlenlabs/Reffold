using System;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ReferencePocket;

internal partial class RecoveryWindow : Window
{
    private readonly ErrorJournal _journal;

    internal RecoveryWindow(ErrorJournal journal, bool immediate)
    {
        _journal = journal;
        InitializeComponent();
        // Keep this window independent of the user's settings and collection.
        Resources.MergedDictionaries.Add(new SkinResources(TaskbarSkin.Graphite));
        if (!immediate)
        {
            Heading.Text = "Предыдущий сеанс прервался";
            Explanation.Text = "Reffold закрылся из-за ошибки. После запуска проверь, сохранилось ли последнее действие.";
            ResumeButton.Content = "Продолжить";
        }
        if (!journal.HasLog) LogUnavailable();
    }

    private void Resume(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Dismiss(object sender, RoutedEventArgs e) => DialogResult = false;

    private void LogUnavailable()
    {
        LogButton.IsEnabled = false;
        LogStatus.Text = "Журнал ошибок недоступен.";
        LogStatus.Visibility = Visibility.Visible;
    }

    private void OpenLog(object sender, RoutedEventArgs e)
    {
        if (!_journal.HasLog) { LogUnavailable(); return; }
        try
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
                { UseShellExecute = false };
            info.ArgumentList.Add(_journal.LogPath);
            using var editor = Process.Start(info) ?? throw new InvalidOperationException();
        }
        catch (Exception)
        {
            LogStatus.Text = "Не удалось открыть журнал в Блокноте.";
            LogStatus.Visibility = Visibility.Visible;
        }
    }
}
