using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ReferencePocket;

public partial class GalleryWindow : Window
{
    private const int PageSize = 48;
    private readonly LibraryStore _store;
    private readonly Func<string, Task> _copy;
    private readonly Action<string> _copyText;
    private readonly PocketSettings _preferences;
    private bool _syncingLayout;
    internal event Action? SettingsRequested;

    internal static bool MotionAllowed(DependencyObject source) =>
        GetWindow(source) is GalleryWindow gallery ? gallery._preferences.Animate : SystemParameters.ClientAreaAnimation;
    private readonly HashSet<string> _savingFavorites = new(StringComparer.Ordinal);
    private IntPtr _taskbar;
    private readonly DispatcherTimer _statusTimer;
    private ObservableCollection<ReferenceCard> _cards = new();
    private IReadOnlyList<ReferenceEntry> _entries = [];
    private string? _category;
    private bool _favoritesOnly;
    private bool _copying;
    private bool _loadingCollection;
    private int _scanned;
    internal bool IsWorking => _busy || _exporting || _copying || DraggingOut || _saving.Count != 0 ||
        _savingFavorites.Count != 0 || _decoder.CurrentCount == 0 || PendingThumbnails != 0;
    private string? _selected;
    private double _galleryOffset;
    private int _limit = PageSize;
    public static readonly DependencyProperty IsWideProperty = DependencyProperty.Register(
        nameof(IsWide), typeof(bool), typeof(GalleryWindow), new PropertyMetadata(false));
    public bool IsWide { get => (bool)GetValue(IsWideProperty); private set => SetValue(IsWideProperty, value); }

    private static readonly DependencyProperty FrostProperty = DependencyProperty.Register(
        "Frost", typeof(bool), typeof(GalleryWindow),
        new PropertyMetadata(false, (owner, _) => ((GalleryWindow)owner).UpdateBackdrop()));

    public static readonly DependencyProperty SizeIndexProperty = DependencyProperty.Register(
        nameof(SizeIndex), typeof(int), typeof(GalleryWindow), new PropertyMetadata(1, OnLayoutChanged));
    public static readonly DependencyProperty MasonryProperty = DependencyProperty.Register(
        nameof(Masonry), typeof(bool), typeof(GalleryWindow), new PropertyMetadata(false, OnLayoutChanged));
    public int SizeIndex { get => (int)GetValue(SizeIndexProperty); set => SetValue(SizeIndexProperty, value); }
    public bool Masonry { get => (bool)GetValue(MasonryProperty); set => SetValue(MasonryProperty, value); }
    public event Action? PasteRequested;
    internal event Action<ReferenceEntry>? EntryUpdated;
    public event Action<string>? AnalysisRequested;

    internal GalleryWindow(LibraryStore store, IntPtr taskbar = default, string? settings = null,
        Func<string, Task>? copy = null, Action<string>? copyText = null, PocketSettings? preferences = null)
    {
        _store = store;
        _copy = copy ?? ImageCodec.WriteClipboardAsync;
        _copyText = copyText ?? Clipboard.SetText;
        _preferences = preferences ?? new PocketSettings(settings);
        ReadLayout();
        _preferences.LayoutChanged += ReadLayout;
        Closed += (_, _) => _preferences.LayoutChanged -= ReadLayout;
        _taskbar = taskbar;
        InitializeComponent();
        WatchTransitionInput();
        InitializeDots();
        SetResourceReference(FrostProperty, "IsFrost");
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(UpdateImageLayout, DispatcherPriority.Loaded);
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            ResetGalleryStatus();
            UpdateDetailStatus();
        };
    }

    private void ReadLayout()
    {
        StopTransition();
        _syncingLayout = true;
        try
        {
            SizeIndex = _preferences.SizeIndex;
            Masonry = _preferences.Masonry;
        }
        finally { _syncingLayout = false; }
    }

    private static void OnLayoutChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var window = (GalleryWindow)sender;
        if (!window.IsLoaded || window._syncingLayout) return;
        if (!window._preferences.SetLayout(window.SizeIndex, window.Masonry))
            window.Report("Вид галереи выбран только до перезапуска");
    }

    private ReferenceEntry? Selected => _entries.FirstOrDefault(entry => entry.Id == _selected);

    internal void UpdateEntries(IReadOnlyList<ReferenceEntry> entries)
    {
        bool wasLoading = _loadingCollection;
        _loadingCollection = _store.IsLoading;
        _entries = _loadingCollection ? [] : entries;
        if (wasLoading != _loadingCollection)
        {
            ExportZip.IsEnabled = AnalyzeLibrary.IsEnabled = !_loadingCollection;
            FilterToggle.IsEnabled = Discovery.IsEnabled = !_loadingCollection;
        }
        if (!IsVisible) return;
        PrepareSearch();
        // A refresh of metadata must not turn a pending search into an empty
        // selection. Completion re-evaluates the latest snapshot and filters.
        if (WaitingForIndex && !wasLoading) return;
        if (_selected is null) RenderGrid(resetScroll: false);
        else RefreshDetail();
    }

    internal void PresentOn(IntPtr taskbar)
    {
        _taskbar = taskbar;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsVisible) Open();
        else
        {
            Native.PlaceGallery(this, taskbar, keepIfInside: true);
            Activate();
        }
    }

    public void Open()
    {
        LeaveViewer();
        _filtersExpanded = false;
        ImportIssues.Visibility = Visibility.Collapsed;
        PrepareSearch();
        ResetDiscovery();
        _trash = false;
        EndSelection();
        _category = null;
        _collection = null;
        _favoritesOnly = false;
        _limit = PageSize;
        Search.Clear();
        GridView.Visibility = Visibility.Visible;
        DetailView.Visibility = Visibility.Collapsed;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ResetGalleryStatus();
        RenderGrid(resetScroll: true);
        if (new WindowInteropHelper(this).Handle != IntPtr.Zero)
            Native.PlaceGallery(this, _taskbar, keepIfInside: true);
        Show();
        Activate();
        Search.Focus();
    }

    private void InitializeNative(object? sender, EventArgs e)
    {
        Native.PlaceGallery(this, _taskbar);
        UpdateBackdrop();
    }

    private void UpdateBackdrop()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return;
        var frost = (bool)GetValue(FrostProperty);
        var material = frost ? 3 : 1; // DWMSBT_TRANSIENTWINDOW / DWMSBT_NONE
        var applied = Native.DwmSetWindowAttribute(handle, 38, ref material, sizeof(int)) == 0;
        var glass = frost && applied;
        WindowChrome.GetWindowChrome(this).GlassFrameThickness = new Thickness(glass ? -1 : 0);
        PanelSurface.SetResourceReference(Border.BackgroundProperty, glass ? "GlassBrush" : "PanelBrush");
    }

    private bool _shortLayout;
    private bool _filtersExpanded;

    private void ToggleFilters(object sender, RoutedEventArgs e)
    {
        _filtersExpanded = !_filtersExpanded;
        UpdateFilters();
        FilterToggle.Focus();
    }

    // True when there is nothing at all, not even in the trash.
    private bool _collectionEmpty;

    private void UpdateFilters()
    {
        bool show = !_shortLayout || _filtersExpanded;
        // An empty collection keeps only search, the menu and the invitation to paste.
        // The wide rail stays, so the window keeps its structure.
        bool empty = _collectionEmpty;
        FilterScroll.Visibility = show && (IsWide || !empty) ? Visibility.Visible : Visibility.Collapsed;
        Discovery.Visibility = !empty && (show || _similar != null) ? Visibility.Visible : Visibility.Collapsed;
        LayoutTools.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        FilterStrip.Visibility = _shortLayout && !empty ? Visibility.Visible : Visibility.Collapsed;
        if (!_shortLayout) return;

        string? group = _trash ? "Корзина" : _favoritesOnly ? "Избранное" : _category ?? _collection;
        FilterSummary.Text = group ?? _color ?? "Фильтры";
        FilterIcon.Visibility = _color == null ? Visibility.Visible : Visibility.Collapsed;
        FilterDot.Visibility = _color == null ? Visibility.Collapsed : Visibility.Visible;

        var hint = _filtersExpanded ? "Скрыть фильтры" : "Показать фильтры";
        if (group != null) hint += " · " + group;
        if (_color != null) hint += " · " + _color;
        FilterToggle.ToolTip = hint;
        AutomationProperties.SetName(FilterToggle, hint);
        bool active = _filtersExpanded || group != null || _color != null;
        FilterToggle.SetResourceReference(BackgroundProperty, active ? "SelectedBrush" : "SurfaceBrush");
        FilterToggle.SetResourceReference(ForegroundProperty, active ? "SelectedInkBrush" : "InkBrush");
        FilterChevron.RenderTransform = _filtersExpanded ? new RotateTransform(180) : Transform.Identity;
    }

    private void UpdateSize(object sender, SizeChangedEventArgs e)
    {
        if (Preview is null) return;
        StopTransition();
        var wide = ActualWidth >= 1060;
        bool low = !wide && ActualHeight < 540;
        if (IsWide != wide || _shortLayout != low)
        {
            IsWide = wide;
            _shortLayout = low;
            _filtersExpanded = false;
            TitleBlock.Visibility = low ? Visibility.Collapsed : Visibility.Visible;
            CompactGrip.Visibility = low ? Visibility.Visible : Visibility.Collapsed;
            FilterStrip.Visibility = low ? Visibility.Visible : Visibility.Collapsed;
            HeaderActions.Margin = low ? new Thickness(8,9,13,9) : new Thickness(10,16,19,14);
            SelectImages.Padding = low ? new Thickness(6,5,6,5) : new Thickness(10,5,10,5);
            EmptyTrash.Padding = low ? new Thickness(8,6,8,6) : new Thickness(12,6,12,6);
            LayoutTools.Margin = low ? new Thickness(0,0,14,8) : new Thickness(0,0,21,11);
            GalleryScroll.Padding = low ? new Thickness(14,0,1,7) : new Thickness(21,0,7,7);
            RailColumn.Width = new GridLength(wide ? 196 : 0);
            Rail.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            HeaderIcon.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumn(FilterScroll, wide ? 0 : 1);
            Grid.SetColumnSpan(FilterScroll, wide ? 1 : 3);
            Grid.SetRow(FilterScroll, wide ? 0 : 2);
            Grid.SetRowSpan(FilterScroll, wide ? 6 : 1);
            FilterScroll.Margin = wide ? new Thickness(14,78,0,10) : low ? new Thickness(14,0,14,2) : new Thickness(21,0,20,7);
            FilterScroll.MaxHeight = wide ? double.PositiveInfinity : 80;
            // Leave room for the vertical scroll bar. A WrapPanel item wider than the panel
            // makes every second rail row collapse to zero height once the list scrolls.
            Filters.ItemWidth = wide ? 164 : double.NaN;
            // Rail rows size themselves (38 + 6 margin) so the heading and divider stay compact.
            Filters.ItemHeight = double.NaN;
            ShowRailGrouping(wide);
            Grid.SetColumn(SearchBox, wide ? 2 : 1);
            Grid.SetColumnSpan(SearchBox, wide ? 1 : low ? 2 : 3);
            Grid.SetRow(SearchBox, wide || low ? 0 : 1);
            SearchBox.Margin = wide ? new Thickness(16,16,6,14) : low ? new Thickness(34,9,0,9) : new Thickness(21,0,210,11);
            Grid.SetRow(Discovery, wide ? 1 : 3);
            Discovery.Margin = wide ? new Thickness(21,0,210,11) : low ? new Thickness(14,0,14,6) : new Thickness(21,0,20,9);
            UpdateFilters();
        }
        SortHint.Visibility = ActualWidth >= 740 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCollectionHeader();
        UpdateViewerChrome();
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if (WindowState != WindowState.Normal || e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        DragMove();
    }

    private void CloseGallery(object sender, RoutedEventArgs e) => Collapse();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!IsVisible) return;
        e.Cancel = true;
        Collapse();
    }

    private void Collapse()
    {
        Hide();
        ImportIssues.Visibility = Visibility.Collapsed;
        LeaveViewer();
        ReleaseGrid();
        ReleaseSearch();
        ResetDiscovery();
        _dragCard = null;
        _marked.Clear();
        _marked.TrimExcess();
        Filters.Children.Clear();
        SuggestedTags.Children.Clear();
        DetailFavorite.DataContext = null;
        _shownPalette = null;
        PaletteSwatches.Children.Clear();
    }

    private void GalleryKey(object sender, KeyEventArgs e)
    {
        StopTransition();
        if (HandleCategoryEditorKey(e))
        {
            e.Handled = true;
            return;
        }
        if (ImportIssues.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                HideImportIssues(sender, e);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Enter && TagInput.IsKeyboardFocused)
        {
            if (SuggestedTags.Children.Count > 0) CompleteTag((string)((Button)SuggestedTags.Children[0]).Content);
            else CommitTagInput();
            e.Handled = true;
        }
        else if (HandleCollectionKey(e)) e.Handled = true;
        else if (e.Key == Key.Escape)
        {
            if (_selected is null && _filtersExpanded) ToggleFilters(sender, e);
            else if (_selected is null && _similar != null) CloseSimilar(sender,e);
            else if (_selected is null) Collapse();
            else if (_drawing) SetTool(Tool.Text);
            else if (_tool != Tool.None) SetTool(Tool.None);
            else if (CompactViewer && InfoPanel.IsVisible) ToggleInfo(sender, e);
            else if (_zoom != null) ResetZoom();
            else if (_expanded) ToggleExpanded(sender, e);
            else ReturnToGrid();
            e.Handled = true;
        }
        else if (_selected != null) HandleViewerKey(e);
        else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control &&
                 (Keyboard.FocusedElement is not TextBox || ImageCodec.ClipboardHasImage()))
        {
            PasteRequested?.Invoke();
            e.Handled = true;
        }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchHint is null || Cards is null) return;
        EndSelection();
        _terms = ReferenceSearch.Terms(Search.Text);
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _limit = PageSize;
        RenderGrid(resetScroll: true);
    }

    private void ClearQuery(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Search.Focus();
    }

    private void PasteInGallery(object sender, RoutedEventArgs e) => PasteRequested?.Invoke();

    private void LoadMore(object sender, RoutedEventArgs e)
    {
        _limit += PageSize;
        RenderGrid(resetScroll: false);
    }

    internal void ShowLoadProgress(int scanned)
    {
        if (!_loadingCollection) return;
        _scanned = scanned;
        EmptyTitle.Text = scanned == 0 ? "Загружаю коллекцию…" : $"Прочитано · {ReferenceSearch.CountText(scanned)}";
    }

    private void RenderGrid(bool resetScroll, bool focusFilter = false)
    {
        StopTransition();
        if (_loadingCollection)
        {
            CountLabel.Text = "Загрузка…";
            UpdateSelection(0);
            Empty.Visibility = Visibility.Visible;
            ShowLoadProgress(_scanned);
            EmptyText.Text = "Уже можно вставлять скриншоты и вводить запрос для поиска.";
            PasteFromEmpty.Visibility = Visibility.Visible;
            More.Visibility = Visibility.Collapsed;
            return;
        }
        var offset = resetScroll ? 0 : GalleryScroll.VerticalOffset;
        var active = App.ActiveEntries(_entries);
        _collectionEmpty = _entries.Count == 0;
        var trashCount = _entries.Count - active.Length;
        var categories = active.Where(entry => entry.EffectiveCategory.Length > 0)
            .GroupBy(entry => entry.EffectiveCategory).OrderBy(group => group.Key, StringComparer.CurrentCulture).ToArray();
        if (_category is not null && !categories.Any(group => group.Key == _category)) _category = null;
        Filters.Children.Clear();
        int favoriteCount = active.Count(entry => entry.IsFavorite);
        // Views first, then detected categories, then the trash as a separate place.
        AddFilter(null, active.Length, focusFilter);
        AddFilter(null, favoriteCount, focusFilter, favorites: true);
        AddCollectionFilters(active, focusFilter);
        if (categories.Length > 0) AddRailHeading("Категории");
        foreach (var group in categories) AddFilter(group.Key, group.Count(), focusFilter);
        AddRailDivider();
        AddFilter(null, trashCount, focusFilter, trash: true);
        DisplayFilters();
        var matches = WaitingForIndex ? Array.Empty<ReferenceEntry>() : MatchingEntries().ToArray();
        UpdateCards(matches);
        _marked.IntersectWith(matches.Select(entry => entry.Id));
        UpdateSelection(matches.Length);
        CountLabel.Text = ReferenceSearch.CountText(matches.Length);
        Empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = active.Length == 0 ? "Здесь будут твои референсы" : "Ничего не нашлось";
        EmptyText.Text = active.Length == 0 ? "Перетащи сюда изображение или вставь скриншот через Ctrl+V." : "Попробуй другое слово или выбери «Все».";
        if (_similar != null)
        {
            EmptyTitle.Text = "Нет похожих кадров";
            EmptyText.Text = "Измени запрос или вернись к предыдущей подборке.";
        }
        else if (_color != null) EmptyText.Text = "Выбери другой цвет или сбрось фильтр.";
        if (_favoritesOnly && favoriteCount == 0)
        {
            EmptyTitle.Text = "В избранном пока пусто";
            EmptyText.Text = "Наведи курсор на карточку и нажми на сердечко.";
        }
        if (_collection != null && !_trash && Search.Text.Length == 0 && _color == null)
        {
            EmptyTitle.Text = "В подборке пока пусто";
            EmptyText.Text = "Перетащи карточки на подборку в списке или выбери «В подборку» в меню карточки.";
        }
        if (_trash)
        {
            EmptyTitle.Text = trashCount == 0 ? "Корзина пуста" : "Ничего не нашлось";
            EmptyText.Text = trashCount == 0 ? "Здесь можно восстановить удалённые кадры." : "Попробуй другое слово.";
        }
        if (WaitingForIndex)
        {
            CountLabel.Text = "Поиск…";
            EmptyTitle.Text = "Ищу референсы…";
            EmptyText.Text = "";
        }
        UpdateFilters();
        PasteFromEmpty.Visibility = !_trash && active.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        More.Visibility = matches.Length > _limit ? Visibility.Visible : Visibility.Collapsed;
        GalleryScroll.ScrollToVerticalOffset(offset);
    }

    private sealed record FilterInfo(string Title, int? Count, string Glyph);

    // Grouping marks exist only in the wide rail. Compact chips keep a plain row.
    private static readonly object RailOnly = new();

    private void AddRailHeading(string text)
    {
        var heading = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(11, 10, 0, 6), Tag = RailOnly };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        heading.Visibility = IsWide ? Visibility.Visible : Visibility.Collapsed;
        Filters.Children.Add(heading);
    }

    private void AddRailDivider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(10, 4, 16, 10), Tag = RailOnly, IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        line.Visibility = IsWide ? Visibility.Visible : Visibility.Collapsed;
        Filters.Children.Add(line);
    }

    private void ShowRailGrouping(bool wide)
    {
        foreach (FrameworkElement child in Filters.Children)
            if (ReferenceEquals(child.Tag, RailOnly)) child.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddFilter(string? category, int count, bool focus, bool favorites = false, bool trash = false,
        string? collection = null)
    {
        var glyph = collection != null ? "\uE8B7" : category switch
        {
            "Медиаплееры" => "\uE8D6",
            "Настройки" => "\uE713",
            "Сайты" => "\uE774",
            "Каталоги" => "\uE7BF",
            "Авторизация" => "\uE72E",
            "Банкинг" => "\uE8C7",
            "Календари" => "\uE787",
            "Профиль" => "\uE77B",
            "Мессенджеры" => "\uE8F2",
            "Подписки" => "\uE734",
            "Дашборды" => "\uE9D2",
            _ => "\uE80A"
        };
        var info = trash ? new FilterInfo("Корзина", count, "\uE74D") :
            favorites ? new FilterInfo("Избранное", count, "\uEB51") : new FilterInfo(collection ?? category ?? "Все", count, glyph);
        var button = new Button { Content = info, Style = (Style)FindResource("FilterButton") };
        AutomationProperties.SetName(button, info.Title);
        if (trash) AutomationProperties.SetAutomationId(button, "TrashFilter");
        if (collection != null)
        {
            button.Tag = new CollectionDrop(collection);
            button.ContextMenu = CollectionContextMenu(collection);
            button.ToolTip = "Перетащи сюда карточки · правый клик: переименовать или удалить";
        }
        var active = _trash == trash && _favoritesOnly == favorites && _category == category &&
            string.Equals(_collection, collection, StringComparison.OrdinalIgnoreCase);
        if (active)
        {
            button.SetResourceReference(BackgroundProperty, "SelectedBrush");
            button.SetResourceReference(ForegroundProperty, "SelectedInkBrush");
            button.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetItemStatus(button, "Выбрано");
        }
        button.Click += (_, _) =>
        {
            EndSelection();
            var switching = _trash != trash;
            _trash = trash;
            _category = category;
            _collection = collection;
            _favoritesOnly = favorites;
            if (switching)
            {
                ResetDiscovery();
                Search.Clear();
                ResetGalleryStatus();
            }
            _limit = PageSize;
            RenderGrid(resetScroll: true, focusFilter: true);
        };
        Filters.Children.Add(button);
        if (focus && active) button.Focus();
    }

    private void UpdateCards(ReferenceEntry[] matches)
    {
        int count = Math.Min(matches.Length, _limit);
        bool append = _cards.Count <= count && Cards.ItemsSource == _cards;
        for (int i = 0; append && i < _cards.Count; i++)
        {
            var card = _cards[i];
            if (ReferenceEquals(card.Entry, matches[i]) && card.Data.InTrash == _trash) continue;
            if (card.Data != DescribeCard(matches[i])) append = false;
            else card.Update(matches[i]);
        }
        if (!append)
        {
            _cards = new ObservableCollection<ReferenceCard>(matches.Take(count).Select(ToCard));
            Cards.ItemsSource = _cards;
        }
        else
        {
            for (int i = _cards.Count; i < count; i++) _cards.Add(ToCard(matches[i]));
        }
        if (count == 0) RequestThumbnails([]);
    }

    private ReferenceCard ToCard(ReferenceEntry entry) => new(DescribeCard(entry), entry);

    private CardData DescribeCard(ReferenceEntry entry)
    {
        var saved = entry.SavedAt.ToLocalTime();
        var date = entry.DeletedAt is { } deleted ? $"Удалено {deleted.ToLocalTime():dd.MM}" : saved.ToString("dd.MM");
        var label = CardLabel(entry);
        // The tooltip and screen readers keep everything the short caption leaves out.
        var details = string.Join(" · ", new[] { entry.Title, label == entry.Title ? null : label,
            entry.Tags.FirstOrDefault(), saved.ToString("dd.MM.yyyy HH:mm") }.Where(part => !string.IsNullOrEmpty(part)));
        if (entry.DeletedAt is { } time) details += $" · удалено {time.ToLocalTime():dd.MM.yyyy HH:mm}";
        var ratio = entry.Width > 0 && entry.Height > 0 ? (double)entry.Width / entry.Height : 1.55;
        return new CardData(entry.Id, label, date, details, ratio, _trash);
    }

    // What the user wrote comes first: the note, their own tags, then the source site.
    // The category is already in the rail, so it is only a fallback, followed by how the
    // frame looks. Automatic tags are skipped: they are just theme, colour and orientation.
    internal static string CardLabel(ReferenceEntry entry)
    {
        var note = entry.Note.AsSpan().Trim();
        int end = note.IndexOfAny('\r', '\n');
        if (end >= 0) note = note[..end].TrimEnd();
        if (note.Length > 0) return note.ToString();
        if (entry.ManualTags is { Length: > 0 } tags) return string.Join(" · ", tags.Take(2));
        var source = entry.Source.Trim();
        if (source.Length > 0)
        {
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Host.Length > 0 &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
            return source;
        }
        if (entry.EffectiveCategory.Length > 0) return entry.EffectiveCategory;
        return Appearance(entry);
    }

    // "Тёмный · фиолетовый" from the visual profile; empty until the frame is analysed.
    internal static string Appearance(ReferenceEntry entry)
    {
        if (entry.Visual is not { } visual) return "";
        string? theme = visual.Theme switch
        {
            "тёмная тема" => "Тёмный", "светлая тема" => "Светлый", "смешанная тема" => "Смешанный", _ => null
        };
        string? color = visual.Accent is int accent ? VisualProfile.Family(accent) :
            visual.Palette.Length > 0 ? VisualProfile.Family(visual.Palette[0]) : null;
        return string.Join(" · ", new[] { theme, color }.Where(part => !string.IsNullOrEmpty(part)));
    }

    private void BackToGallery(object sender, RoutedEventArgs e) => ReturnToGrid(animate: true);

    private void ReturnToGrid(bool animate = false)
    {
        var id = _originId;
        var start = animate && CanTransition && id != null && id == _selected && !_expanded &&
            _zoom == null && Preview.IsVisible && Preview.Source != null
            ? Departure(id, SceneBounds(Preview)) : Rect.Empty;
        LeaveViewer();
        GridView.Visibility = Visibility.Visible;
        RenderGrid(resetScroll: false);
        var card = Cards.Items.OfType<ReferenceCard>().FirstOrDefault(candidate => candidate.Id == id);
        if (card is not null && Cards.ItemContainerGenerator.ContainerFromItem(card) is DependencyObject container &&
            FindChildButton(container) is { } button) button.Focus();
        else Search.Focus();
        GalleryScroll.ScrollToVerticalOffset(_galleryOffset);
        if (!start.IsEmpty && card != null)
        {
            UpdateLayout();
            if (CardImage(card) is { } tile)
                MoveThumbnail(card, start, tile.Bounds, tile.Layer, 150);
        }
    }

    private static Button? FindChildButton(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if ((child as Button ?? FindChildButton(child)) is { } result) return result;
        }
        return null;
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(ToggleFavoriteAsync(sender, e), nameof(ToggleFavorite));

    private async Task ToggleFavoriteAsync(object sender, RoutedEventArgs e)
    {
        var id = sender is Button { DataContext: ReferenceCard card } ? card.Id : _selected;
        if (id is null || !_savingFavorites.Add(id)) return;
        try
        {
            var updated = await _store.UpdateAsync(id, entry => entry with { IsFavorite = !entry.IsFavorite });
            EntryUpdated?.Invoke(updated);
            if (_selected is null || _selected == id)
                Report(updated.IsFavorite ? "Добавлено в избранное" : "Убрано из избранного");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            Report("Не удалось обновить избранное");
        }
        finally { _savingFavorites.Remove(id); }
    }

    private void CopyImage(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(CopyImageAsync(sender, e), nameof(CopyImage));

    private async Task CopyImageAsync(object sender, RoutedEventArgs e)
    {
        var id = sender is Button { DataContext: ReferenceCard card } ? card.Id : _selected;
        if (id is null || _copying) return;
        _copying = true;
        try
        {
            await _copy(_store.Original(id));
            if (_selected is null || _selected == id) Report("Изображение скопировано");
        }
        catch (Exception ex) when (ex is IOException or ExternalException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or FileFormatException)
        {
            AppErrors.Record(ex);
            if (_selected is null || _selected == id) Report("Не удалось скопировать изображение");
        }
        finally { _copying = false; }
    }

    private void OpenImage(object sender, RoutedEventArgs e)
    {
        if (_selected is { } id) OpenWithWindows(_store.Original(id));
    }

    private void OpenSource(object sender, RoutedEventArgs e)
    {
        var source = SourceUrl.Text.Trim();
        if (IsWebAddress(source)) OpenWithWindows(source);
    }

    private void RetryAnalysis(object sender, RoutedEventArgs e)
    {
        if (_selected is { } id) AnalysisRequested?.Invoke(id);
    }

    private void OpenSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void OpenLibraryMenu(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is { } menu)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private void OpenLibraryFolder(object sender, RoutedEventArgs e) => OpenWithWindows(_store.Root);

    private void OpenErrorFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AppErrors.OpenFolder() is { } folder) OpenWithWindows(folder);
            else Report("Журнал недоступен");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Не удалось открыть папку журнала");
        }
    }

    private bool _exporting;

    private bool ConfirmPartialExport(ExportReport report)
    {
        var details = string.Join("\n", report.Issues.Take(4).Select(issue => $"{issue.Id[..12]}… — {issue.Reason}"));
        var message = "Полную копию создать не удалось. Выбранный файл не изменён.\n\n" +
            report.Counts + "\n\n" + details +
            "\n\nПроверь доступ к файлам. Повреждённые кадры можно исправить повторным импортом исходных изображений.";
        if (report.Saved == 0)
        {
            MessageBox.Show(this, message, "Нет доступных кадров", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return MessageBox.Show(this, message +
            "\n\nСохранить исправные кадры и список пропусков в отдельный ZIP рядом с выбранным файлом?",
            "Неполная резервная копия", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void ExportLibrary(object sender, RoutedEventArgs e) =>
        AppErrors.Watch(ExportLibraryAsync(sender, e), nameof(ExportLibrary));

    private async Task ExportLibraryAsync(object sender, RoutedEventArgs e)
    {
        if (_exporting || _busy || _loadingCollection) return;
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт коллекции", Filter = "ZIP-архив|*.zip", DefaultExt = ".zip",
            FileName = $"{App.ProductName}-{DateTime.Today:yyyy-MM-dd}.zip"
        };
        if (dialog.ShowDialog(this) != true) return;
        _exporting = true;
        ExportZip.IsEnabled = false;
        Report("Проверяю кадры и создаю архив…", temporary: false);
        try
        {
            var result = await _store.ExportAsync(dialog.FileName, ConfirmPartialExport);
            if (result.Complete && result.Saved == 0) Report("Нет кадров для экспорта");
            else if (result.SavedPath == null) Report("Архив не сохранён");
            else if (result.Complete) Report($"Архив сохранён · {ReferenceSearch.CountText(result.Saved)}");
            else Report($"Неполная копия · {Path.GetFileName(result.SavedPath)}", temporary: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppErrors.Record(ex);
            Report("Не удалось экспортировать коллекцию");
        }
        finally { _exporting = false; ExportZip.IsEnabled = true; }
    }

    private void OpenWithWindows(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            AppErrors.Record(ex);
            Report("Windows не удалось открыть этот объект");
        }
    }

    private static bool IsWebAddress(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host);

    public void Report(string message, bool temporary = true)
    {
        if (_selected is null && UndoMove.IsVisible) ResetGalleryStatus();
        (_selected is null ? GalleryStatus : DetailStatus).Text = message;
        _statusTimer.Stop();
        if (temporary) _statusTimer.Start();
    }

    internal sealed record CardData(string Id, string Label, string Date, string Details, double Ratio, bool InTrash);

    internal sealed class ReferenceCard(CardData data, ReferenceEntry entry) : INotifyPropertyChanged
    {
        public CardData Data { get; } = data;
        public string Id => Data.Id;
        public ReferenceEntry Entry { get; private set; } = entry;
        public ImageSource? Thumbnail { get; private set; }
        public void SetThumbnail(ImageSource? value)
        {
            if (ReferenceEquals(Thumbnail, value)) return;
            Thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
        public string AccessibleName => Data.Details;
        public bool IsFavorite { get; private set; } = entry.IsFavorite;
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool IsMarked { get; private set; }
        public bool Selecting { get; private set; }

        public void SetSelection(bool selecting, bool marked)
        {
            if (Selecting == selecting && IsMarked == marked) return;
            Selecting = selecting;
            IsMarked = marked;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selecting)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarked)));
        }

        public void Update(ReferenceEntry updated)
        {
            Entry = updated;
            bool value = updated.IsFavorite;
            if (IsFavorite == value) return;
            IsFavorite = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
        }
    }
}
