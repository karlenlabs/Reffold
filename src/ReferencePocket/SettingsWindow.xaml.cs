using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ReferencePocket;

internal partial class SettingsWindow : Window
{
    private readonly TaskbarPocket _pocket;
    private readonly PocketSettings _settings;
    private readonly ILoginStartup _startup;
    private bool _sync;
    private bool _skinError, _behaviorError, _layoutError, _iconError;

    internal SettingsWindow(TaskbarPocket pocket, ILoginStartup startup)
    {
        _pocket = pocket;
        _settings = pocket.Settings;
        _startup = startup;
        InitializeComponent();
        FitWorkArea();
        foreach (var skin in Enum.GetValues<TaskbarSkin>())
        {
            var palette = new SkinResources(skin);
            var choice = new RadioButton
            {
                Content = skin.ToString(), Style = (Style)FindResource("SkinCard"),
                Background = (Brush)palette["StripBrush"], Foreground = (Brush)palette["InkBrush"],
                Tag = palette["PocketIcon"], FontWeight = FontWeights.SemiBold
            };
            AutomationProperties.SetAutomationId(choice, "Skin" + skin);
            choice.Checked += (_, _) =>
            {
                if (_sync) return;
                _skinError = !_pocket.ChooseSkin(skin);
                UpdateStatus();
            };
            Skins.Children.Add(choice);
        }
        foreach (var icon in Enum.GetValues<PocketIcon>())
        {
            string name = icon == PocketIcon.LiquidGlass ? "Liquid Glass" : icon.ToString();
            var choice = new RadioButton
            {
                Content = name, Tag = PocketArtwork.Image(icon), Style = (Style)FindResource("IconChoice"),
                ToolTip = $"{name} · Выбрать независимо от скина"
            };
            AutomationProperties.SetAutomationId(choice, "Icon" + icon);
            void ChooseIcon(object sender, RoutedEventArgs args)
            {
                if (_sync || (!_settings.SyncIcon && _settings.ManualIcon == icon && !_iconError)) return;
                bool wasSynced = _settings.SyncIcon;
                _iconError = !_settings.SetIcon(false, icon);
                if (wasSynced) SlideSwitch(SyncIconToggle);
                UpdateStatus();
            }
            choice.Checked += ChooseIcon;
            choice.Click += ChooseIcon;
            Icons.Children.Add(choice);
        }
        foreach (int delay in PocketSettings.Delays)
        {
            var button = new RadioButton { Content = $"{delay / 1000d:0.#} с", Tag = delay };
            AutomationProperties.SetAutomationId(button, "Delay" + delay);
            button.Checked += BehaviorClick;
            Delays.Children.Add(button);
        }
        foreach (var size in new[] { "Мелкие", "Средние", "Крупные" })
        {
            var button = new RadioButton { Content = size, Tag = Sizes.Children.Count };
            AutomationProperties.SetAutomationId(button, "Size" + button.Tag);
            button.Checked += LayoutClick;
            Sizes.Children.Add(button);
        }
        _pocket.SkinChanged += ReadSkin;
        _settings.IconChanged += ReadIcon;
        _settings.BehaviorChanged += ReadOptions;
        _settings.LayoutChanged += ReadOptions;
        SystemParameters.StaticPropertyChanged += SystemChanged;
        Activated += (_, _) => ReadStartup(_startup.Read());
        Closed += (_, _) =>
        {
            _pocket.SkinChanged -= ReadSkin;
            _settings.IconChanged -= ReadIcon;
            _settings.BehaviorChanged -= ReadOptions;
            _settings.LayoutChanged -= ReadOptions;
            SystemParameters.StaticPropertyChanged -= SystemChanged;
        };
        ReadSkin(_pocket.Skin);
        ReadOptions();
        ReadStartup(_startup.Read());
        UpdateStatus();
    }

    private void ReadSkin(TaskbarSkin skin)
    {
        _sync = true;
        ((RadioButton)Skins.Children[(int)skin]).IsChecked = true;
        _sync = false;
        ReadIcon();
    }

    private void ReadIcon()
    {
        _sync = true;
        SyncIconToggle.IsChecked = _settings.SyncIcon;
        ((RadioButton)Icons.Children[(int)_pocket.Icon]).IsChecked = true;
        _sync = false;
        ShowIconChoice();
    }

    // While synchronized the skin decides; the row of six icons only matters for a manual choice.
    private void ShowIconChoice()
    {
        bool synced = _settings.SyncIcon;
        Icons.Visibility = synced ? Visibility.Collapsed : Visibility.Visible;
        var icon = _pocket.Icon;
        IconSyncHint.Text = $"Сейчас: {(icon == PocketIcon.LiquidGlass ? "Liquid Glass" : icon.ToString())}, как у скина. " +
            "Выключи синхронизацию, чтобы выбрать вручную.";
        IconSyncHint.Visibility = synced ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncIconClick(object sender, RoutedEventArgs e)
    {
        _iconError = !_settings.SetIcon(SyncIconToggle.IsChecked == true, _settings.ManualIcon ?? _pocket.Icon);
        SlideSwitch(sender);
        ShowIconChoice();
        UpdateStatus();
    }

    private void SystemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) ReadOptions();
        if (e.PropertyName == nameof(SystemParameters.WorkArea)) FitWorkArea();
    }

    private IntPtr _anchor;

    internal void PresentOn(IntPtr anchor)
    {
        _anchor = anchor;
        FitWorkArea();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        UpdateLayout();
        Native.CenterSettings(this, anchor);
        Activate();
    }

    private void FitWorkArea()
    {
        bool anchored = Native.TryWorkArea(_anchor, out var work, out var scale);
        MaxHeight = anchored ? work.Height / scale : SystemParameters.WorkArea.Height;
        MaxWidth = anchored ? work.Width / scale : SystemParameters.WorkArea.Width;
        bool shortScreen = MaxHeight < 850;
        Resources["HeadingSpace"] = new Thickness(0,0,0,shortScreen ? 7 : 12);
        Resources["DividerSpace"] = shortScreen ? new Thickness(0,9,0,8) : new Thickness(0,18,0,15);
    }

    private void ReadOptions()
    {
        _sync = true;
        var options = _settings.Options;
        PreviewToggle.IsChecked = options.Preview;
        PreviewHint.Text = options.Preview ? "До четырёх последних кадров над карманом." : "Вставка по Ctrl+V над карманом остаётся доступной.";
        DelayRow.IsEnabled = options.Preview;
        DelayRow.Opacity = options.Preview ? 1 : .5;
        Delays.Children.OfType<RadioButton>().First(b => (int)b.Tag == options.Delay).IsChecked = true;
        ((RadioButton)Sizes.Children[_settings.SizeIndex]).IsChecked = true;
        MasonryToggle.IsChecked = _settings.Masonry;
        GridHint.Text = _settings.Masonry ? "Карточки разной высоты заполняют колонки." : "Карточки одной высоты выстроены в сетку.";
        MotionToggle.IsEnabled = SystemParameters.ClientAreaAnimation;
        MotionToggle.IsChecked = _settings.Animate;
        if (!_settings.Animate)
            foreach (var toggle in new[] { SyncIconToggle, PreviewToggle, MotionToggle, MasonryToggle, StartupToggle })
                if (toggle.IsLoaded && toggle.Template?.FindName("Handle", toggle) is Grid knob)
                    knob.RenderTransform = Transform.Identity;
        MotionHint.Text = !SystemParameters.ClientAreaAnimation ? "Анимации отключены в Windows." :
            options.Animations ? "Плавные переходы в кармане, ленте и галерее." : "Галочка сохранения появится без анимации.";
        _sync = false;
    }

    private void SlideSwitch(object sender)
    {
        if (sender is not CheckBox { IsLoaded: true } toggle || toggle.Template?.FindName("Handle", toggle) is not Grid knob ||
            VisualTreeHelper.GetParent(knob) is not Border track)
            return;
        if (!_settings.Animate || InputManager.Current.MostRecentInputDevice is not MouseDevice || toggle.AreAnyTouchesOver)
        {
            knob.RenderTransform = Transform.Identity;
            return;
        }

        // Alignment already points to the new stop. Include any unfinished travel.
        double distance = track.ActualWidth - track.Padding.Left - track.Padding.Right -
            track.BorderThickness.Left - track.BorderThickness.Right - knob.ActualWidth;
        double start = knob.RenderTransform.Value.OffsetX + (toggle.IsChecked == true ? -distance : distance);
        var slide = new TranslateTransform(start,0);
        knob.RenderTransform = slide;
        var animation = UiMotion.Transition(start,0,135,FillBehavior.HoldEnd);
        animation.Completed += (_, _) =>
        {
            if (knob.RenderTransform == slide) knob.RenderTransform = Transform.Identity;
        };
        slide.BeginAnimation(TranslateTransform.XProperty,animation);
    }

    private void BehaviorClick(object sender, RoutedEventArgs e)
    {
        if (_sync) return;
        int delay = sender is RadioButton radio ? (int)radio.Tag : _settings.Options.Delay;
        _behaviorError = !_settings.SetBehavior(new(PreviewToggle.IsChecked == true, delay, sender == MotionToggle ? MotionToggle.IsChecked == true : _settings.Options.Animations));
        SlideSwitch(sender);
        UpdateStatus();
    }

    private void LayoutClick(object sender, RoutedEventArgs e)
    {
        if (_sync) return;
        int size = sender is RadioButton radio ? (int)radio.Tag : _settings.SizeIndex;
        _layoutError = !_settings.SetLayout(size, MasonryToggle.IsChecked == true);
        SlideSwitch(sender);
        UpdateStatus();
    }

    private void UpdateStatus() => Status.Text = _skinError || _behaviorError || _layoutError || _iconError
        ? "Часть изменений действует только до перезапуска. Проверь доступ к папке настроек."
        : "Изменения сохраняются автоматически.";

    private void StartupClick(object sender, RoutedEventArgs e)
    {
        if (StartupToggle.IsEnabled) ChangeStartup(StartupToggle.IsChecked == true);
    }

    private void RemoveStartupClick(object sender, RoutedEventArgs e) => ChangeStartup(false);

    private void ChangeStartup(bool enabled)
    {
        bool fromToggle = StartupToggle.IsEnabled;
        var state = _startup.Set(enabled);
        if (state == StartupState.Unavailable) state = _startup.Read();
        ReadStartup(state);
        if (fromToggle && StartupToggle.IsEnabled && enabled == (state == StartupState.On))
            SlideSwitch(StartupToggle);
        bool registered = state is StartupState.On or StartupState.DisabledByWindows or StartupState.ApprovalUnknown;
        if (enabled ? state == StartupState.Off : registered)
            SetStartupHint("Не удалось изменить запуск с Windows. " + StartupHint.Text);
    }

    private void OpenStartupSettings(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            AppErrors.Record(ex);
            SetStartupHint("Открой Диспетчер задач (Ctrl + Shift + Esc) → Автозагрузка и найди Reffold.");
        }
    }

    private void SetStartupHint(string text)
    {
        StartupHint.Text = text;
        AutomationProperties.SetHelpText(StartupToggle, text);
    }

    private void ReadStartup(StartupState state)
    {
        StartupToggle.IsChecked = state == StartupState.On;
        StartupToggle.IsEnabled = state is StartupState.On or StartupState.Off;
        StartupActions.Visibility = state is StartupState.DisabledByWindows or StartupState.ApprovalUnknown
            ? Visibility.Visible : Visibility.Collapsed;
        SetStartupHint(state switch
        {
            StartupState.DisabledByWindows => "Отключено в Windows. Включи Reffold в разделе «Автозагрузка».",
            StartupState.ApprovalUnknown => "Reffold добавлен в автозагрузку. Проверь в Windows, разрешён ли запуск.",
            StartupState.OtherCopy => "В автозапуске уже зарегистрирована другая копия.",
            StartupState.Unavailable => "Нет доступа к настройке автозапуска.",
            _ => "Показывать Reffold на панели задач при входе в систему."
        });
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
