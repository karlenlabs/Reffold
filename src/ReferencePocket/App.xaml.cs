using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ReferencePocket;

public partial class App : Application
{
    public const string ProductName = "Reffold";
    private AppErrors? _errors;

    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _analyzer = new(1, 1);
    private readonly CancellationTokenSource _startup = new();
    private int _scanned;
    private Mutex? _instance;
    private LibraryStore _store = null!;
    private TaskbarPocket? _pocket;
    private PreviewWindow? _preview;
    private GalleryWindow? _gallery;
    private SettingsWindow? _settingsWindow;
    private IdleMemory? _memory;
    private int _captures;
    private string? _latest;
    private bool _exiting;
    private bool _indexing, _stopIndex;
    private string? _progress;

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReferencePocket");
            bool recovering = e.Args is ["--recover", _, ..];
            var args = recovering ? e.Args[2..] : e.Args;
            if (args is not ([] or ["--library", _]) || (args.Length == 2 && string.IsNullOrWhiteSpace(args[1])))
            {
                Shutdown(1);
                return;
            }
            bool isolated = args.Length == 2;
            var root = isolated ? Path.GetFullPath(args[1]) : Path.Combine(home, "Library");
            var journal = new ErrorJournal(isolated ? Path.Combine(root, ".logs") : Path.Combine(home, "logs"));
            if (recovering && !CrashRecovery.WaitForPrevious(e.Args[1], journal))
            {
                Shutdown(1);
                return;
            }
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.TrimEnd('\\').ToUpperInvariant())));
            _instance = new Mutex(initiallyOwned: true, $@"Local\ReferencePocket-{name}", out var first);
            if (!first)
            {
                _instance.Dispose();
                _instance = null;
                Shutdown();
                return;
            }
            // Until the user opts in there are no taskbar hooks, collection
            // workers or error handlers capable of launching another helper.
            if (recovering || journal.CrashPending)
            {
                bool resume;
                try { resume = new RecoveryWindow(journal, recovering).ShowDialog() == true; }
                catch (Exception ex)
                {
                    journal.Record("Recovery.Dialog", ex, urgent: true);
                    // A broken template must not keep the library inaccessible.
                    resume = MessageBox.Show("В прошлый раз Reffold закрылся из-за ошибки. Запустить снова?",
                        ProductName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                        == MessageBoxResult.Yes;
                }
                journal.AcknowledgeCrash();
                if (!resume)
                {
                    Shutdown();
                    return;
                }
            }
            _errors = new AppErrors(this, journal, message => { if (!_exiting) Report(message); }, offer =>
            {
                if (_exiting) return;
                _exiting = true;
                if (offer) CrashRecovery.OfferRestart(journal, isolated ? root : null);
                Shutdown(1);
            });
            base.OnStartup(e);
            _store = new LibraryStore(root);
            _store.BackupFailed += () => Dispatcher.BeginInvoke(() =>
            {
                if (!_exiting) Report("Кадр сохранён, но копию описания обновить не удалось");
            });
            _pocket = new TaskbarPocket(Dispatcher);
            _memory = new IdleMemory(() => _store.IsLoading || _indexing || _queued.Count != 0 || _captures != 0 ||
                _drops.CurrentCount == 0 || _pocket.IsInteracting || _gallery?.IsWorking == true ||
                _preview?.IsWorking == true);
            _pocket.HoverChanged += FirstHover;
            _pocket.GalleryRequested += OpenGallery;
            _pocket.SettingsRequested += OpenSettings;
            _pocket.PasteRequested += () => AppErrors.Watch(CaptureAsync(), nameof(CaptureAsync));
            _pocket.ImagesDropped += (paths, bitmap) => AppErrors.Watch(ImportDropAsync(paths, bitmap), nameof(ImportDropAsync));
            _pocket.ExitRequested += ExitPocket;
            _pocket.Start();
            AppErrors.Watch(LoadCollectionAsync(), nameof(LoadCollectionAsync), stopOnFailure: true);
            ConnectSkin(_pocket);
            AppErrors.Watch(Task.Run(GalleryWindow.CleanOldTransfers), nameof(GalleryWindow.CleanOldTransfers));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            AppErrors.Record(ex);
            MessageBox.Show($"Не удалось запустить {ProductName}.\n\n{ex.Message}",
                ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task LoadCollectionAsync()
    {
        try
        {
            await _store.LoadInitialAsync(_startup.Token, count =>
                Dispatcher.BeginInvoke(() =>
                {
                    if (_exiting || !_store.IsLoading || count <= _scanned) return;
                    _scanned = count;
                    _gallery?.ShowLoadProgress(count);
                }, System.Windows.Threading.DispatcherPriority.Background));
        }
        catch (OperationCanceledException) when (_exiting) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or AggregateException)
        {
            if (_exiting) return;
            AppErrors.Record(ex);
            _exiting = true;
            MessageBox.Show($"Не удалось открыть коллекцию.\n\n{ex.GetBaseException().Message}",
                ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        if (_exiting) return;
        var entries = _store.Snapshot();
        Refresh(entries);
        if (_store.UnreadableCount > 0) Report("Есть недоступные кадры");
        else if (_store.RestoredCount > 0) Report($"Восстановлено описаний · {_store.RestoredCount}", success: true);
        AppErrors.Watch(ProtectCollectionAsync(entries), nameof(ProtectCollectionAsync));
        AppErrors.Watch(IndexCollectionAsync(onlyMissing: true, entries), nameof(IndexCollectionAsync));
        _memory?.Request();
    }

    private async Task ProtectCollectionAsync(ReferenceEntry[] entries)
    {
        try
        {
            int failed = await _store.EnsureBackupsAsync(entries, _startup.Token);
            if (!_exiting && failed > 0) Report($"Не удалось создать копии описаний · {failed}");
            if (entries.Any(e => e.PixelHash == null))
            {
                await Task.Delay(2000, _startup.Token);
                await _store.BackfillPixelHashesAsync(entries, () =>
                    _captures != 0 || _indexing || _queued.Count != 0 || _drops.CurrentCount == 0 ||
                    _pocket?.IsInteracting == true || _settingsWindow?.IsVisible == true ||
                    _gallery?.IsVisible == true || _gallery?.IsWorking == true ||
                    _preview?.IsVisible == true || _preview?.IsWorking == true, _startup.Token);
            }
        }
        catch (OperationCanceledException) when (_exiting) { }
    }

    internal void ConnectSkin(TaskbarPocket pocket)
    {
        var dictionaries = Resources.MergedDictionaries;
        var index = dictionaries.Count;
        dictionaries.Add(new SkinResources(pocket.Skin, pocket.Icon));
        pocket.SkinChanged += skin =>
        {
            dictionaries[index] = new SkinResources(skin, pocket.Icon);
        };
        pocket.Settings.IconChanged += () => dictionaries[index]["PocketIcon"] = PocketArtwork.Image(pocket.Icon);
    }

    private void FirstHover(bool hovering)
    {
        if (!hovering || _pocket?.Settings.Options.Preview != true) return;
        // Let the taskbar hook arm Ctrl+V before loading the preview template.
        Dispatcher.BeginInvoke(() =>
        {
            if (_exiting || _preview != null || _pocket is not { IsHovered: true, Settings.Options.Preview: true }) return;
            _pocket.HoverChanged -= FirstHover;
            _preview = new PreviewWindow(_pocket, _store, OpenGallery);
            _memory?.Watch(_preview);
            _preview.UpdateEntries(_store.IsLoading ? [] : ActiveEntries(_store.Snapshot()));
            _preview.OnHover(true);
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OpenSettings() => ShowSettings(_pocket?.Taskbar ?? IntPtr.Zero);

    private void ShowSettings(IntPtr anchor)
    {
        if (_exiting || _pocket == null) return;
        _preview?.Dismiss();
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(_pocket, new LoginStartup());
            _memory?.Watch(_settingsWindow);
            _settingsWindow.Closed += (_, _) => { _settingsWindow = null; _memory?.Request(); };
        }
        _settingsWindow.PresentOn(anchor);
    }

    private void OpenGallery()
    {
        _preview?.Dismiss();
        var taskbar = _pocket?.Taskbar ?? IntPtr.Zero;
        if (_gallery is { IsVisible: true })
        {
            _gallery.PresentOn(taskbar);
            return;
        }
        if (_gallery is null)
        {
            _gallery = new GalleryWindow(_store, taskbar, preferences: _pocket?.Settings);
            _memory?.Watch(_gallery);
            _gallery.SettingsRequested += () => ShowSettings(new System.Windows.Interop.WindowInteropHelper(_gallery).Handle);
            _gallery.PasteRequested += () => AppErrors.Watch(CaptureAsync(), nameof(CaptureAsync));
            _gallery.EntryUpdated += ApplyEntry;
            _gallery.CollectionChanged += Refresh;
            _gallery.AnalysisRequested += id => AppErrors.Watch(AnalyzeAsync(id), nameof(AnalyzeAsync));
            _gallery.VisualRequested += id => AppErrors.Watch(AnalyzeAsync(id, reuseText: true), nameof(AnalyzeAsync));
            _gallery.IndexRequested += () => AppErrors.Watch(IndexCollectionAsync(onlyMissing: false), nameof(IndexCollectionAsync));
            _gallery.StopIndexRequested += () => _stopIndex = true;
            _gallery.IndexProgress(_progress);
            _gallery.SetImportFailures(_pendingFailures);
            _pendingFailures = [];
        }
        _gallery.UpdateEntries(_store.IsLoading ? [] : _store.Snapshot());
        _gallery.PresentOn(taskbar);
        if (_store.IsLoading) _gallery.ShowLoadProgress(_scanned);
    }

    private IReadOnlyList<ImportFailure> _pendingFailures = [];
    private readonly SemaphoreSlim _drops = new(1,1);

    private async Task ImportDropAsync(string[] paths, System.Windows.Media.Imaging.BitmapSource? bitmap)
    {
        await _drops.WaitAsync();
        try
        {
            var result = await ImageImport.RunAsync(_store, paths, bitmap);
            if (_gallery == null) _pendingFailures = result.Failures;
            else _gallery.SetImportFailures(result.Failures);
            if (result.Added.Count > 0 || result.Repaired.Count > 0) Refresh();
            Report(result.Summary(), result.Failed == 0 && result.Trashed == 0);
            foreach (var id in result.Added) AppErrors.Watch(AnalyzeAsync(id), nameof(AnalyzeAsync));
            foreach (var id in result.Repaired)
                if (_store.Find(id) is { DeletedAt: null, Analysis: AnalysisState.Pending }) AppErrors.Watch(AnalyzeAsync(id), nameof(AnalyzeAsync));
        }
        finally { _drops.Release(); _memory?.Request(); }
    }

    private async Task CaptureAsync()
    {
        var time = DateTimeOffset.UtcNow;
        _captures++;
        try
        {
            var image = await ImageCodec.ReadClipboardAsync();
            if (image is null)
            {
                Report("Нет изображения");
                return;
            }
            var saved = await _store.AddAsync(image, time);
            var entry = saved.Entry;
            if (!saved.Added && !saved.Repaired)
            {
                Report(entry.DeletedAt is null ? "Уже сохранено" : "Уже в корзине", success: true);
                return;
            }
            ApplyEntry(entry);
            Report(entry.DeletedAt != null ? "Исправлено в корзине" :
                saved.MetadataReset ? "Кадр восстановлен без прежних сведений" :
                saved.Repaired ? "Кадр восстановлен" : "Сохранено", success: !saved.MetadataReset);
            if (entry.DeletedAt == null && entry.Analysis == AnalysisState.Pending) AppErrors.Watch(AnalyzeAsync(entry.Id), nameof(AnalyzeAsync));
        }
        catch (InvalidDataException ex)
        {
            AppErrors.Record(ex);
            Report(ex.Message == ImageCodec.TooLarge ? ImageCodec.TooLarge : "Не удалось прочитать изображение");
        }
        catch (Exception ex) when (ex is IOException or ExternalException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or FileFormatException)
        {
            AppErrors.Record(ex);
            Report("Ошибка сохранения");
        }
        finally { _captures--; _memory?.Request(); }
    }

    private async Task IndexCollectionAsync(bool onlyMissing, ReferenceEntry[]? snapshot = null)
    {
        if (_indexing || _store.IsLoading) return;
        var entries = (snapshot ?? _store.Snapshot()).Where(e => e.DeletedAt is null &&
            (!onlyMissing || e.Visual == null || e.Analysis == AnalysisState.Pending)).ToArray();
        if (entries.Length == 0)
        {
            if (!onlyMissing) _gallery?.Report("В коллекции пока нет кадров");
            return;
        }
        _indexing = true;
        _stopIndex = false;
        int errors = 0, processed = 0;
        var nextRefresh = Environment.TickCount64;
        try
        {
            foreach (var entry in entries)
            {
                if (_stopIndex || _exiting) break;
                _progress = $"Анализ · {++processed} / {entries.Length}";
                _gallery?.IndexProgress(_progress);
                if (!await AnalyzeAsync(entry.Id, bulk: true, reuseText: onlyMissing)) errors++;
                if (Environment.TickCount64 >= nextRefresh && _gallery is { IsVisible: true })
                {
                    _gallery.UpdateEntries(_store.Snapshot());
                    nextRefresh = Environment.TickCount64 + 400;
                }
            }
        }
        finally
        {
            _indexing = false;
            _memory?.Request();
            _progress = null;
            _gallery?.IndexProgress(null);
            if (!_exiting && _gallery is { IsVisible: true })
            {
                _gallery.UpdateEntries(_store.Snapshot());
                if (!onlyMissing || _stopIndex || errors > 0)
                    _gallery.Report((_stopIndex ? "Анализ остановлен" : "Анализ завершён") +
                        $" · {processed}" + (errors == 0 ? "" : $"   Ошибок · {errors}"));
            }
        }
    }

    private async Task<bool> AnalyzeAsync(string id, bool bulk = false, bool reuseText = false)
    {
        // The initial pass picks up pending captures saved during startup.
        if (_store.IsLoading || !_queued.Add(id)) return true;
        await _analyzer.WaitAsync();
        try
        {
            if (_store.Find(id) is not { DeletedAt: null } current) return true;
            if (!bulk && !reuseText && current.Analysis != AnalysisState.Pending)
            {
                ApplyEntry(await _store.UpdateAsync(id, entry => entry with { Analysis = AnalysisState.Pending }));
            }
            ReferenceAnalysis.Result result;
            try { result = await Task.Run(() => ReferenceAnalysis.AnalyzeAsync(_store.Original(id), _store.Thumbnail(id), current, reuseText && current.Analysis != AnalysisState.Pending)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ExternalException or FileFormatException or ArgumentException or OverflowException)
            { AppErrors.Record(ex); result = new("", [], "", AnalysisState.Failed); }

            if (_store.Find(id) is not { DeletedAt: null } item || item.SavedAt != current.SavedAt) return true;
            var updated = await _store.UpdateAsync(id, entry =>
                entry.DeletedAt is null && entry.SavedAt == current.SavedAt ? result.Merge(entry) : entry);
            if (!bulk) ApplyEntry(updated);
            return result.State != AnalysisState.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            if (!bulk && _store.Find(id) is not null) Report("Не удалось сохранить анализ");
            return false;
        }
        finally
        {
            _queued.Remove(id);
            _analyzer.Release();
            if (!bulk && _queued.Count == 0) _memory?.Request();
        }
    }

    private void ApplyEntry(ReferenceEntry entry) => Refresh();

    internal static ReferenceEntry[] ActiveEntries(IEnumerable<ReferenceEntry> entries) =>
        entries.Where(entry => entry.DeletedAt is null).ToArray();

    private void Refresh()
    {
        if (!_exiting && !_store.IsLoading) Refresh(_store.Snapshot());
    }

    private void Refresh(ReferenceEntry[] entries)
    {
        var active = ActiveEntries(entries);
        _preview?.UpdateEntries(active);
        var newest = active.FirstOrDefault();
        if (_latest != newest?.Id)
        {
            _latest = newest?.Id;
            if (newest == null) _pocket?.ShowLatest(null);
            else AppErrors.Watch(UpdateIconAsync(newest), nameof(UpdateIconAsync));
        }
        _gallery?.UpdateEntries(entries);
    }

    private async Task UpdateIconAsync(ReferenceEntry entry)
    {
        var image = await Task.Run(() => ImageCodec.ReadPreview(_store, entry, 80));
        if (!_exiting && _latest == entry.Id) _pocket?.ShowLatest(image);
    }

    private void Report(string text, bool success = false)
    {
        _pocket?.Report(text, success);
        _preview?.Report(text);
        if (_gallery is { IsVisible: true }) _gallery.Report(text);
    }

    private void ExitPocket()
    {
        if (_exiting) return;
        _exiting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        _startup.Cancel();
        _preview?.Dismiss();
        _memory?.Stop();
        _pocket?.Dispose();
        _instance?.ReleaseMutex();
        _instance?.Dispose();
        _errors?.Dispose();
        base.OnExit(e);
    }
}
