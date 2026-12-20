using System;
using System.Text.Json;
using System.Windows;

namespace ReferencePocket;

internal sealed record Behavior(bool Preview = true, int Delay = 400, bool Animations = true);

internal sealed class PocketSettings
{
    internal static ReadOnlySpan<int> Delays => [200, 400, 700, 1000];

    private readonly PreferenceFile _behavior;
    private readonly PreferenceFile _layout;
    private readonly PreferenceFile _icon;

    internal Behavior Options { get; private set; } = new();
    internal bool Animate => Options.Animations && SystemParameters.ClientAreaAnimation;
    internal int SizeIndex { get; private set; } = 1;
    internal bool Masonry { get; private set; }
    internal event Action? BehaviorChanged;
    internal event Action? LayoutChanged;
    internal event Action? IconChanged;
    internal bool SyncIcon { get; private set; } = true;
    internal PocketIcon? ManualIcon { get; private set; }

    internal PocketIcon IconFor(TaskbarSkin skin) =>
        !SyncIcon && ManualIcon is { } icon ? icon : PocketArtwork.DefaultFor(skin);

    internal PocketSettings(string? directory = null)
    {
        _behavior = new PreferenceFile("behavior.json", directory);
        _layout = new PreferenceFile("gallery.txt", directory);
        _icon = new PreferenceFile("icon.txt", directory);
        if (_icon.Read().Split(' ') is [var sync, var icon] && sync is "auto" or "manual" &&
            Enum.TryParse<PocketIcon>(icon, out var selected) && Enum.IsDefined(selected) && selected.ToString() == icon)
        {
            ManualIcon = selected;
            SyncIcon = sync == "auto";
        }
        var json = _behavior.Read();
        if (json.Length > 0)
        {
            try
            {
                if (JsonSerializer.Deserialize<Behavior>(json) is { } saved)
                    Options = saved with { Delay = ValidDelay(saved.Delay) };
            }
            catch (JsonException ex) { AppErrors.Record(ex, "Settings.Read"); }
        }
        if (_layout.Read().Split(' ') is [var size, var mode] && mode is "grid" or "masonry" &&
            int.TryParse(size, out var index) && index is >= 0 and <= 2)
        {
            SizeIndex = index;
            Masonry = mode == "masonry";
        }
    }

    private static int ValidDelay(int value) => Delays.Contains(value) ? value : 400;

    internal bool SetIcon(bool sync, PocketIcon manual)
    {
        if (!Enum.IsDefined(manual)) throw new ArgumentOutOfRangeException(nameof(manual));
        SyncIcon = sync;
        ManualIcon = manual;
        var saved = _icon.Write($"{(sync ? "auto" : "manual")} {manual}");
        IconChanged?.Invoke();
        return saved;
    }

    internal bool SetBehavior(Behavior next)
    {
        Options = next with { Delay = ValidDelay(next.Delay) };
        var saved = _behavior.Write(JsonSerializer.Serialize(Options));
        BehaviorChanged?.Invoke();
        return saved;
    }

    internal bool SetLayout(int sizeIndex, bool masonry)
    {
        SizeIndex = Math.Clamp(sizeIndex, 0, 2);
        Masonry = masonry;
        var saved = _layout.Write($"{SizeIndex} {(Masonry ? "masonry" : "grid")}");
        LayoutChanged?.Invoke();
        return saved;
    }
}
