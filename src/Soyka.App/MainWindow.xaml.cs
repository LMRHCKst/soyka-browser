using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Soyka.Browser;
using Soyka.Core.Data;
using Soyka.Core.Filtering;
using Soyka.Core.Search;
using Soyka.Core.Security;
using Soyka.Infrastructure;
using Soyka.Models;
using System.Text.Json;
using System.Text.RegularExpressions;
using Soyka.Services;
using Soyka.Tabs;

namespace Soyka;

public partial class MainWindow : Window
{
    private readonly Store _store;
    private readonly AdBlocker _blocker;
    private readonly Workspace _ws;
    private readonly SuggestClient _suggest = new();

    private readonly ObservableCollection<Suggestion> _suggestions = new();
    private readonly ObservableCollection<PanelItem> _panelItems = new();
    private readonly ObservableCollection<Suggestion> _paletteItems = new();
    private readonly List<CommandEntry> _commands = new();

    private readonly DispatcherTimer _suggestTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromSeconds(45) };
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromHours(6) };
    private bool _filtersUpdating;

    // глобальная горячая клавиша Ctrl+Alt+S — показать Сойку поверх других окон
    private const int HotkeyId = 0x534F; // 'SO'
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkS = 0x53;
    private IntPtr _hotkeyHwnd;
    private bool _hotkeyRegistered;
    private TrayIcon? _trayIcon;
    private bool _exitRequested;
    private static readonly Brush SecureBrush = new SolidColorBrush(Color.FromRgb(0x0F, 0x7B, 0x45));
    private static readonly Brush InsecureBrush = new SolidColorBrush(Color.FromRgb(0xC2, 0x3B, 0x22));
    private static readonly (string Hex, string Name)[] GroupPaletteNames =
    {
        ("#E5484D", "красная"), ("#D9A400", "жёлтая"), ("#2E9E5B", "зелёная"),
        ("#2B8DE3", "голубая"), ("#8E5BE8", "фиолетовая"), ("#8B9099", "серая"),
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private CancellationTokenSource? _suggestCts;
    private TabModel? _observedTab;
    private bool _suppressAddress;
    private bool _addressFocused;
    private bool _addressTyping;
    private bool _paletteTabsOnly;
    private bool _isFullscreen;
    private WindowState _stateBeforeFullscreen = WindowState.Normal;
    private PanelKind _panel = PanelKind.None;
    private bool _suppressSideSearch;
    private BlockerMode _blockerMode = BlockerMode.Domains;
    private NativeFilterEngine? _native;
    private bool _tabsCollapsed;
    private bool _manualTabsCollapse;

    private sealed record CommandEntry(string Id, string Title, string Hint, string Glyph, Action Run);

    private enum PanelKind
    {
        None,
        Bookmarks,
        History,
        Downloads,
        Notes,
        Reading,
        Tabs,
        Blocked,
    }

    public MainWindow()
    {
        InitializeComponent();

        if (App.ProfileId != ProfileManager.DefaultId)
        {
            Title = $"Сойка — {App.ProfileName}";
            ProfileBadge.Text = "· " + App.ProfileName;
            ProfileBadge.Visibility = Visibility.Visible;
        }

        _store = new Store(Path.Combine(App.Root, "soyka.db"));
        ApplyPrivacySettings();

        _blocker = new AdBlocker();
        var userFilters = Path.Combine(App.Root, "filters");
        Directory.CreateDirectory(userFilters);

        // базовый список из комплекта кладём в профиль, чтобы у нативного движка всё лежало в одном месте
        var baseList = Path.Combine(AppContext.BaseDirectory, "assets", "filters", "base.txt");
        var baseCopy = Path.Combine(userFilters, "00-base.txt");
        try
        {
            if (File.Exists(baseList) && !File.Exists(baseCopy)) File.Copy(baseList, baseCopy);
        }
        catch (Exception ex)
        {
            App.Log("base filter copy: " + ex.Message);
        }

        var filtersWatch = System.Diagnostics.Stopwatch.StartNew();
        _native = NativeFilterEngine.TryCreate(userFilters, Path.Combine(App.Root, "filters.cache"), out var nativeStatus);
        if (_native is null)
        {
            _blocker.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "assets", "filters"));
            _blocker.LoadFromDirectory(userFilters);
            nativeStatus = "managed fallback";
        }
        filtersWatch.Stop();
        App.Log($"filters: engine={(nativeStatus.Length > 0 ? nativeStatus : "managed")}, " +
                $"правил {_blocker.BlockRuleCount}, {filtersWatch.ElapsedMilliseconds} мс");

        _ws = new Workspace(BrowserHost, _store, _blocker, Path.Combine(App.Root, "session.json"));
        _ws.ActiveChanged += OnActiveChanged;
        _ws.TabsChanged += UpdateChrome;
        _ws.Status += UpdateStatus;
        _ws.ContextMenuRequested += ShowPageMenu;
        _ws.FullscreenChanged += SetFullscreen;
        _ws.DownloadsChanged += () =>
        {
            if (_panel == PanelKind.Downloads) FillPanel(PanelKind.Downloads);
        };
        _ws.TabsChanged += () =>
        {
            if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
        };
        _ws.ActiveChanged += _ =>
        {
            if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
        };
        _ws.Native = _native;
        _ws.LastTabClosed += UpdateChrome;
        _ws.TrafficChanged += UpdateTraffic;
        _ws.Command += HandleCommand;
        _ws.PermissionPrompt = PromptSitePermission;
        ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }

        TabList.ItemsSource = _ws.Tabs;
        SuggestList.ItemsSource = _suggestions;
        SideList.ItemsSource = _panelItems;
        PaletteList.ItemsSource = _paletteItems;
        PalettePopup.Closed += (_, _) =>
        {
            _paletteTabsOnly = false;
            PalettePlaceholder.Text = "Команда или действие";
        };

        _suggestTimer.Tick += async (_, _) =>
        {
            _suggestTimer.Stop();
            await RebuildSuggestionsAsync();
        };

        _sleepTimer.Tick += (_, _) =>
        {
            var slept = _ws.SleepIdle(TimeSpan.FromMinutes(15));
            if (slept > 0) UpdateChrome();
        };
        _sleepTimer.Start();

        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            _ = AutoUpdateFiltersAsync();
            _filterTimer.Start();
        };
        _filterTimer.Start();
        _ = AutoUpdateFiltersAsync();

        BuildCommands();
        RestoreBounds();

        Loaded += OnLoaded;
        Closing += OnClosing;
        SourceInitialized += OnSourceInitialized;
        StateChanged += (_, _) => UpdateMaximizeGlyph();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // ================= глобальная горячая клавиша =================

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hotkeyHwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hotkeyHwnd)?.AddHook(WndProc);
        ApplyGlobalHotkey();

        try
        {
            _trayIcon = new TrayIcon(this, ShowFromTray,
                () => { ShowFromTray(); _ = _ws.NewTabAsync(); FocusAddress(); },
                ExitFromTray);
        }
        catch (Exception ex)
        {
            App.Log("tray init: " + ex.Message);
        }
    }

    private void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ActivateExisting();
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        if (!IsVisible) Show();
        Close();
    }

    /// <summary>Закрыть по-настоящему, даже если включено сворачивание в трей.</summary>
    public void ForceClose()
    {
        _exitRequested = true;
        Close();
    }

    private void ApplyGlobalHotkey()
    {
        if (_hotkeyHwnd == IntPtr.Zero) return;

        if (_hotkeyRegistered)
        {
            UnregisterHotKey(_hotkeyHwnd, HotkeyId);
            _hotkeyRegistered = false;
        }

        if (_store.Get("global.hotkey", "1") != "1") return;
        _hotkeyRegistered = RegisterHotKey(_hotkeyHwnd, HotkeyId, ModControl | ModAlt, VkS);
        App.Log("global hotkey: " + (_hotkeyRegistered ? "registered" : "failed/busy"));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            ActivateExisting();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ================= старт и остановка =================

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var cliUrl = Environment.GetCommandLineArgs()
                .Skip(1)
                .FirstOrDefault(a => Uri.TryCreate(a, UriKind.Absolute, out var uri)
                                     && uri.Scheme is "http" or "https" or "file");

            if (cliUrl is not null)
            {
                await _ws.NewTabAsync(cliUrl);
                UpdateChrome();
                return;
            }

            if (_store.Get("privacy.save_session", "1") != "1")
            {
                try
                {
                    var sessionFile = Path.Combine(App.Root, "session.json");
                    if (File.Exists(sessionFile)) File.Delete(sessionFile);
                }
                catch { }
                await _ws.NewTabAsync();
                UpdateChrome();
                return;
            }

            var restored = await _ws.RestoreSessionAsync();
            if (!restored) await _ws.NewTabAsync();
            UpdateChrome();
        }
        catch (Exception ex)
        {
            App.Log("startup: " + ex);
            MessageBox.Show(ex.Message, "Сойка");
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_exitRequested && _trayIcon is not null && _store.Get("tray.close", "1") == "1")
        {
            e.Cancel = true;
            Hide();
            App.Log("close: hidden to tray");
            return;
        }

        try
        {
            if (_hotkeyRegistered && _hotkeyHwnd != IntPtr.Zero)
            {
                UnregisterHotKey(_hotkeyHwnd, HotkeyId);
                _hotkeyRegistered = false;
            }
            _trayIcon?.Dispose();
            _trayIcon = null;
            if (_store.Get("privacy.save_session", "1") == "1")
            {
                _ws.SaveSession();
            }
            else
            {
                try
                {
                    var sessionFile = Path.Combine(App.Root, "session.json");
                    if (File.Exists(sessionFile)) File.Delete(sessionFile);
                }
                catch { }
            }
            if (_store.Get("privacy.clear_on_exit", "0") == "1")
            {
                try { File.WriteAllText(Path.Combine(App.Root, "clear_on_exit.flag"), "1"); }
                catch (Exception ex) { App.Log("clear_on_exit flag: " + ex.Message); }
            }
            SaveBounds();
            _ws.Shutdown();
        }
        catch (Exception ex)
        {
            App.Log("closing: " + ex.Message);
        }
    }

    private void RestoreBounds()
    {
        var width = 1440.0;
        var height = 900.0;
        double left = double.NaN, top = double.NaN;

        try
        {
            var saved = _store.Get("window.bounds");
            if (!string.IsNullOrWhiteSpace(saved))
            {
                var parts = saved.Split(',');
                if (parts.Length == 4 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var l) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                {
                    left = l;
                    top = t;
                    width = Math.Max(920, w);
                    height = Math.Max(560, h);
                }
            }
        }
        catch
        {
            // настройки могут быть битыми, живём с дефолтом
        }

        // для разработки: --secondary ставит окно на второй монитор (слева от основного)
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--secondary"))
        {
            Left = SystemParameters.VirtualScreenLeft + 40;
            Top = SystemParameters.VirtualScreenTop + 200;
            Width = 1280;
            Height = Math.Max(560, Math.Min(860, SystemParameters.VirtualScreenHeight - 320));
            return;
        }

        if (double.IsNaN(left) || left < SystemParameters.VirtualScreenLeft - 200)
        {
            Left = (SystemParameters.PrimaryScreenWidth - width) / 2;
            Top = (SystemParameters.PrimaryScreenHeight - height) / 2;
        }
        else
        {
            Left = left;
            Top = top;
        }

        Width = width;
        Height = height;
    }

    private void SaveBounds()
    {
        try
        {
            var state = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _store.Set("window.state", state.ToString());
            if (state == WindowState.Normal)
                _store.Set("window.bounds", string.Join(",", new[]
                {
                    Left.ToString("F0", CultureInfo.InvariantCulture),
                    Top.ToString("F0", CultureInfo.InvariantCulture),
                    Width.ToString("F0", CultureInfo.InvariantCulture),
                    Height.ToString("F0", CultureInfo.InvariantCulture),
                }));
        }
        catch (Exception ex)
        {
            App.Log("save bounds: " + ex.Message);
        }
    }

    // ================= окно =================

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // DragMove падает, если кнопку отпустили раньше, чем поймали
            }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void UpdateMaximizeGlyph()
    {
        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    // ================= вкладки =================

    private void NewTab_Click(object sender, RoutedEventArgs e)
    {
        _ = _ws.NewTabAsync();
        FocusAddress();
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TabModel tab }) CloseTab(tab);
    }

    private void CloseTab(TabModel tab)
    {
        if (!tab.IsSleeping && !string.IsNullOrWhiteSpace(tab.Url) && !tab.Url.StartsWith(Workspace.NewTabUrl))
            _store.AddClosedTab(tab.Url, tab.Title);

        _ws.Close(tab);
        UpdateChrome();
    }

    private void TabList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TabList.SelectedItem is TabModel tab && !ReferenceEquals(tab, _ws.Active))
            _ws.Activate(tab);
    }

    // ---------- перетаскивание вкладок ----------

    private Point _tabDragStart;
    private TabModel? _dragTab;

    private void TabList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragTab = null;
        _tabDragStart = e.GetPosition(TabList);
        if (e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null) return;
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        _dragTab = item?.DataContext as TabModel;
    }

    private void TabList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragTab is null) return;

        var position = e.GetPosition(TabList);
        if (Math.Abs(position.X - _tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - _tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var tab = _dragTab;
        _dragTab = null;
        try
        {
            DragDrop.DoDragDrop(TabList, new DataObject(typeof(TabModel), tab), DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            App.Log("tab drag: " + ex.Message);
        }
    }

    private void TabList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(TabModel)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void TabList_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(TabModel)) || e.Data.GetData(typeof(TabModel)) is not TabModel dragged) return;
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is not TabModel target || ReferenceEquals(target, dragged)) return;

        _ws.MoveTab(dragged, target);
        TabList.SelectedItem = _ws.Active;
        UpdateChrome();
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match) return match;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private void ActivateIndex(int index)
    {
        if (index < 0 || index >= _ws.Tabs.Count) return;
        _ws.Activate(_ws.Tabs[index]);
    }

    private void CycleTabs(int delta)
    {
        if (_ws.Tabs.Count == 0) return;
        var current = _ws.Active is null ? 0 : _ws.Tabs.IndexOf(_ws.Active);
        var next = (current + delta + _ws.Tabs.Count) % _ws.Tabs.Count;
        ActivateIndex(next);
    }

    // ================= навигация =================

    private void Back_Click(object sender, RoutedEventArgs e) => _ws.GoBack();

    private void Forward_Click(object sender, RoutedEventArgs e) => _ws.GoForward();

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_ws.Active?.IsLoading == true) _ws.Stop();
        else _ws.Reload();
    }

    private void Star_Click(object sender, RoutedEventArgs e) => ToggleBookmark();

    private void ToggleBookmark()
    {
        var tab = _ws.Active;
        if (tab is null || string.IsNullOrWhiteSpace(tab.Url) || tab.Url.StartsWith(Workspace.NewTabUrl)) return;

        var added = _store.ToggleBookmark(tab.Url, tab.Title);
        tab.IsBookmarked = added;
        StarButton.Content = added ? "\uE735" : "\uE734";
        UpdateStatus(added ? "Добавлено в закладки" : "Убрано из закладок");
        if (_panel == PanelKind.Bookmarks) FillPanel(PanelKind.Bookmarks);
    }

    // ================= адресная строка =================

    private void FocusAddress()
    {
        AddressBar.Focus();
        AddressBar.SelectAll();
    }

    private void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressFocused = true;
        _addressTyping = false;
        AddressPlaceholder.Visibility = Visibility.Collapsed;
        AddressBar.SelectAll();
        _suggestTimer.Stop();
        _suggestTimer.Start();
    }

    private void AddressBar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressFocused = false;
        _addressTyping = false;
        SuggestPopup.IsOpen = false;
        SyncAddressBar();
    }

    private void AddressBar_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateAddressPlaceholder();
        if (_suppressAddress) return;
        _addressTyping = true;
        _suggestTimer.Stop();
        _suggestTimer.Start();
    }

    /// <summary>Показывает адрес активной вкладки, не мешая пользователю печатать.</summary>
    private void SyncAddressBar()
    {
        var tab = _ws.Active;
        var text = tab is null ? "" : DisplayAddress(tab);
        if (string.Equals(AddressBar.Text, text, StringComparison.Ordinal)) return;

        _suppressAddress = true;
        AddressBar.Text = text;
        _suppressAddress = false;
        UpdateAddressPlaceholder();
    }

    private static string DisplayAddress(TabModel tab) =>
        tab.Url.StartsWith(Workspace.NewTabUrl, StringComparison.OrdinalIgnoreCase) ||
        tab.Url.StartsWith(Workspace.ReaderUrl, StringComparison.OrdinalIgnoreCase) ? "" : tab.DisplayUrl;

    private void UpdateAddressPlaceholder() =>
        AddressPlaceholder.Visibility = string.IsNullOrEmpty(AddressBar.Text) && !_addressFocused
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void AddressBar_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                CommitAddress();
                e.Handled = true;
                break;
            case Key.Escape:
                SuggestPopup.IsOpen = false;
                _addressTyping = false;
                _suppressAddress = true;
                AddressBar.Text = _ws.Active is null ? "" : DisplayAddress(_ws.Active);
                _suppressAddress = false;
                UpdateAddressPlaceholder();
                _ws.Active?.View.Focus();
                e.Handled = true;
                break;
            case Key.Down:
                MoveSuggestion(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSuggestion(-1);
                e.Handled = true;
                break;
            case Key.Tab:
                SuggestPopup.IsOpen = false;
                break;
        }
    }

    private void MoveSuggestion(int delta)
    {
        if (_suggestions.Count == 0) return;
        var index = SuggestList.SelectedIndex;
        index = index < 0 ? (delta > 0 ? 0 : _suggestions.Count - 1) : (index + delta + _suggestions.Count) % _suggestions.Count;
        SuggestList.SelectedIndex = index;
        SuggestList.ScrollIntoView(SuggestList.SelectedItem);
    }

    private void CommitAddress()
    {
        var text = AddressBar.Text.Trim();
        if (text.Length == 0) return;

        var target = (SuggestList.SelectedItem as Suggestion)?.Url;
        target ??= Omnibox.Resolve(text).Target;
        if (string.IsNullOrWhiteSpace(target)) return;

        SuggestPopup.IsOpen = false;
        _addressTyping = false;
        _ws.Navigate(target);
        _ws.Active?.View.Focus();
    }

    private void SuggestList_Click(object sender, MouseButtonEventArgs e)
    {
        if (SuggestList.SelectedItem is Suggestion suggestion)
        {
            _ws.Navigate(suggestion.Url);
            SuggestPopup.IsOpen = false;
            _ws.Active?.View.Focus();
        }
    }

    private async Task RebuildSuggestionsAsync()
    {
        var text = AddressBar.Text.Trim();
        _suggestions.Clear();
        SuggestList.SelectedIndex = -1;

        if (text.Length == 0 || !_addressFocused)
        {
            SuggestPopup.IsOpen = false;
            return;
        }

        var resolved = Omnibox.Resolve(text);
        if (resolved.IsUrl)
        {
            _suggestions.Add(new Suggestion(text, "перейти", resolved.Target, "\uE774", false));
        }
        else
        {
            _suggestions.Add(new Suggestion("Найти: " + text, "Яндекс", resolved.Target, "\uE721", true));
        }

        foreach (var item in _store.History(text, 6))
            _suggestions.Add(new Suggestion(string.IsNullOrWhiteSpace(item.Title) ? item.Url : item.Title,
                "история", item.Url, "\uE81C", false));

        foreach (var bookmark in _store.Bookmarks()
                     .Where(b => b.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                                 || b.Url.Contains(text, StringComparison.OrdinalIgnoreCase))
                     .Take(4))
            _suggestions.Add(new Suggestion(bookmark.Title, "закладка", bookmark.Url, "\uE734", false));

        if (!resolved.IsUrl && text.Length >= 2 && !text.StartsWith('!'))
        {
            _suggestCts?.Cancel();
            _suggestCts = new CancellationTokenSource();
            var token = _suggestCts.Token;

            try
            {
                var remote = await _suggest.GetAsync(text, token);
                if (token.IsCancellationRequested) return;

                foreach (var item in remote.Take(6))
                {
                    _suggestions.Add(new Suggestion(item, "Яндекс",
                        string.Format(Omnibox.DefaultSearch, Uri.EscapeDataString(item)), "\uE721", true));
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        SuggestPopup.IsOpen = _addressFocused && _suggestions.Count > 0;
    }

    // ---------- режим чтения и разделение экрана ----------

    private async void OpenReader()
    {
        var tab = _ws.Active;
        if (tab?.Core is null) return;

        try
        {
            UpdateStatus("Готовлю режим чтения…");
            var result = await ReaderService.ExtractAsync(tab.Core);
            if (!result.Ok)
            {
                UpdateStatus("Режим чтения: " + result.Reason);
                return;
            }

            await _ws.OpenReaderAsync(result.Title, result.Html, result.Source);
            UpdateStatus("Режим чтения открыт");
        }
        catch (Exception ex)
        {
            UpdateStatus("Режим чтения: " + ex.Message);
        }
    }

    private async Task OpenReadingItemAsync(long id)
    {
        var saved = _store.ReadingItem(id);
        if (saved is null)
        {
            UpdateStatus("Сохранённая статья не найдена");
            return;
        }
        if (!Workspace.IsSafeRemoteNavigationUrl(saved.Url))
        {
            UpdateStatus("У сохранённой статьи недопустимый адрес");
            return;
        }

        await _ws.OpenReaderAsync(saved.Title, saved.Html, saved.Url);
        UpdateStatus("Статья открыта из чтения");
    }

    private async Task SaveCurrentToReadingAsync()
    {
        var tab = _ws.Active;
        if (tab?.Core is null)
        {
            UpdateStatus("Нет активной страницы");
            return;
        }
        if (tab.Url.StartsWith(Workspace.ReaderUrl, StringComparison.OrdinalIgnoreCase))
        {
            UpdateStatus("Откройте исходную статью, чтобы сохранить её в чтение");
            return;
        }

        try
        {
            UpdateStatus("Сохраняю статью в чтение…");
            var result = await ReaderService.ExtractAsync(tab.Core);
            if (!result.Ok)
            {
                UpdateStatus("Не удалось сохранить в чтение: " + result.Reason);
                return;
            }
            if (!Workspace.IsSafeRemoteNavigationUrl(result.Source))
            {
                UpdateStatus("Не удалось сохранить: недопустимый адрес статьи");
                return;
            }

            _store.SaveReadingItem(result.Source, result.Title, result.Html, MakeExcerpt(result.Html));
            UpdateStatus("Статья сохранена в чтение");
            if (_panel == PanelKind.Reading) FillPanel(PanelKind.Reading);
        }
        catch (Exception ex)
        {
            UpdateStatus("Не удалось сохранить в чтение: " + ex.Message);
        }
    }

    private static string MakeExcerpt(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var text = Regex.Replace(html, "<[^>]+>", " ", RegexOptions.Singleline);
        text = System.Net.WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 220 ? text[..220] + "…" : text;
    }

    private void ToggleSplit()
    {
        if (!_ws.ToggleSplit())
        {
            UpdateStatus("Для разделения экрана нужна вторая живая вкладка");
            return;
        }

        UpdateStatus(_ws.IsSplit ? "Экран разделён: слева текущая, справа вторая" : "Разделение выключено");
        SyncAddressBar();
        UpdateChrome();
    }

    private void TabList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not TabModel tab) return;

        _ws.Activate(tab);

        var menu = new ContextMenu { PlacementTarget = TabList, Placement = PlacementMode.MousePoint };

        var pin = new MenuItem { Header = tab.IsPinned ? "Открепить" : "Закрепить", Icon = "\uE718" };
        pin.Click += (_, _) =>
        {
            tab.IsPinned = !tab.IsPinned;
            UpdateChrome();
        };
        menu.Items.Add(pin);

        var duplicate = new MenuItem { Header = "Дублировать вкладку", Icon = "\uE8C8" };
        duplicate.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(tab.Url)) _ = _ws.NewTabAsync(tab.Url); };
        menu.Items.Add(duplicate);

        var sleep = new MenuItem { Header = "Усыпить", Icon = "\uE823", IsEnabled = !tab.IsPinned };
        sleep.Click += (_, _) => { _ws.Sleep(tab); UpdateChrome(); };
        menu.Items.Add(sleep);

        var split = new MenuItem { Header = "Разделить с этой вкладкой", Icon = "\uE89F" };
        split.Click += (_, _) => ToggleSplit();
        menu.Items.Add(split);

        foreach (var (hex, name) in GroupPaletteNames)
        {
            var marked = string.Equals(tab.GroupColor, hex, StringComparison.OrdinalIgnoreCase);
            var colorItem = new MenuItem
            {
                Header = (marked ? "✓ " : "   ") + "Стая: " + name,
                Icon = "\uE735",
            };
            colorItem.Click += (_, _) =>
            {
                tab.GroupColor = hex;
                UpdateChrome();
            };
            menu.Items.Add(colorItem);
        }

        if (tab.HasGroup)
        {
            var ungroup = new MenuItem { Header = "Убрать из стаи", Icon = "\uE711" };
            ungroup.Click += (_, _) =>
            {
                tab.GroupColor = "";
                UpdateChrome();
            };
            menu.Items.Add(ungroup);

            var sameGroup = _ws.Tabs
                .Where(t => !ReferenceEquals(t, tab)
                            && string.Equals(t.GroupColor, tab.GroupColor, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (sameGroup.Count > 0)
            {
                var closeGroup = new MenuItem
                {
                    Header = $"Закрыть другие вкладки стаи ({sameGroup.Count})",
                    Icon = "\uE8BB",
                };
                closeGroup.Click += (_, _) =>
                {
                    foreach (var other in sameGroup) CloseTab(other);
                };
                menu.Items.Add(closeGroup);
            }
        }

        var siteHost = HostOf(tab.Url);
        if (!string.IsNullOrWhiteSpace(siteHost))
        {
            var sameSite = _ws.Tabs
                .Where(t => !ReferenceEquals(t, tab)
                            && string.Equals(HostOf(t.Url), siteHost, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (sameSite.Count > 0)
            {
                var groupColor = tab.HasGroup ? tab.GroupColor : TabModel.GroupColorPalette[3];
                var groupName = GroupPaletteNames
                    .FirstOrDefault(g => string.Equals(g.Hex, groupColor, StringComparison.OrdinalIgnoreCase)).Name ?? "голубая";
                var gather = new MenuItem
                {
                    Header = $"Собрать вкладки сайта в стаю ({sameSite.Count + 1}) — {groupName}",
                    Icon = "\uE735",
                };
                gather.Click += (_, _) =>
                {
                    tab.GroupColor = groupColor;
                    foreach (var other in sameSite) other.GroupColor = groupColor;
                    UpdateChrome();
                };
                menu.Items.Add(gather);

                var closeSite = new MenuItem
                {
                    Header = $"Закрыть другие вкладки сайта {siteHost} ({sameSite.Count})",
                    Icon = "\uE8BB",
                };
                closeSite.Click += (_, _) =>
                {
                    foreach (var other in sameSite) CloseTab(other);
                };
                menu.Items.Add(closeSite);
            }
        }

        menu.Items.Add(new Separator());

        var close = new MenuItem { Header = "Закрыть", Icon = "\uE711" };
        close.Click += (_, _) => CloseTab(tab);
        menu.Items.Add(close);

        var closeOthers = new MenuItem { Header = "Закрыть остальные", Icon = "\uE8BB" };
        closeOthers.Click += (_, _) =>
        {
            foreach (var other in _ws.Tabs.Where(t => !ReferenceEquals(t, tab)).ToList())
                CloseTab(other);
        };
        menu.Items.Add(closeOthers);

        menu.IsOpen = true;
        e.Handled = true;
    }
    // ================= поиск на странице =================

    private void ShowFind()
    {
        FindRow.Height = new GridLength(40);
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void HideFind()
    {
        FindRow.Height = new GridLength(0);
        FindBar.Visibility = Visibility.Collapsed;
        FindStatus.Text = "";
        _ws.Active?.View.Focus();
    }

    private async void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!FindBar.IsVisible) return;
        var text = FindBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            FindStatus.Text = "";
            return;
        }

        var found = await _ws.FindAsync(text);
        FindStatus.Text = found ? "найдено" : "нет совпадений";
    }

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = _ws.FindAsync(FindBox.Text, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            HideFind();
            e.Handled = true;
        }
    }

    private async void FindNext_Click(object sender, RoutedEventArgs e) =>
        FindStatus.Text = await _ws.FindAsync(FindBox.Text) ? "найдено" : "нет совпадений";

    private async void FindPrev_Click(object sender, RoutedEventArgs e) =>
        FindStatus.Text = await _ws.FindAsync(FindBox.Text, true) ? "найдено" : "нет совпадений";

    private void FindClose_Click(object sender, RoutedEventArgs e) => HideFind();

    // ================= панели =================

    private void Downloads_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Downloads);

    private void SideClose_Click(object sender, RoutedEventArgs e) => HidePanel();

    private void SideBookmarks_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Bookmarks);

    private void SideHistory_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.History);

    private void SideDownloads_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Downloads);

    private void SideNotes_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Notes);

    private void SideTabs_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Tabs);

    private void SideReading_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Reading);

    private void SideAddNote_Click(object sender, RoutedEventArgs e)
    {
        var tab = _ws.Active;
        var url = tab?.Url?.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true ? tab.Url : "";
        var pageTitle = tab?.Title ?? "";
        var dialog = new NoteEditWindow(url, pageTitle) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var title = string.IsNullOrWhiteSpace(dialog.NoteTitle)
            ? (string.IsNullOrWhiteSpace(pageTitle) ? url : pageTitle)
            : dialog.NoteTitle;
        _store.AddNote(url, title, dialog.NoteBody);
        UpdateStatus("Заметка сохранена");
        ShowPanel(PanelKind.Notes);
    }

    private void ShowPanel(PanelKind kind)
    {
        var switching = _panel != kind;
        _panel = kind;
        SidePanel.Visibility = Visibility.Visible;
        SideTitle.Text = kind switch
        {
            PanelKind.Bookmarks => "Закладки",
            PanelKind.History => "История",
            PanelKind.Downloads => "Загрузки",
            PanelKind.Notes => "Заметки",
            PanelKind.Reading => "Чтение",
            PanelKind.Tabs => "Вкладки и стаи",
            PanelKind.Blocked => "Заблокировано на странице",
            _ => "Панель",
        };
        if (switching && SideSearchBox.Text.Length > 0)
        {
            _suppressSideSearch = true;
            SideSearchBox.Text = "";
            _suppressSideSearch = false;
        }
        SideSearchHint.Visibility = SideSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SideActionsRow.Visibility = kind is PanelKind.History or PanelKind.Downloads or PanelKind.Bookmarks
            or PanelKind.Tabs or PanelKind.Reading
            ? Visibility.Visible
            : Visibility.Collapsed;
        SideActionButton.Content = kind switch
        {
            PanelKind.History => "Очистить историю",
            PanelKind.Downloads => "Очистить список",
            PanelKind.Bookmarks => "Импорт из HTML…",
            PanelKind.Tabs => "Усыпить фоновые",
            PanelKind.Reading => "Очистить чтение",
            _ => "",
        };
        FillPanel(kind);
    }

    private void SideActionButton_Click(object sender, RoutedEventArgs e)
    {
        switch (_panel)
        {
            case PanelKind.Bookmarks:
                ImportBookmarks();
                break;
            case PanelKind.History:
                if (MessageBox.Show("Удалить всю историю?", "Сойка", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
                _store.ClearHistory();
                FillPanel(PanelKind.History);
                UpdateStatus("История очищена");
                break;
            case PanelKind.Downloads:
                if (MessageBox.Show(
                        "Очистить список загрузок? Скачанные файлы на диске останутся.",
                        "Сойка", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
                _store.ClearDownloads();
                FillPanel(PanelKind.Downloads);
                UpdateStatus("Список загрузок очищен");
                break;
            case PanelKind.Tabs:
                SleepBackgroundTabs();
                break;
            case PanelKind.Reading:
                if (MessageBox.Show("Очистить библиотеку чтения? Сохранённые статьи будут удалены.",
                        "Сойка", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
                _store.ClearReadingItems();
                FillPanel(PanelKind.Reading);
                UpdateStatus("Библиотека чтения очищена");
                break;
        }
    }

    private void SleepBackgroundTabs()
    {
        var slept = 0;
        foreach (var tab in _ws.Tabs.ToList())
        {
            if (tab.IsSleeping || tab.IsPinned || tab.IsActive) continue;
            _ws.Sleep(tab);
            if (tab.IsSleeping) slept++;
        }

        UpdateChrome();
        if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
        UpdateStatus(slept > 0
            ? $"Усыплено фоновых вкладок: {slept}"
            : "Нечего усыплять: фоновые вкладки уже спят или закреплены");
    }

    private void SideSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SideSearchHint is not null)
            SideSearchHint.Visibility = string.IsNullOrEmpty(SideSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_suppressSideSearch || _panel == PanelKind.None) return;
        FillPanel(_panel);
    }

    private void HidePanel()
    {
        _panel = PanelKind.None;
        SidePanel.Visibility = Visibility.Collapsed;
        _panelItems.Clear();
    }

    private void FillPanel(PanelKind kind)
    {
        _panelItems.Clear();

        switch (kind)
        {
            case PanelKind.Bookmarks:
                foreach (var bookmark in _store.Bookmarks())
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(bookmark.Title) ? bookmark.Url : bookmark.Title,
                        ShortUrl(bookmark.Url), bookmark.Url, "\uE734", bookmark.Id));
                break;

            case PanelKind.History:
                foreach (var entry in _store.History("", 200))
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(entry.Title) ? entry.Url : entry.Title,
                        Store.FormatTime(entry.VisitedAt) + " · " + ShortUrl(entry.Url),
                        entry.Url, "\uE81C"));
                break;

            case PanelKind.Notes:
                foreach (var note in _store.Notes())
                {
                    var excerpt = note.Body.Replace("\r", " ").Replace("\n", " ").Trim();
                    if (excerpt.Length > 64) excerpt = excerpt[..64] + "…";
                    var subtitle = string.IsNullOrWhiteSpace(note.Url)
                        ? excerpt
                        : (excerpt.Length > 0 ? excerpt + " · " : "") + ShortUrl(note.Url);
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(note.Title) ? "Без названия" : note.Title,
                        subtitle, note.Url, "\uE8A5", note.Id, "note"));
                }
                break;

            case PanelKind.Reading:
                foreach (var saved in _store.ReadingItems())
                {
                    var readingTitle = string.IsNullOrWhiteSpace(saved.Title) ? ShortUrl(saved.Url) : saved.Title;
                    var readingExcerpt = saved.Excerpt.Length > 70 ? saved.Excerpt[..70] + "…" : saved.Excerpt;
                    var readingSubtitle = Store.FormatTime(saved.CreatedAt)
                                          + (readingExcerpt.Length > 0 ? " · " + readingExcerpt : "");
                    _panelItems.Add(new PanelItem(readingTitle, readingSubtitle, saved.Url, "\uE7BC", saved.Id, "reading"));
                }
                break;

            case PanelKind.Tabs:
                var groups = _ws.Tabs
                    .Where(t => t.HasGroup)
                    .GroupBy(t => t.GroupColor, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => Array.FindIndex(TabModel.GroupColorPalette,
                        c => string.Equals(c, g.Key, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                foreach (var group in groups)
                {
                    var groupTabs = group.ToList();
                    _panelItems.Add(new PanelItem(
                        $"Стая «{GroupName(group.Key)}» · {groupTabs.Count} {TabWord(groupTabs.Count)}",
                        "Двойной клик — к первой вкладке; правой — усыпить, снять или закрыть",
                        "", "\uE735", 0, "group:" + group.Key));
                }

                foreach (var tab in _ws.Tabs)
                {
                    var parts = new List<string>();
                    if (tab.IsActive) parts.Add("активная");
                    if (tab.IsPinned) parts.Add("закреплена");
                    if (tab.IsSleeping) parts.Add("спит");
                    if (tab.HasGroup) parts.Add("стая: " + GroupName(tab.GroupColor));
                    var tabUrlPart = ShortUrl(tab.Url);
                    if (!string.IsNullOrWhiteSpace(tabUrlPart)) parts.Add(tabUrlPart);
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(tab.Title) ? ShortUrl(tab.Url) : tab.Title,
                        string.Join(" · ", parts), tab.Url, "\uE7C4", 0, "tab:" + tab.Id));
                }
                break;

            case PanelKind.Blocked:
                var activeTab = _ws.Active;
                if (activeTab is not null)
                {
                    foreach (var entry in activeTab.BlockedLog)
                    {
                        var rule = entry.Rule ?? "";
                        if (rule.Length > 80) rule = rule[..80] + "…";
                        _panelItems.Add(new PanelItem(
                            ShortUrl(entry.Url),
                            rule.Length > 0 ? entry.Kind + " · " + rule : entry.Kind,
                            entry.Url, "\uE8D8"));
                    }
                }
                break;

            case PanelKind.Downloads:
                foreach (var download in _store.Downloads())
                {
                    var size = download.Total > 0
                        ? $"{HumanSize(download.Received)} из {HumanSize(download.Total)}"
                        : HumanSize(download.Received);
                    _panelItems.Add(new PanelItem(
                        Path.GetFileName(download.Path) is { Length: > 0 } name ? name : download.Url,
                        $"{size} · {TranslateState(download.State)}", download.Path, "\uE896", download.Id, download.State));
                }
                break;
        }

        var query = (SideSearchBox?.Text ?? "").Trim();
        if (query.Length > 0)
        {
            for (var i = _panelItems.Count - 1; i >= 0; i--)
            {
                var item = _panelItems[i];
                var matches = item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || item.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || item.Url.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!matches) _panelItems.RemoveAt(i);
            }
        }

        var visibleCount = _panelItems.Count;
        if (_panelItems.Count == 0)
        {
            _panelItems.Add(new PanelItem("Пусто", "Пока ничего нет", "", "\uE946"));
        }

        if (SideCountText is not null)
        {
            var count = _panel == PanelKind.Tabs
                ? _panelItems.Count(i => i.State.StartsWith("tab:", StringComparison.Ordinal))
                : visibleCount;
            var word = _panel == PanelKind.Tabs ? TabWord(count)
                : _panel == PanelKind.Reading ? ArticleWord(count)
                : RecordWord(count);
            SideCountText.Text = count == 0 ? "Пусто" : $"{count} {word}";
        }
    }

    private static string ArticleWord(int count)
    {
        var n = Math.Abs(count) % 100;
        if (n is >= 11 and <= 14) return "статей";
        return (n % 10) switch
        {
            1 => "статья",
            2 or 3 or 4 => "статьи",
            _ => "статей",
        };
    }

    private static string RecordWord(int count)
    {
        var n = Math.Abs(count) % 100;
        if (n is >= 11 and <= 14) return "записей";
        return (n % 10) switch
        {
            1 => "запись",
            2 or 3 or 4 => "записи",
            _ => "записей",
        };
    }

    private void SideList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SideList.SelectedItem is not PanelItem item) return;

        if (_panel == PanelKind.Tabs)
        {
            if (item.State.StartsWith("group:", StringComparison.Ordinal))
            {
                ActivateFirstInGroup(item.State["group:".Length..]);
                return;
            }
            if (item.State.StartsWith("tab:", StringComparison.Ordinal))
            {
                ActivateTabById(item.State["tab:".Length..]);
                return;
            }
            return;
        }

        if (_panel == PanelKind.Reading && item.State == "reading")
        {
            _ = OpenReadingItemAsync(item.Id);
            return;
        }

        if (_panel == PanelKind.Notes)
        {
            if (!string.IsNullOrWhiteSpace(item.Url)) _ = _ws.NewTabAsync(item.Url);
            else EditNote(item.Id);
            return;
        }

        if (string.IsNullOrWhiteSpace(item.Url)) return;

        if (_panel == PanelKind.Blocked)
        {
            Clipboard.SetText(item.Url);
            UpdateStatus("URL скопирован: " + item.Url);
            return;
        }

        if (_panel == PanelKind.Downloads)
        {
            if (File.Exists(item.Url))
                Process.Start(new ProcessStartInfo(item.Url) { UseShellExecute = true });
            else
                UpdateStatus("Файл уже удалён с диска");
            return;
        }

        _ = _ws.NewTabAsync(item.Url);
    }

    private void ActivateTabById(string id)
    {
        var tab = _ws.Tabs.FirstOrDefault(t => t.Id == id);
        if (tab is not null) _ws.Activate(tab);
    }

    private void ActivateFirstInGroup(string color)
    {
        var tab = _ws.Tabs.FirstOrDefault(t => string.Equals(t.GroupColor, color, StringComparison.OrdinalIgnoreCase));
        if (tab is null)
        {
            UpdateStatus("В этой стае больше нет вкладок");
            return;
        }
        _ws.Activate(tab);
    }

    private static string GroupName(string hex) =>
        GroupPaletteNames.FirstOrDefault(g => string.Equals(g.Hex, hex, StringComparison.OrdinalIgnoreCase)).Name ?? "без цвета";

    private void EditNote(long id)
    {
        var note = _store.Notes().FirstOrDefault(n => n.Id == id);
        if (note is null) return;

        var dialog = new NoteEditWindow(note.Url, note.Title, note.Body, note.Id) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        _store.UpdateNote(note.Id, string.IsNullOrWhiteSpace(dialog.NoteTitle) ? note.Title : dialog.NoteTitle, dialog.NoteBody);
        UpdateStatus("Заметка обновлена");
        if (_panel == PanelKind.Notes) FillPanel(PanelKind.Notes);
    }

    private void SideList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not PanelItem item) return;

        if (_panel == PanelKind.Tabs)
        {
            if (item.State.StartsWith("group:", StringComparison.Ordinal))
            {
                var hex = item.State["group:".Length..];
                var groupTabs = _ws.Tabs
                    .Where(t => string.Equals(t.GroupColor, hex, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (groupTabs.Count == 0) return;

                var groupName = GroupName(hex);
                var groupMenu = new ContextMenu { PlacementTarget = SideList, Placement = PlacementMode.MousePoint };
                groupMenu.Items.Add(SimpleItem("Перейти к первой вкладке", "\uE8A7", () => ActivateFirstInGroup(hex)));
                groupMenu.Items.Add(SimpleItem("Усыпить вкладки стаи", "\uE823", () =>
                {
                    var slept = 0;
                    foreach (var tab in groupTabs.ToList())
                    {
                        if (tab.IsSleeping || tab.IsPinned || tab.IsActive) continue;
                        _ws.Sleep(tab);
                        if (tab.IsSleeping) slept++;
                    }
                    UpdateChrome();
                    if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                    UpdateStatus(slept > 0
                        ? $"Усыплено вкладок стаи «{groupName}»: {slept}"
                        : $"В стае «{groupName}» нечего усыплять");
                }));
                groupMenu.Items.Add(SimpleItem("Снять стаю (оставить вкладки)", "\uE894", () =>
                {
                    foreach (var tab in groupTabs.ToList()) tab.GroupColor = "";
                    UpdateChrome();
                    if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                    UpdateStatus($"Стая «{groupName}» снята");
                }));
                groupMenu.Items.Add(new Separator());
                groupMenu.Items.Add(SimpleItem(
                    $"Закрыть стаю ({groupTabs.Count} {TabWord(groupTabs.Count)})", "\uE74D", () =>
                {
                    if (MessageBox.Show(
                            $"Закрыть все вкладки стаи «{groupName}» ({groupTabs.Count})?",
                            "Сойка", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                        return;
                    foreach (var tab in groupTabs.ToList())
                    {
                        if (_ws.Tabs.Contains(tab)) CloseTab(tab);
                    }
                    if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                    UpdateStatus($"Стая «{groupName}» закрыта");
                }));
                groupMenu.IsOpen = true;
                e.Handled = true;
                return;
            }

            if (item.State.StartsWith("tab:", StringComparison.Ordinal))
            {
                var tab = _ws.Tabs.FirstOrDefault(t => t.Id == item.State["tab:".Length..]);
                if (tab is null) return;

                var tabMenu = new ContextMenu { PlacementTarget = SideList, Placement = PlacementMode.MousePoint };
                tabMenu.Items.Add(SimpleItem("Перейти к вкладке", "\uE8A7", () =>
                {
                    _ws.Activate(tab);
                    if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                }));
                tabMenu.Items.Add(SimpleItem(tab.IsPinned ? "Открепить вкладку" : "Закрепить вкладку", "\uE840", () =>
                {
                    tab.IsPinned = !tab.IsPinned;
                    UpdateChrome();
                    if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                }));

                var sleepItem = new MenuItem
                {
                    Header = "Усыпить вкладку",
                    Icon = "\uE823",
                    IsEnabled = !tab.IsPinned && !tab.IsActive && !tab.IsSleeping,
                };
                sleepItem.Click += (_, _) =>
                {
                    _ws.Sleep(tab);
                    UpdateChrome();
                    if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                };
                tabMenu.Items.Add(sleepItem);

                if (!string.IsNullOrWhiteSpace(tab.Url))
                {
                    tabMenu.Items.Add(SimpleItem("Копировать адрес", "\uE8C8", () =>
                    {
                        Clipboard.SetText(tab.Url);
                        UpdateStatus("Адрес скопирован");
                    }));
                }

                if (tab.HasGroup)
                {
                    var groupName = GroupName(tab.GroupColor);
                    tabMenu.Items.Add(SimpleItem($"Убрать из стаи «{groupName}»", "\uE711", () =>
                    {
                        tab.GroupColor = "";
                        UpdateChrome();
                        if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                    }));
                }

                tabMenu.Items.Add(new Separator());
                tabMenu.Items.Add(SimpleItem("Закрыть вкладку", "\uE74D", () =>
                {
                    CloseTab(tab);
                    if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
                }));
                tabMenu.IsOpen = true;
                e.Handled = true;
            }
            return;
        }

        if (_panel == PanelKind.Reading && item.State == "reading")
        {
            var saved = _store.ReadingItem(item.Id);
            if (saved is null) return;

            var readingMenu = new ContextMenu { PlacementTarget = SideList, Placement = PlacementMode.MousePoint };
            readingMenu.Items.Add(SimpleItem("Открыть в читалке", "\uE7BC", () => _ = OpenReadingItemAsync(saved.Id)));
            if (Workspace.IsSafeRemoteNavigationUrl(saved.Url))
                readingMenu.Items.Add(SimpleItem("Открыть исходную страницу", "\uE8A7", () => _ = _ws.NewTabAsync(saved.Url)));
            if (!string.IsNullOrWhiteSpace(saved.Url))
            {
                readingMenu.Items.Add(SimpleItem("Копировать адрес", "\uE8C8", () =>
                {
                    Clipboard.SetText(saved.Url);
                    UpdateStatus("Адрес скопирован");
                }));
            }
            readingMenu.Items.Add(new Separator());
            readingMenu.Items.Add(SimpleItem("Удалить из чтения", "\uE74D", () =>
            {
                _store.RemoveReadingItem(saved.Id);
                UpdateStatus("Статья удалена из чтения");
                FillPanel(PanelKind.Reading);
            }));
            readingMenu.IsOpen = true;
            e.Handled = true;
            return;
        }

        if (_panel == PanelKind.Notes && item.State == "note")
        {
            var note = _store.Notes().FirstOrDefault(n => n.Id == item.Id);
            if (note is null) return;

            var menu = new ContextMenu { PlacementTarget = SideList, Placement = PlacementMode.MousePoint };

            var open = new MenuItem { Header = "Открыть", Icon = "\uE8A7", IsEnabled = !string.IsNullOrWhiteSpace(note.Url) };
            open.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(note.Url)) _ = _ws.NewTabAsync(note.Url); };
            menu.Items.Add(open);

            var edit = new MenuItem { Header = "Изменить…", Icon = "\uE70F" };
            edit.Click += (_, _) => EditNote(note.Id);
            menu.Items.Add(edit);

            if (!string.IsNullOrWhiteSpace(note.Url))
            {
                var copy = new MenuItem { Header = "Копировать адрес", Icon = "\uE8C8" };
                copy.Click += (_, _) => { Clipboard.SetText(note.Url); UpdateStatus("Адрес скопирован"); };
                menu.Items.Add(copy);
            }

            menu.Items.Add(new Separator());

            var remove = new MenuItem { Header = "Удалить заметку", Icon = "\uE74D" };
            remove.Click += (_, _) =>
            {
                _store.RemoveNote(note.Id);
                UpdateStatus("Заметка удалена");
                FillPanel(PanelKind.Notes);
            };
            menu.Items.Add(remove);

            menu.IsOpen = true;
            e.Handled = true;
            return;
        }

        if (_panel == PanelKind.Bookmarks)
        {
            var bookmark = _store.Bookmarks().FirstOrDefault(b => b.Id == item.Id);
            if (bookmark is null || string.IsNullOrWhiteSpace(bookmark.Url)) return;

            var menu = new ContextMenu { PlacementTarget = SideList, Placement = PlacementMode.MousePoint };
            menu.Items.Add(SimpleItem("Открыть", "\uE8A7", () => _ = _ws.NewTabAsync(bookmark.Url)));
            menu.Items.Add(SimpleItem("Открыть в текущей вкладке", "\uE8A7", () => _ws.Navigate(bookmark.Url)));
            menu.Items.Add(SimpleItem("Копировать адрес", "\uE8C8", () =>
            {
                Clipboard.SetText(bookmark.Url);
                UpdateStatus("Адрес скопирован");
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(SimpleItem("Удалить закладку", "\uE74D", () =>
            {
                _store.RemoveBookmark(bookmark.Id);
                if (_ws.Active is not null && string.Equals(_ws.Active.Url, bookmark.Url, StringComparison.OrdinalIgnoreCase))
                    _ws.Active.IsBookmarked = false;
                UpdateStatus("Закладка удалена");
                FillPanel(PanelKind.Bookmarks);
            }));

            menu.IsOpen = true;
            e.Handled = true;
            return;
        }

        if (_panel == PanelKind.History)
        {
            if (string.IsNullOrWhiteSpace(item.Url)) return;

            var menu = new ContextMenu { PlacementTarget = SideList, Placement = PlacementMode.MousePoint };
            menu.Items.Add(SimpleItem("Открыть", "\uE8A7", () => _ = _ws.NewTabAsync(item.Url)));
            menu.Items.Add(SimpleItem("Открыть в текущей вкладке", "\uE8A7", () => _ws.Navigate(item.Url)));
            menu.Items.Add(SimpleItem("Копировать адрес", "\uE8C8", () =>
            {
                Clipboard.SetText(item.Url);
                UpdateStatus("Адрес скопирован");
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(SimpleItem("Удалить из истории", "\uE74D", () =>
            {
                _store.RemoveHistory(item.Url);
                UpdateStatus("Запись удалена из истории");
                FillPanel(PanelKind.History);
            }));

            if (Uri.TryCreate(item.Url, UriKind.Absolute, out var historyUri)
                && historyUri.Scheme is "http" or "https"
                && !string.IsNullOrWhiteSpace(historyUri.Host))
            {
                var host = historyUri.Host;
                menu.Items.Add(SimpleItem($"Удалить все записи сайта {host}", "\uE74D", () =>
                {
                    var removed = _store.RemoveHistorySite(host);
                    UpdateStatus($"Удалено записей сайта {host}: {removed}");
                    FillPanel(PanelKind.History);
                }));
            }

            menu.IsOpen = true;
            e.Handled = true;
            return;
        }

        if (_panel == PanelKind.Downloads && item.Id > 0)
        {
            var download = _store.Downloads().FirstOrDefault(d => d.Id == item.Id);
            if (download is null) return;

            var menu = new ContextMenu { PlacementTarget = SideList, Placement = PlacementMode.MousePoint };
            var exists = File.Exists(download.Path) && !Directory.Exists(download.Path);

            var open = new MenuItem { Header = "Открыть файл", Icon = "\uE8A7", IsEnabled = exists };
            open.Click += (_, _) =>
            {
                if (!File.Exists(download.Path)) return;
                try { Process.Start(new ProcessStartInfo(download.Path) { UseShellExecute = true }); }
                catch (Exception ex) { UpdateStatus("Не удалось открыть файл: " + ex.Message); }
            };
            menu.Items.Add(open);

            var folder = new MenuItem { Header = "Показать в папке", Icon = "\uE8B7", IsEnabled = exists };
            folder.Click += (_, _) =>
            {
                if (!File.Exists(download.Path))
                {
                    UpdateStatus("Файл уже удалён с диска");
                    return;
                }
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{download.Path}\"")
                    {
                        UseShellExecute = true,
                    });
                }
                catch (Exception ex)
                {
                    UpdateStatus("Не удалось открыть папку: " + ex.Message);
                }
            };
            menu.Items.Add(folder);

            menu.Items.Add(SimpleItem("Копировать ссылку", "\uE8C8", () =>
            {
                if (string.IsNullOrWhiteSpace(download.Url)) return;
                Clipboard.SetText(download.Url);
                UpdateStatus("Ссылка на скачивание скопирована");
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(SimpleItem("Удалить запись", "\uE74D", () =>
            {
                _store.RemoveDownload(download.Id);
                UpdateStatus("Запись о загрузке удалена");
                FillPanel(PanelKind.Downloads);
            }));

            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    private static MenuItem SimpleItem(string header, string glyph, Action action)
    {
        var item = new MenuItem { Header = header, Icon = glyph };
        item.Click += (_, _) => action();
        return item;
    }

    private static string ShortUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var text = uri.Host + uri.PathAndQuery;
            return text.Length > 70 ? text[..70] + "…" : text;
        }
        catch
        {
            return url;
        }
    }

    private static string HumanSize(long bytes)
    {
        if (bytes <= 0) return "0 КБ";
        string[] units = { "Б", "КБ", "МБ", "ГБ" };
        var value = (double)bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return $"{value:0.#} {units[index]}";
    }

    private static string TranslateState(string state) => state switch
    {
        "InProgress" => "качается",
        "Completed" => "готово",
        "Interrupted" => "прервано",
        _ => state,
    };

    // ================= меню =================

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();

        menu.Items.Add(Item("Новая вкладка", "\uE710", () => _ = _ws.NewTabAsync()));
        menu.Items.Add(Item("Вернуть закрытую", "\uE7A7", ReopenTab));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("История", "\uE81C", () => ShowPanel(PanelKind.History)));
        menu.Items.Add(Item("Закладки", "\uE734", () => ShowPanel(PanelKind.Bookmarks)));
        menu.Items.Add(Item("Загрузки", "\uE896", () => ShowPanel(PanelKind.Downloads)));
        menu.Items.Add(Item("Заметки", "\uE8A5", () => ShowPanel(PanelKind.Notes)));
        menu.Items.Add(Item("Библиотека чтения", "\uE7BC", () => ShowPanel(PanelKind.Reading)));
        menu.Items.Add(Item("Вкладки и стаи", "\uE7C4", () => ShowPanel(PanelKind.Tabs)));
        menu.Items.Add(Item("Добавить заметку…", "\uE70B", () => SideAddNote_Click(this, new RoutedEventArgs())));
        menu.Items.Add(Item("Сохранить окно как пространство…", "\uE8B7", () => _ = SaveWorkspaceAsync()));
        menu.Items.Add(Item("Настройки", "\uE713", OpenSettings));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Импорт закладок из HTML…", "\uE8B5", ImportBookmarks));
        menu.Items.Add(Item("Обновить фильтры", "\uE895", () => _ = UpdateFiltersAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Режим чтения", "\uE7BC", OpenReader));
        menu.Items.Add(Item("Сохранить статью в чтение", "\uE74E", () => _ = SaveCurrentToReadingAsync()));
        menu.Items.Add(Item("Разделить экран", "\uE89F", ToggleSplit));
        menu.Items.Add(Item("Найти на странице", "\uE721", ShowFind));
        menu.Items.Add(Item("Скриншот страницы", "\uE722", () => _ = TakeScreenshotAsync()));
        menu.Items.Add(Item("Печать", "\uE749", _ws.Print));
        menu.Items.Add(Item("Сохранить страницу в PDF…", "\uE74E", () => _ = ExportPdfAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Инструменты разработчика", "\uE943", _ws.OpenDevTools));
        menu.Items.Add(Item("О Сойке", "\uE946", ShowAbout));

        menu.PlacementTarget = sender as UIElement;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;

        static MenuItem Item(string header, string glyph, Action action)
        {
            var item = new MenuItem { Header = header, Icon = glyph };
            item.Click += (_, _) => action();
            return item;
        }
    }

    private void ImportBookmarks()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Экспорт закладок",
            Filter = "HTML-файл закладок (*.html;*.htm)|*.html;*.htm|Все файлы (*.*)|*.*",
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var html = File.ReadAllText(dialog.FileName);
            var items = BookmarkImporter.Parse(html);
            foreach (var (url, title) in items) _store.AddBookmark(url, title);
            UpdateStatus($"Импортировано закладок: {items.Count}");
            if (_panel == PanelKind.Bookmarks) FillPanel(PanelKind.Bookmarks);
        }
        catch (Exception ex)
        {
            UpdateStatus("Импорт не вышел: " + ex.Message);
        }
    }

    private async Task AutoUpdateFiltersAsync()
    {
        if (_filtersUpdating) return;
        if (_store.Get("filters.auto", "1") != "1") return;

        var last = long.TryParse(_store.Get("filters.updated_at", "0"), out var saved) ? saved : 0;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var due = now - last >= 3 * 24 * 60 * 60;
        if (!due) return;

        App.Log("filters auto update: due");
        await UpdateFiltersAsync(silent: true);
    }

    private async Task UpdateFiltersAsync(bool silent = false)
    {
        if (_filtersUpdating)
        {
            if (!silent) UpdateStatus("Списки фильтров уже обновляются…");
            return;
        }

        _filtersUpdating = true;
        if (!silent) UpdateStatus("Обновляю списки фильтров…");
        App.Log("filters update: start" + (silent ? " (auto)" : ""));
        try
        {
            var updater = new FilterUpdater();
            var (files, error) = await updater.UpdateAsync(Path.Combine(App.Root, "filters"),
                message => App.Log("filters " + message));

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var filtersDir = Path.Combine(App.Root, "filters");
            _native?.Dispose();
            _native = NativeFilterEngine.TryCreate(filtersDir, Path.Combine(App.Root, "filters.cache"), out var nativeStatus);
            _ws.Native = _native;

            if (_native is null)
            {
                _blocker.Clear();
                _blocker.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "assets", "filters"));
                _blocker.LoadFromDirectory(filtersDir);
            }

            watch.Stop();
            App.Log($"filters reloaded: engine={(nativeStatus.Length > 0 ? nativeStatus : "managed")} {watch.ElapsedMilliseconds}мс");
            if (error is null)
                _store.Set("filters.updated_at", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());

            if (!silent)
            {
                UpdateStatus(error is null
                    ? $"Фильтры обновлены: файлов {files}, {(nativeStatus.Length > 0 ? nativeStatus : "managed")}"
                    : $"Фильтры: {error}");
            }
            else
            {
                UpdateStatus(error is null
                    ? $"Фильтры обновлены автоматически: файлов {files}"
                    : $"Автообновление фильтров: {error}");
            }
        }
        catch (Exception ex)
        {
            App.Log("filters update failed: " + ex);
            UpdateStatus("Фильтры: " + ex.Message);
        }
        finally
        {
            _filtersUpdating = false;
        }
    }
    // ---------- исключение по правилу ----------

    private void DisableCurrentRule()
    {
        var raw = _native?.LastRule;
        if (string.IsNullOrWhiteSpace(raw))
        {
            UpdateStatus("Нет правила для исключения");
            return;
        }

        var match = Regex.Match(raw, @"^\d+:\d+:\s*(.+)$");
        var rule = match.Success ? match.Groups[1].Value.Trim() : raw.Trim();
        if (rule.Length < 4 || rule.StartsWith("@@", StringComparison.Ordinal))
        {
            UpdateStatus("Правило не подходит для исключения: " + rule);
            return;
        }

        var exception = "@@" + rule;
        var file = Path.Combine(App.Root, "filters", "99-user-exceptions.txt");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var existing = File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
            if (existing.Contains(exception, StringComparer.OrdinalIgnoreCase))
            {
                UpdateStatus("Такое исключение уже есть");
                return;
            }

            File.AppendAllText(file, Environment.NewLine + "# " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + Environment.NewLine + exception + Environment.NewLine);

            _native?.Dispose();
            _native = NativeFilterEngine.TryCreate(Path.Combine(App.Root, "filters"),
                Path.Combine(App.Root, "filters.cache"), out var status);
            _ws.Native = _native;
            _ws.ReloadActive();

            UpdateStatus("Исключение добавлено: " + exception + " · " + status);
        }
        catch (Exception ex)
        {
            UpdateStatus("Не вышло добавить исключение: " + ex.Message);
        }
    }
    private void ReopenTab()
    {
        var last = _store.RecentlyClosed(1).FirstOrDefault();
        if (last is null)
        {
            UpdateStatus("Закрытых вкладок нет");
            return;
        }

        _store.RemoveClosedTab(last.Id);
        _ = _ws.NewTabAsync(last.Url);
        UpdateStatus("Возвращена вкладка: " + (string.IsNullOrWhiteSpace(last.Title) ? last.Url : last.Title));
    }

    private void ShowAbout()
    {
        MessageBox.Show(
            $"Сойка {App.Version} — личный браузер.\n\n" +
            $"Движок страниц: WebView2 {App.WebEnvironment?.BrowserVersionString}\n" +
            $"Движок фильтров: {(_native is { Loaded: true } ? "adblock-rust" : "C#")}\n" +
            $"Правил блокировки: {_blocker.BlockRuleCount}, косметических: {_blocker.CosmeticCount}\n" +
            $"История: {_store.History("", 1).Count} записей в базе\n\n" +
            "Ctrl+K — палитра команд, Ctrl+T — новая вкладка,\nCtrl+Shift+A — поиск по вкладкам,\nCtrl+Alt+S — показать Сойку из любого окна (глобально, отключается в настройках).",
            "О Сойке");
    }

    private async Task ExportPdfAsync()
    {
        var tab = _ws.Active;
        if (tab?.Core is null) return;

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить страницу в PDF",
            Filter = "PDF-документ (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            FileName = SafeFileName(tab.Title) + ".pdf",
        };
        if (dialog.ShowDialog(this) != true) return;

        await ExportPdfToPathAsync(dialog.FileName);
    }

    private async Task ExportPdfToPathAsync(string path)
    {
        UpdateStatus("Сохраняю страницу в PDF…");
        try
        {
            var ok = await _ws.SavePdfAsync(path);
            UpdateStatus(ok ? "PDF сохранён: " + path : "Не удалось сохранить PDF");
        }
        catch (Exception ex)
        {
            App.Log("pdf export: " + ex.Message);
            UpdateStatus("PDF: " + ex.Message);
        }
    }

    private static string SafeFileName(string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? "soyka-page" : title.Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        if (name.Length > 80) name = name[..80];
        return string.IsNullOrWhiteSpace(name) ? "soyka-page" : name;
    }

    private async Task TakeScreenshotAsync()
    {
        try
        {
            var file = await _ws.ScreenshotAsync();
            UpdateStatus(file is null ? "Нечего снимать" : "Снимок: " + file);
        }
        catch (Exception ex)
        {
            UpdateStatus("Скриншот не вышел: " + ex.Message);
        }
    }

    // ================= контекстное меню страницы =================

    private void ShowPageMenu(TabModel tab, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        args.Handled = true;

        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.Relative };
        var position = Mouse.GetPosition(this);
        menu.HorizontalOffset = position.X;
        menu.VerticalOffset = position.Y;

        // пункты зависят от того, по чему щёлкнули: ссылка, картинка, выделенный текст или пустое место
        var target = args.ContextMenuTarget;
        if (target is not null)
        {
            if (target.HasLinkUri && !string.IsNullOrWhiteSpace(target.LinkUri))
            {
                var link = target.LinkUri!;
                menu.Items.Add(Item("Открыть ссылку в новой вкладке", "\uE8A7", () => OpenRemoteUrl(link)));
                menu.Items.Add(Item("Копировать адрес ссылки", "\uE8C8", () =>
                {
                    Clipboard.SetText(link);
                    UpdateStatus("Адрес ссылки скопирован");
                }));
                if (target.HasLinkText && !string.IsNullOrWhiteSpace(target.LinkText))
                {
                    var linkText = target.LinkText;
                    menu.Items.Add(Item("Копировать текст ссылки", "\uE8C8", () => Clipboard.SetText(linkText)));
                }
                menu.Items.Add(new Separator());
            }

            if (target.Kind == CoreWebView2ContextMenuTargetKind.Image
                && target.HasSourceUri && !string.IsNullOrWhiteSpace(target.SourceUri))
            {
                var source = target.SourceUri!;
                menu.Items.Add(Item("Открыть картинку в новой вкладке", "\uE8A7", () => OpenRemoteUrl(source)));
                menu.Items.Add(Item("Копировать адрес картинки", "\uE8C8", () =>
                {
                    Clipboard.SetText(source);
                    UpdateStatus("Адрес картинки скопирован");
                }));
                menu.Items.Add(new Separator());
            }

            if (!string.IsNullOrWhiteSpace(target.SelectionText))
            {
                var selection = target.SelectionText.Trim();
                var preview = selection.Length > 28 ? selection[..28] + "…" : selection;
                menu.Items.Add(Item($"Найти в Яндексе: «{preview}»", "\uE721", () =>
                    _ = _ws.NewTabAsync(string.Format(Omnibox.DefaultSearch, Uri.EscapeDataString(selection)))));
                menu.Items.Add(new Separator());
            }
        }

        menu.Items.Add(Item("Назад", "\uE72B", () => tab.Core?.GoBack(), tab.Core?.CanGoBack == true));
        menu.Items.Add(Item("Вперёд", "\uE72A", () => tab.Core?.GoForward(), tab.Core?.CanGoForward == true));
        menu.Items.Add(Item("Обновить", "\uE72C", () => tab.Core?.Reload()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Копировать адрес страницы", "\uE8C8", () =>
        {
            if (!string.IsNullOrWhiteSpace(tab.Url)) Clipboard.SetText(tab.Url);
        }));
        menu.Items.Add(Item("Копировать выделенное", "\uE8C8", () => _ = CopySelectionAsync(tab)));
        menu.Items.Add(Item("Добавить заметку о странице…", "\uE70B", () =>
            SideAddNote_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Скриншот", "\uE722", () => _ = TakeScreenshotAsync()));
        menu.Items.Add(Item("Инструменты разработчика", "\uE943", () => tab.Core?.OpenDevToolsWindow()));

        menu.IsOpen = true;

        static MenuItem Item(string header, string glyph, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, Icon = glyph, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
    }

    private static async Task CopySelectionAsync(TabModel tab)
    {
        try
        {
            var json = await tab.Core!.ExecuteScriptAsync("window.getSelection().toString()");
            var text = System.Text.Json.JsonSerializer.Deserialize<string>(json);
            if (!string.IsNullOrWhiteSpace(text)) Clipboard.SetText(text!);
        }
        catch
        {
            // выделение взять не удалось — молчим
        }
    }

    // ================= палитра команд =================

    private void BuildCommands()
    {
        _commands.Add(new CommandEntry("new-tab", "Новая вкладка", "Ctrl+T", "\uE710", () => _ = _ws.NewTabAsync()));
        _commands.Add(new CommandEntry("tab-search", "Поиск по вкладкам", "Ctrl+Shift+A", "\uE721", () => ShowPalette("", tabsOnly: true)));
        _commands.Add(new CommandEntry("close-tab", "Закрыть вкладку", "Ctrl+W", "\uE711", () =>
        {
            if (_ws.Active is not null) CloseTab(_ws.Active);
        }));
        _commands.Add(new CommandEntry("reopen-tab", "Вернуть закрытую вкладку", "Ctrl+Shift+T", "\uE7A7", ReopenTab));
        _commands.Add(new CommandEntry("bookmark", "В закладки", "Ctrl+D", "\uE734", ToggleBookmark));
        _commands.Add(new CommandEntry("reader", "Режим чтения", "Ctrl+Shift+R", "\uE7BC", OpenReader));
        _commands.Add(new CommandEntry("save-reading", "Сохранить статью в чтение", "", "\uE74E", () => _ = SaveCurrentToReadingAsync()));
        _commands.Add(new CommandEntry("split", "Разделить экран", "Ctrl+Shift+E", "\uE89F", ToggleSplit));
        _commands.Add(new CommandEntry("find", "Найти на странице", "Ctrl+F", "\uE721", ShowFind));
        _commands.Add(new CommandEntry("screenshot", "Скриншот страницы", "Ctrl+Shift+S", "\uE722", () => _ = TakeScreenshotAsync()));
        _commands.Add(new CommandEntry("print", "Печать", "Ctrl+P", "\uE749", _ws.Print));
        _commands.Add(new CommandEntry("export-pdf", "Сохранить страницу в PDF", "", "\uE74E", () => _ = ExportPdfAsync()));
        _commands.Add(new CommandEntry("history", "История", "Ctrl+H", "\uE81C", () => ShowPanel(PanelKind.History)));
        _commands.Add(new CommandEntry("bookmarks", "Закладки", "", "\uE734", () => ShowPanel(PanelKind.Bookmarks)));
        _commands.Add(new CommandEntry("downloads", "Загрузки", "Ctrl+J", "\uE896", () => ShowPanel(PanelKind.Downloads)));
        _commands.Add(new CommandEntry("notes", "Заметки", "", "\uE8A5", () => ShowPanel(PanelKind.Notes)));
        _commands.Add(new CommandEntry("reading", "Библиотека чтения", "", "\uE7BC", () => ShowPanel(PanelKind.Reading)));
        _commands.Add(new CommandEntry("tabs-panel", "Вкладки и стаи", "", "\uE7C4", () => ShowPanel(PanelKind.Tabs)));
        _commands.Add(new CommandEntry("sleep-background", "Усыпить фоновые вкладки", "", "\uE823", SleepBackgroundTabs));
        _commands.Add(new CommandEntry("add-note", "Добавить заметку о странице", "", "\uE70B", () => SideAddNote_Click(this, new RoutedEventArgs())));
        _commands.Add(new CommandEntry("save-workspace", "Сохранить окно как пространство", "", "\uE8B7", () => _ = SaveWorkspaceAsync()));
        _commands.Add(new CommandEntry("zoom-reset", "Масштаб 100%", "Ctrl+0", "\uE71E", () => _ = _ws.SetZoomAsync(1.0)));
        _commands.Add(new CommandEntry("fullscreen", "Полный экран", "F11", "\uE740", () => SetFullscreen(!_isFullscreen)));
        _commands.Add(new CommandEntry("devtools", "Инструменты разработчика", "F12", "\uE943", _ws.OpenDevTools));
        _commands.Add(new CommandEntry("clear-history", "Очистить историю", "", "\uE74D", () =>
        {
            if (MessageBox.Show("Удалить всю историю?", "Сойка", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
            {
                _store.ClearHistory();
                if (_panel == PanelKind.History) FillPanel(PanelKind.History);
            }
        }));
        _commands.Add(new CommandEntry("clear-downloads", "Очистить список загрузок", "", "\uE74D", () =>
        {
            if (MessageBox.Show("Очистить список загрузок? Файлы на диске останутся.", "Сойка", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
            {
                _store.ClearDownloads();
                if (_panel == PanelKind.Downloads) FillPanel(PanelKind.Downloads);
                UpdateStatus("Список загрузок очищен");
            }
        }));
        _commands.Add(new CommandEntry("settings", "Настройки", "", "\uE713", OpenSettings));
        _commands.Add(new CommandEntry("import-bookmarks", "Импорт закладок из HTML", "", "\uE8B5", ImportBookmarks));
        _commands.Add(new CommandEntry("filters-update", "Обновить фильтры рекламы", "", "\uE895", () => _ = UpdateFiltersAsync()));
        _commands.Add(new CommandEntry("about", "О Сойке", "", "\uE946", ShowAbout));
    }

    private void ShowPalette(string filter = "", bool tabsOnly = false)
    {
        _paletteTabsOnly = tabsOnly;
        PalettePlaceholder.Text = tabsOnly ? "Поиск по вкладкам: название или адрес" : "Команда или действие";
        PalettePopup.IsOpen = true;
        PaletteBox.Text = filter;
        RebuildPalette(filter, tabsOnly);
        PalettePlaceholder.Visibility = string.IsNullOrEmpty(PaletteBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        PaletteBox.Focus();
        PaletteBox.SelectAll();
    }

    private void PaletteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PalettePlaceholder.Visibility = string.IsNullOrEmpty(PaletteBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildPalette(PaletteBox.Text, _paletteTabsOnly);
    }

    private async Task SaveWorkspaceAsync()
    {
        var tabs = new List<WorkspaceTab>();
        foreach (var tab in _ws.Tabs)
        {
            var url = string.IsNullOrWhiteSpace(tab.Url) && tab.IsSleeping ? tab.SleepingUrl : tab.Url;
            if (!IsWebUrl(url)) continue;
            tabs.Add(new WorkspaceTab(url!.Trim(), tab.Title ?? "", tab.IsPinned, tab.GroupColor ?? ""));
        }

        if (tabs.Count == 0)
        {
            UpdateStatus("Нет веб-вкладок для сохранения пространства.");
            return;
        }

        var prompt = new TextPromptWindow("Сохранить пространство", "НАЗВАНИЕ ПРОСТРАНСТВА", "", "Сохранить")
        {
            Owner = this,
        };
        if (prompt.ShowDialog() != true) return;
        var name = prompt.Value;
        if (name.Length == 0)
        {
            UpdateStatus("Имя пространства пустое.");
            return;
        }

        try
        {
            _store.SaveWorkspace(name, JsonSerializer.Serialize(tabs), tabs.Count);
            UpdateStatus($"Пространство «{name}» сохранено: {tabs.Count} {TabWord(tabs.Count)}.");
        }
        catch (Exception ex)
        {
            UpdateStatus("Не удалось сохранить пространство: " + ex.Message);
        }
    }

    private async Task OpenWorkspaceAsync(long id)
    {
        var entry = _store.Workspace(id);
        if (entry is null)
        {
            UpdateStatus("Пространство не найдено.");
            return;
        }

        List<WorkspaceTab>? saved = null;
        try
        {
            saved = JsonSerializer.Deserialize<List<WorkspaceTab>>(entry.TabsJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch
        {
            saved = null;
        }

        if (saved is null || saved.Count == 0)
        {
            UpdateStatus($"В пространстве «{entry.Name}» нет вкладок.");
            return;
        }

        var opened = 0;
        foreach (var item in saved.Take(100))
        {
            var url = (item.Url ?? "").Trim();
            if (!IsWebUrl(url)) continue;

            TabModel? tab;
            if (opened == 0 && _ws.Tabs.Count == 1 && _ws.Active is { } active && !IsWebUrl(active.Url))
            {
                tab = active;
                _ws.Navigate(url);
            }
            else
            {
                tab = await _ws.NewTabAsync(url, background: opened > 0);
            }

            if (tab is not null)
            {
                if (item.Pinned) tab.IsPinned = true;
                var group = TabModel.NormalizeGroupColor(item.GroupColor);
                if (group.Length > 0) tab.GroupColor = group;
            }
            opened++;
        }

        if (opened == 0)
        {
            UpdateStatus($"В пространстве «{entry.Name}» нет допустимых ссылок.");
            return;
        }

        _ws.Active?.View.Focus();
        UpdateStatus($"Пространство «{entry.Name}» открыто: {opened} {TabWord(opened)}.");
    }

    private static bool IsWebUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && Workspace.IsSafeNavigationUrl(url);

    private static string TabWord(int count)
    {
        var n = Math.Abs(count) % 100;
        if (n is >= 11 and <= 14) return "вкладок";
        return (n % 10) switch
        {
            1 => "вкладка",
            2 or 3 or 4 => "вкладки",
            _ => "вкладок",
        };
    }

    private void RebuildPalette(string filter, bool tabsOnly = false)
    {
        _paletteItems.Clear();
        var query = (filter ?? "").Trim();

        if (!tabsOnly)
        {
            foreach (var command in _commands)
            {
                if (query.Length > 0 && !command.Title.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                _paletteItems.Add(new Suggestion(command.Title, command.Hint, command.Id, command.Glyph, false));
            }

            foreach (var workspace in _store.Workspaces()
                         .Where(w => query.Length == 0 || w.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                         .Take(8))
            {
                _paletteItems.Add(new Suggestion(workspace.Name,
                    $"пространство · {workspace.TabCount} {TabWord(workspace.TabCount)}",
                    "workspace:" + workspace.Id, "\uE8B7", false));
            }

            if (query.Length > 0)
            {
                foreach (var bookmark in _store.Bookmarks()
                             .Where(b => b.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                                         || b.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                             .Take(6))
                {
                    _paletteItems.Add(new Suggestion(
                        string.IsNullOrWhiteSpace(bookmark.Title) ? bookmark.Url : bookmark.Title,
                        "закладка · " + ShortUrl(bookmark.Url), bookmark.Url, "\uE734", false));
                }

                foreach (var entry in _store.History(query, 8))
                {
                    _paletteItems.Add(new Suggestion(
                        string.IsNullOrWhiteSpace(entry.Title) ? entry.Url : entry.Title,
                        "история · " + ShortUrl(entry.Url), entry.Url, "\uE81C", false));
                }

                foreach (var note in _store.Notes()
                             .Where(n => n.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                                         || n.Body.Contains(query, StringComparison.OrdinalIgnoreCase)
                                         || n.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                             .Take(6))
                {
                    if (string.IsNullOrWhiteSpace(note.Url)) continue;
                    if (!Uri.TryCreate(note.Url, UriKind.Absolute, out var noteUri)
                        || noteUri.Scheme is not ("http" or "https")) continue;

                    var excerpt = note.Body.Replace("\r", " ").Replace("\n", " ").Trim();
                    if (excerpt.Length > 48) excerpt = excerpt[..48] + "…";
                    var noteTitle = string.IsNullOrWhiteSpace(note.Title) ? ShortUrl(note.Url) : note.Title;
                    var noteSubtitle = "заметка · " + (excerpt.Length > 0 ? excerpt + " · " : "") + ShortUrl(note.Url);
                    _paletteItems.Add(new Suggestion(noteTitle, noteSubtitle, note.Url, "\uE8A5", false));
                }
            }
        }

        foreach (var tab in _ws.Tabs)
        {
            if (query.Length > 0
                && !tab.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !tab.DisplayUrl.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;

            var subtitle = (tab.IsSleeping ? "спит · " : "вкладка · ")
                + (tab.DisplayUrl.Length > 60 ? tab.DisplayUrl[..60] : tab.DisplayUrl);
            _paletteItems.Add(new Suggestion(tab.Title, subtitle, "tab:" + tab.Id, "\uE7C4", false));
        }

        if (_paletteItems.Count > 0) PaletteList.SelectedIndex = 0;
    }

    private void PaletteBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                PalettePopup.IsOpen = false;
                break;
            case Key.Enter:
                RunPaletteItem(PaletteList.SelectedItem as Suggestion);
                break;
            case Key.Down:
                if (PaletteList.Items.Count > 0)
                {
                    PaletteList.SelectedIndex = Math.Min(PaletteList.SelectedIndex + 1, PaletteList.Items.Count - 1);
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                }
                e.Handled = true;
                break;
            case Key.Up:
                if (PaletteList.Items.Count > 0)
                {
                    PaletteList.SelectedIndex = Math.Max(PaletteList.SelectedIndex - 1, 0);
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                }
                e.Handled = true;
                break;
        }
    }

    private void PaletteList_Click(object sender, MouseButtonEventArgs e) =>
        RunPaletteItem(PaletteList.SelectedItem as Suggestion);

    private void RunPaletteItem(Suggestion? item)
    {
        if (item is null) return;
        PalettePopup.IsOpen = false;

        if (item.Url.StartsWith("workspace:", StringComparison.Ordinal)
            && long.TryParse(item.Url["workspace:".Length..], out var workspaceId))
        {
            _ = OpenWorkspaceAsync(workspaceId);
            return;
        }

        if (item.Url.StartsWith("tab:", StringComparison.Ordinal))
        {
            var tab = _ws.Tabs.FirstOrDefault(t => t.Id == item.Url[4..]);
            if (tab is not null) _ws.Activate(tab);
            return;
        }

        var command = _commands.FirstOrDefault(c => c.Id == item.Url);
        if (command is not null)
        {
            command.Run();
            return;
        }

        if (Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            _ws.Navigate(item.Url);
            _ws.Active?.View.Focus();
        }
    }

    // ================= горячие клавиши =================

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        App.Log("key " + e.Key + " mods=" + Keyboard.Modifiers);
        var command = MapKey(e);
        if (command is null) return;

        HandleCommand(command);
        e.Handled = true;
    }

    private string? MapKey(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (ctrl && !shift && key == Key.T) return "new-tab";
        if (ctrl && shift && key == Key.T) return "reopen-tab";
        if (ctrl && key == Key.W) return "close-tab";
        if (ctrl && key == Key.L) return "focus-address";
        if (alt && key == Key.D) return "focus-address";
        if (ctrl && key == Key.Tab) return shift ? "prev-tab" : "next-tab";
        if (ctrl && key >= Key.D1 && key <= Key.D9) return "tab-" + (key - Key.D0);
        if (ctrl && shift && key == Key.A) return "tab-search";
        if (ctrl && key == Key.F) return "find";
        if (ctrl && key == Key.P) return "print";
        if (ctrl && shift && key == Key.S) return "screenshot";
        if (ctrl && shift && key == Key.R) return "reader";
        if (ctrl && shift && key == Key.E) return "split";
        if (ctrl && key == Key.K) return "palette";
        if (ctrl && shift && key == Key.R) return "reader";
        if (ctrl && shift && key == Key.E) return "split";
        if (ctrl && key == Key.J) return "downloads";
        if (ctrl && key == Key.H) return "history";
        if (ctrl && key == Key.D) return "bookmark";
        if (ctrl && key == Key.R || key == Key.F5) return "reload";
        if (alt && key == Key.Left) return "back";
        if (alt && key == Key.Right) return "forward";
        if (key == Key.F11) return "fullscreen";
        if (key == Key.F12) return "devtools";
        if (ctrl && (key == Key.OemPlus || key == Key.Add)) return "zoom-in";
        if (ctrl && (key == Key.OemMinus || key == Key.Subtract)) return "zoom-out";
        if (ctrl && (key == Key.D0 || key == Key.NumPad0)) return "zoom-reset";
        if (key == Key.Escape && FindBar.IsVisible) return "find-close";

        return null;
    }

    private void HandleCommand(string command)
    {
        App.Log("cmd " + command);
        switch (command)
        {
            case "new-tab":
                _ = _ws.NewTabAsync();
                FocusAddress();
                break;
            case "close-tab":
                if (_ws.Active is not null) CloseTab(_ws.Active);
                break;
            case "reopen-tab":
                ReopenTab();
                break;
            case "focus-address":
                FocusAddress();
                break;
            case "next-tab":
                CycleTabs(1);
                break;
            case "prev-tab":
                CycleTabs(-1);
                break;
            case "reload":
                _ws.Reload();
                break;
            case "back":
                _ws.GoBack();
                break;
            case "forward":
                _ws.GoForward();
                break;
            case "find":
                ShowFind();
                break;
            case "find-close":
                HideFind();
                break;
            case "print":
                _ws.Print();
                break;
            case "export-pdf":
                _ = ExportPdfAsync();
                break;
            case "screenshot":
                _ = TakeScreenshotAsync();
                break;
            case "palette":
                ShowPalette();
                break;
            case "tab-search":
                ShowPalette("", tabsOnly: true);
                break;
            case "blocker-off":
                _store.Set("blocker.mode", "off");
                ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
                _ws.ReloadActive();
                break;
            case "blocker-domains":
                _store.Set("blocker.mode", "domains");
                ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
                _ws.ReloadActive();
                break;
            case "blocker-full":
                _store.Set("blocker.mode", "full");
                ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
                _ws.ReloadActive();
                break;
            case "allow-host":
                if (TryGetCurrentHost(out var allowHost))
                {
                    _store.SetAllowedHost(allowHost, true);
                    ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
                    _ws.ReloadActive();
                }
                break;
            case "disallow-host":
                if (TryGetCurrentHost(out var denyHost))
                {
                    _store.SetAllowedHost(denyHost, false);
                    ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
                    _ws.ReloadActive();
                }
                break;
            case "gesture-left":
                _ws.GoBack();
                break;
            case "gesture-right":
                _ws.GoForward();
                break;
            case "gesture-up":
                _ = _ws.NewTabAsync();
                break;
            case "gesture-down":
                if (_ws.Active is not null) CloseTab(_ws.Active);
                break;
            case "reader":
                OpenReader();
                break;
            case "split":
                ToggleSplit();
                break;
            case "duplicate-tab":
                if (!string.IsNullOrWhiteSpace(_ws.Active?.Url)) _ = _ws.NewTabAsync(_ws.Active.Url);
                break;
            case "close-others":
                if (_ws.Active is not null)
                    foreach (var other in _ws.Tabs.Where(t => !ReferenceEquals(t, _ws.Active)).ToList())
                        CloseTab(other);
                break;
            case "settings":
                OpenSettings();
                break;
            case "filters-update":
                _ = UpdateFiltersAsync();
                break;
            case "import-bookmarks":
                ImportBookmarks();
                break;
            case "palette-off":
                PalettePopup.IsOpen = false;
                break;
            case "panel-off":
                HidePanel();
                break;
            case "find-off":
                HideFind();
                break;
            case "disable-rule":
                DisableCurrentRule();
                break;
            case "collapse-tabs":
                SetTabsCollapsed(true, manual: true);
                break;
            case "expand-tabs":
                SetTabsCollapsed(false, manual: true);
                break;
            case "blocked":
                ShowPanel(PanelKind.Blocked);
                break;
            case "downloads":
                ShowPanel(PanelKind.Downloads);
                break;
            case "history":
                ShowPanel(PanelKind.History);
                break;
            case "notes":
                ShowPanel(PanelKind.Notes);
                break;
            case "add-note":
                SideAddNote_Click(this, new RoutedEventArgs());
                break;
            case "bookmark":
                ToggleBookmark();
                break;
            case "fullscreen":
                SetFullscreen(!_isFullscreen);
                break;
            case "devtools":
                _ws.OpenDevTools();
                break;
            case "zoom-in":
                _ = _ws.SetZoomAsync((_ws.Active?.Zoom ?? 1.0) + 0.1);
                break;
            case "zoom-out":
                _ = _ws.SetZoomAsync((_ws.Active?.Zoom ?? 1.0) - 0.1);
                break;
            case "zoom-reset":
                _ = _ws.SetZoomAsync(1.0);
                break;
            default:
                if (command.StartsWith("tab-") && int.TryParse(command[4..], out var number))
                    ActivateIndex(number - 1);
                break;
        }
    }

    private void SetFullscreen(bool on)
    {
        if (_isFullscreen == on) return;
        _isFullscreen = on;

        if (on)
        {
            _stateBeforeFullscreen = WindowState;
            TitleRow.Height = new GridLength(0);
            ToolbarRow.Height = new GridLength(0);
            StatusBarRow.Visibility = Visibility.Collapsed;
            WindowState = WindowState.Maximized;
        }
        else
        {
            TitleRow.Height = new GridLength(38);
            ToolbarRow.Height = new GridLength(48);
            StatusBarRow.Visibility = Visibility.Visible;
            if (_stateBeforeFullscreen != WindowState.Maximized) WindowState = _stateBeforeFullscreen;
        }
    }

    // ================= обновление хрома =================

    // ---------- сворачивание панели вкладок ----------

    private void ToggleTabsPanel_Click(object sender, RoutedEventArgs e) => SetTabsCollapsed(!_tabsCollapsed, manual: true);

    private void SetTabsCollapsed(bool collapsed, bool manual = false)
    {
        _tabsCollapsed = collapsed;
        if (manual) _manualTabsCollapse = collapsed;
        if (manual) _store.Set("tabs.collapsed", collapsed ? "1" : "0");

        TabsColumn.Width = new GridLength(collapsed ? 48 : 248);
        CollapsedRail.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        TabList.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        TabsHeaderRow.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        TabsFooterRow.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
    }
    private void OnActiveChanged(TabModel? tab)
    {
        if (_observedTab is not null) _observedTab.PropertyChanged -= OnTabPropertyChanged;
        _observedTab = tab;
        if (_observedTab is not null) _observedTab.PropertyChanged += OnTabPropertyChanged;

        TabList.SelectedItem = tab;
        UpdateSecurityIndicator(tab);

        if (tab is null) return;

        _addressTyping = false;
        _suppressAddress = true;
        AddressBar.Text = DisplayAddress(tab);
        _suppressAddress = false;
        UpdateAddressPlaceholder();
        SuggestPopup.IsOpen = false;
        if (_addressFocused) AddressBar.SelectAll();

        WindowTitle.Text = tab.Title;
        StarButton.Content = tab.IsBookmarked ? "\uE735" : "\uE734";
        UpdateNav();
        UpdateChips();
        UpdateChrome();
        if (_panel != PanelKind.None) FillPanel(_panel);
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not TabModel tab || !ReferenceEquals(tab, _ws.Active)) return;

        switch (e.PropertyName)
        {
            case nameof(TabModel.Title):
                WindowTitle.Text = tab.Title;
                break;
            case nameof(TabModel.Url):
                if (!_addressTyping) SyncAddressBar();
                UpdateSecurityIndicator(tab);
                break;
            case nameof(TabModel.IsLoading):
            case nameof(TabModel.CanGoBack):
            case nameof(TabModel.CanGoForward):
                UpdateNav();
                break;
            case nameof(TabModel.IsBookmarked):
                StarButton.Content = tab.IsBookmarked ? "\uE735" : "\uE734";
                break;
            case nameof(TabModel.Zoom):
                UpdateChips();
                break;
            case nameof(TabModel.BlockedCount):
                UpdateChips();
                break;
        }
    }

    private void UpdateNav()
    {
        var tab = _ws.Active;
        BackButton.IsEnabled = tab?.CanGoBack == true;
        ForwardButton.IsEnabled = tab?.CanGoForward == true;
        ReloadButton.Content = tab?.IsLoading == true ? "\uE711" : "\uE72C";
    }

    private static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : null;

    public bool TryGetCurrentHost(out string host)
    {
        host = HostOf(_ws.Active?.Url) ?? "";
        return host.Length > 0;
    }

    private void ApplyPrivacySettings()
    {
        App.LogUrls = _store.Get("privacy.log_urls", "0") == "1";
        App.SendPrivacySignals = _store.Get("privacy.dnt", "1") == "1";
    }

    private void ApplyBlockerMode()
    {
        var saved = _store.Get("blocker.mode", "domains");
        _blockerMode = saved switch
        {
            "off" => BlockerMode.Off,
            "full" => BlockerMode.Full,
            _ => BlockerMode.Domains,
        };

        _ws.Mode = _blockerMode;
        _ws.IsSiteAllowed = host => _store.IsAllowedHost(host);
        UpdateChips();
    }

    private void OpenSettings()
    {
        TryGetCurrentHost(out var host);
        var engineStatus = _native is { Loaded: true }
            ? $"adblock-rust (Brave), списков: {_native.ListFiles}, загрузка {_native.LoadMs} мс" +
              (_native.LoadedFromCache ? " (из кэша)" : "") +
              $", проверено запросов: {_native.RequestsChecked}"
            : "Встроенный C#-движок (soyka_filters.dll не загрузилась)";
        var window = new SettingsWindow(_store, host.Length > 0 ? host : null, engineStatus) { Owner = this };
        window.ShowDialog();
        ApplyPrivacySettings();
        ApplyBlockerMode();
        ApplyGlobalHotkey();
        if (window.ClearBrowsingDataRequested) _ = ClearBrowsingDataAsync();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
        _ws.ReloadActive();
    }

    private async Task ClearBrowsingDataAsync()
    {
        UpdateStatus("Очищаю кэш, куки и данные сайтов…");
        var ok = await _ws.ClearBrowsingDataAsync();
        if (ok)
        {
            _ws.ReloadActive();
            UpdateStatus("Кэш, куки и данные сайтов очищены");
        }
        else
        {
            UpdateStatus("Не удалось очистить данные сайтов");
        }
    }

    private bool PromptSitePermission(string origin, string kind)
    {
        var title = PermissionTitle(kind);
        var answer = MessageBox.Show(this,
            $"Сайт {origin} запрашивает доступ: {title}.\n\n" +
            "Разрешить и запомнить выбор?\n\n" +
            "Сбросить разрешения можно в настройках: «Сбросить разрешения сайтов».",
            "Сойка — безопасность",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }

    private static string PermissionTitle(string kind) => kind switch
    {
        nameof(CoreWebView2PermissionKind.Camera) => "камера",
        nameof(CoreWebView2PermissionKind.Microphone) => "микрофон",
        nameof(CoreWebView2PermissionKind.Geolocation) => "местоположение",
        nameof(CoreWebView2PermissionKind.Notifications) => "уведомления",
        nameof(CoreWebView2PermissionKind.ClipboardRead) => "чтение буфера обмена",
        nameof(CoreWebView2PermissionKind.OtherSensors) => "датчики устройства",
        nameof(CoreWebView2PermissionKind.MultipleAutomaticDownloads) => "несколько автоматических загрузок",
        nameof(CoreWebView2PermissionKind.FileReadWrite) => "доступ к файлам",
        nameof(CoreWebView2PermissionKind.Autoplay) => "автовоспроизведение",
        nameof(CoreWebView2PermissionKind.LocalFonts) => "локальные шрифты",
        nameof(CoreWebView2PermissionKind.MidiSystemExclusiveMessages) => "MIDI-устройства",
        nameof(CoreWebView2PermissionKind.WindowManagement) => "управление окнами",
        nameof(CoreWebView2PermissionKind.PersistentStorage) => "постоянное хранилище",
        _ => kind,
    };

    private void UpdateSecurityIndicator(TabModel? tab)
    {
        if (tab is null || string.IsNullOrWhiteSpace(tab.Url))
        {
            SecurityGlyph.Text = "\uE72E";
            SecurityGlyph.Foreground = (Brush)FindResource("Muted");
            SecurityGlyph.ToolTip = "Адрес";
            return;
        }

        if (Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri))
        {
            if (string.Equals(uri.Host, "soyka.local", StringComparison.OrdinalIgnoreCase))
            {
                SecurityGlyph.Text = "\uE72E";
                SecurityGlyph.Foreground = (Brush)FindResource("Muted");
                SecurityGlyph.ToolTip = "Внутренняя страница Сойки";
                return;
            }

            if (uri.Scheme == Uri.UriSchemeHttps)
            {
                SecurityGlyph.Text = "\uE72E";
                SecurityGlyph.Foreground = SecureBrush;
                SecurityGlyph.ToolTip = "Соединение защищено (HTTPS)";
                return;
            }

            if (uri.Scheme == Uri.UriSchemeHttp)
            {
                SecurityGlyph.Text = "\uE7BA";
                SecurityGlyph.Foreground = InsecureBrush;
                SecurityGlyph.ToolTip = "Соединение не защищено (HTTP) — данные могут быть перехвачены";
                return;
            }
        }

        SecurityGlyph.Text = "\uE774";
        SecurityGlyph.Foreground = (Brush)FindResource("Muted");
        SecurityGlyph.ToolTip = "Локальная страница";
    }

    private void BlockedChip_Click(object sender, MouseButtonEventArgs e)
    {
        var tab = _ws.Active;
        var host = HostOf(tab?.Url);

        var menu = new ContextMenu { PlacementTarget = BlockedChip, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = $"Заблокировано: {tab?.BlockedCount ?? 0}", IsEnabled = false });
        if (_native is { Loaded: true } && !string.IsNullOrWhiteSpace(_native.LastRule))
        {
            var rule = _native.LastRule!.Length > 90 ? _native.LastRule[..90] + "…" : _native.LastRule;
            menu.Items.Add(new MenuItem { Header = "Правило: " + rule, IsEnabled = false, ToolTip = _native.LastRule });
        }

        if (!string.IsNullOrWhiteSpace(host))
        {
            var allowed = _store.IsAllowedHost(host);
            var toggle = new MenuItem
            {
                Header = allowed ? $"Блокировать снова на {host}" : $"Не блокировать на {host}",
                Icon = "\uE8D8",
            };
            toggle.Click += (_, _) =>
            {
                _store.SetAllowedHost(host, !allowed);
                ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
                _ws.ReloadActive();
            };
            menu.Items.Add(toggle);
        }

        var showBlocked = new MenuItem { Header = $"Показать заблокированное ({tab?.BlockedCount ?? 0})", Icon = "\uE8D8" };
        showBlocked.Click += (_, _) => ShowPanel(PanelKind.Blocked);
        menu.Items.Add(showBlocked);

        if (_native is { Loaded: true } && !string.IsNullOrWhiteSpace(_native.LastRule))
        {
            var copyRule = new MenuItem { Header = "Скопировать правило", Icon = "\uE8C8", ToolTip = _native.LastRule };
            copyRule.Click += (_, _) =>
            {
                Clipboard.SetText(_native.LastRule!);
                UpdateStatus("Правило скопировано");
            };
            menu.Items.Add(copyRule);

            var disableRule = new MenuItem { Header = "Не блокировать это правило", Icon = "\uE8D8", ToolTip = "Добавит точечное исключение @@… и перезагрузит страницу" };
            disableRule.Click += (_, _) => DisableCurrentRule();
            menu.Items.Add(disableRule);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(ModeItem("Блокировка выключена", BlockerMode.Off));
        menu.Items.Add(ModeItem("Домены и пути", BlockerMode.Domains));
        menu.Items.Add(ModeItem("Полная, с косметикой", BlockerMode.Full));
        menu.Items.Add(new Separator());

        var settings = new MenuItem { Header = "Настройки…", Icon = "\uE713" };
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);

        menu.IsOpen = true;

        MenuItem ModeItem(string title, BlockerMode mode)
        {
            var item = new MenuItem
            {
                Header = (_blockerMode == mode ? "✓ " : "   ") + title,
                Icon = "\uE8D8",
            };
            item.Click += (_, _) =>
            {
                _store.Set("blocker.mode", mode switch
                {
                    BlockerMode.Off => "off",
                    BlockerMode.Full => "full",
                    _ => "domains",
                });
                ApplyBlockerMode();
        if (_store.Get("tabs.collapsed", "0") == "1")
        {
            _manualTabsCollapse = true;
            SetTabsCollapsed(true, manual: false);
        }
                _ws.ReloadActive();
            };
            return item;
        }
    }
    private void UpdateChips()
    {
        var tab = _ws.Active;

        if (tab is null)
        {
            BlockedChip.Visibility = Visibility.Collapsed;
            ZoomChip.Visibility = Visibility.Collapsed;
            return;
        }

        BlockedChip.Visibility = tab.HasBlocked ? Visibility.Visible : Visibility.Collapsed;
        BlockedChipText.Text = tab.BlockedText;

        var custom = Math.Abs(tab.Zoom - 1.0) > 0.001;
        ZoomChip.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        ZoomChipText.Text = tab.ZoomText;
    }

    private void ReopenLast_Click(object sender, RoutedEventArgs e) => ReopenTab();

    private void UpdateChrome()
    {
        EmptyState.Visibility = _ws.Tabs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_ws.Tabs.Count == 0 && !_tabsCollapsed) SetTabsCollapsed(true);
        else if (_ws.Tabs.Count > 0 && _tabsCollapsed && !_manualTabsCollapse) SetTabsCollapsed(false);
        if (_ws.Tabs.Count == 0)
        {
            WindowTitle.Text = "Сойка";
            StatusText.Text = "";
            AddressBar.Text = "";
        }
        UpdateSecurityIndicator(_ws.Tabs.Count == 0 ? null : _ws.Active);
        var sleeping = _ws.Tabs.Count(t => t.IsSleeping);
        TabsFooter.Text = $"{_ws.Tabs.Count} вкл." + (sleeping > 0 ? $" · спят: {sleeping}" : "");
        UpdateNav();
        UpdateChips();
    }

    // ---------- отладочный канал ----------

    public void DebugCommand(string command)
    {
        if (command == "debug-reorder-tabs")
        {
            Dispatcher.Invoke(() =>
            {
                if (_ws.Tabs.Count < 2) return;
                _ws.MoveTab(_ws.Tabs[0], _ws.Tabs[^1]);
                UpdateChrome();
            });
            return;
        }

        if (command == "debug-export-pdf")
        {
            var path = Path.Combine(Path.GetTempPath(), "soyka-pdf-check.pdf");
            Dispatcher.Invoke(() => { _ = ExportPdfToPathAsync(path); });
            return;
        }

        if (command == "debug-show")
        {
            Dispatcher.Invoke(ShowFromTray);
            return;
        }

        if (command.StartsWith("debug-group:", StringComparison.Ordinal))
        {
            var color = command["debug-group:".Length..];
            Dispatcher.Invoke(() =>
            {
                if (_ws.Active is null) return;
                _ws.Active.GroupColor = color;
                UpdateChrome();
            });
            return;
        }

        if (command.StartsWith("debug-navigate:", StringComparison.Ordinal))
        {
            var url = command["debug-navigate:".Length..];
            Dispatcher.Invoke(() => _ws.Navigate(url));
            return;
        }

        if (command.StartsWith("debug-palette:", StringComparison.Ordinal))
        {
            var query = command["debug-palette:".Length..];
            Dispatcher.Invoke(() => ShowPalette(query));
            return;
        }

        if (command.StartsWith("debug-tab-search:", StringComparison.Ordinal))
        {
            var query = command["debug-tab-search:".Length..];
            Dispatcher.Invoke(() => ShowPalette(query, tabsOnly: true));
            return;
        }

        Dispatcher.Invoke(() => HandleCommand(command));
    }

    public object DebugState() => Dispatcher.Invoke<object>(() => new
    {
        active = _ws.Active?.Title,
        url = _ws.Active?.Url,
        zoom = _ws.Active?.Zoom ?? 1.0,
        blocked = _ws.Active?.BlockedCount ?? 0,
        reqChecked = _native?.Loaded == true ? _native.RequestsChecked : _blocker.RequestsChecked,
        blockedByEngine = _native?.Loaded == true ? _native.RequestsBlocked : _blocker.RequestsBlocked,
        avgMs = (_native?.Loaded == true
            ? _native.RequestsChecked == 0 ? 0 : Math.Round((double)_native.MatchTicks / _native.RequestsChecked, 3)
            : _blocker.RequestsChecked == 0 ? 0 : Math.Round((double)_blocker.MatchTicks / _blocker.RequestsChecked, 3)),
        loadMs = _native?.Loaded == true ? _native.LoadMs : 0,
        cached = _native?.Loaded == true && _native.LoadedFromCache,
        rules = _native?.Loaded == true ? _native.ListFiles : _blocker.BlockRuleCount,
        engine = _native?.Loaded == true ? "rust" : "managed",
        mode = _blockerMode.ToString(),
        lastRule = _native?.LastRule,
        tabsPanelWidth = TabsColumn.Width.Value,
        tabsCollapsed = _tabsCollapsed,
        address = AddressBar.Text,
        addressFocused = _addressFocused,
        addressTyping = _addressTyping,
        split = _ws.IsSplit,
        splitLeft = _ws.SplitLeft?.Title,
        splitRight = _ws.SplitTab?.Title,
        group = _ws.Active?.GroupColor,
        groups = _ws.Tabs.Where(t => t.HasGroup).Select(t => new { t.Title, t.Url, t.GroupColor }).ToArray(),
        notes = _store.Notes().Count,
        reading = _store.ReadingItems().Count,
        workspaces = _store.Workspaces().Count,
        downloads = _store.Downloads().Count,
        globalHotkey = _hotkeyRegistered,
        globalHotkeyEnabled = _store.Get("global.hotkey", "1") == "1",
        securityGlyph = SecurityGlyph.Text,
        securityTip = SecurityGlyph.ToolTip as string,
        securityColor = (SecurityGlyph.Foreground as SolidColorBrush)?.Color.ToString(),
        privacyDnt = _store.Get("privacy.dnt", "1") == "1",
        privacySaveHistory = _store.Get("privacy.save_history", "1") == "1",
        privacySaveSession = _store.Get("privacy.save_session", "1") == "1",
        privacyLogUrls = App.LogUrls,
        privacyClearOnExit = _store.Get("privacy.clear_on_exit", "0") == "1",
        permissions = _store.PermissionCount(),
        warnDownloads = _store.Get("security.warn_downloads", "1") == "1",
        status = StatusText.Text,
        trayIcon = _trayIcon?.IconAdded ?? false,
        trayClose = _store.Get("tray.close", "1") == "1",
        recentClosed = _store.RecentlyClosed(5).Count,
        paletteTabsOnly = _paletteTabsOnly,
        paletteCount = _paletteItems.Count,
        paletteItems = _paletteItems.Take(12).Select(i => new { i.Title, i.Subtitle, i.Url }).ToArray(),
        filtersAuto = _store.Get("filters.auto", "1"),
        filtersUpdatedAt = _store.Get("filters.updated_at", "0"),
        totalRequests = _ws.TotalRequests,
        totalBytes = _ws.TotalBytes,
        blockedLog = _ws.Active?.BlockedLog.Count ?? 0,
        panel = _panel.ToString(),
        palette = PalettePopup.IsOpen,
        find = FindBar.Visibility == Visibility.Visible,
        tabs = _ws.Tabs.Select(t => new { t.Title, t.Url, t.IsActive, t.IsSleeping, t.IsPinned, t.BlockedCount }).ToArray(),
    });

    public Task<string?> DebugScriptAsync(string code) =>
        Dispatcher.InvokeAsync(async () =>
        {
            var core = _ws.Active?.Core;
            return core is null ? null : await core.ExecuteScriptAsync(code);
        }).Task.Unwrap();
    public void ActivateExisting()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OpenRemoteUrl(string url)
    {
        if (!Workspace.IsSafeRemoteNavigationUrl(url))
        {
            UpdateStatus("Ссылка с небезопасной схемой заблокирована");
            return;
        }
        _ = _ws.NewTabAsync(url);
    }

    public void OpenExternalUrl(string url)
    {
        if (!Workspace.IsSafeNavigationUrl(url))
        {
            App.Log("blocked external url: " + PrivacyGuard.ForLog(url, App.LogUrls));
            UpdateStatus("Внешняя ссылка заблокирована: недопустимая схема");
            return;
        }
        _ = _ws.NewTabAsync(url);
    }

    private void UpdateTraffic()
    {
        TrafficText.Text = $"{HumanSize(_ws.TotalBytes)} · {_ws.TotalRequests} запросов";
    }

    private void UpdateStatus(string text)
    {
        StatusText.Text = text;
    }
}
