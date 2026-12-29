using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Soyka.Core.Data;
using Soyka.Core.Filtering;
using Soyka.Core.Security;
using Soyka.Core.Tabs;
using Soyka.Tabs;

namespace Soyka.Browser;

public sealed record SessionTab(string Url, string Title, bool Pinned, string GroupColor = "", bool Muted = false);

/// <summary>Вкладки, их движки, блокировщик и сессия. Всё, что между окном и WebView2.</summary>
public sealed class Workspace
{
    public const string NewTabUrl = "https://soyka.local/newtab.html";
    private const string AssetsHost = "soyka.local";

    private sealed class DownloadTracker
    {
        public DownloadTracker(CoreWebView2DownloadOperation operation) => Operation = operation;
        public CoreWebView2DownloadOperation Operation { get; }
        public long LastReceived;
        public DateTime LastSampleAt = DateTime.UtcNow;
        public double SpeedBps;
        public bool Paused;
        public bool CompletedHandled;
    }

    private readonly Grid _host;
    private readonly Store _store;
    private readonly string _sessionPath;
    private readonly Dictionary<long, DownloadTracker> _downloadTrackers = new();
    private readonly object _downloadLock = new();

    public Workspace(Grid host, Store store, string sessionPath)
    {
        _host = host;
        _store = store;
        _sessionPath = sessionPath;
    }

    public NativeFilterEngine? Native { get; set; }

    public BlockerMode Mode { get; set; } = BlockerMode.Domains;
    public Func<string, bool>? IsSiteAllowed { get; set; }
    /// <summary>Спрашивает пользователя о разрешении сайта: (origin, kind) → разрешить?</summary>
    public Func<string, string, bool>? PermissionPrompt { get; set; }

    public ObservableCollection<TabModel> Tabs { get; } = new();
    public TabModel? Active { get; private set; }

    public event Action<TabModel?>? ActiveChanged;
    public event Action? TabsChanged;
    public event Action<TabModel, CoreWebView2ContextMenuRequestedEventArgs>? ContextMenuRequested;
    public event Action<string>? Status;
    public event Action<bool>? FullscreenChanged;
    public event Action? DownloadsChanged;
    public event Action? LastTabClosed;
    public event Action? TrafficChanged;

    public long TotalRequests { get; private set; }
    public long TotalBytes { get; private set; }
    public event Action<string>? Command;

    private const string GestureScript = """
        (() => {
          if (window.__soykaGestures) return;
          window.__soykaGestures = true;
          const token = "__SOYKA_TOKEN__";
          const post = window.chrome.webview.postMessage.bind(window.chrome.webview);
          let down = false, moved = false, sx = 0, sy = 0;

          document.addEventListener('mousedown', (e) => {
            if (!e.isTrusted) return;
            // клик по странице делает её вкладку активной (важно в разделённом экране)
            try { post({ soykaPane: true, token }); } catch (err) { }
            if (e.button !== 2) return;
            down = true; moved = false; sx = e.screenX; sy = e.screenY;
          }, true);

          document.addEventListener('mousemove', (e) => {
            if (!down || !e.isTrusted) return;
            if (Math.abs(e.screenX - sx) > 40 || Math.abs(e.screenY - sy) > 40) moved = true;
          }, true);

          document.addEventListener('mouseup', (e) => {
            if (!e.isTrusted || e.button !== 2 || !down) return;
            down = false;
            if (!moved) return;

            const dx = e.screenX - sx;
            const dy = e.screenY - sy;
            let cmd = null;
            if (Math.abs(dx) > Math.abs(dy)) cmd = dx < 0 ? 'gesture-left' : 'gesture-right';
            else cmd = dy < 0 ? 'gesture-up' : 'gesture-down';

            post({ soykaCmd: cmd, token });
          }, true);
        })();
        """;
    private const string CosmeticScript = """
        (() => {
          if (window.__soykaCss) return;
          window.__soykaCss = true;
          const token = "__SOYKA_TOKEN__";
          const post = window.chrome.webview.postMessage.bind(window.chrome.webview);
          try {
            window.chrome.webview.addEventListener('message', (event) => {
              const data = event.data;
              if (typeof data !== 'string' || !data.startsWith('CSS:')) return;
              const style = document.createElement('style');
              style.setAttribute('data-soyka', '1');
              style.textContent = data.slice(4);
              (document.head || document.documentElement).appendChild(style);
            });
            post({ soykaCss: true, token });
          } catch (e) { }
        })();
        """;
    private const string SuperdragScript = """
        (() => {
          if (window.__soykaSuperdrag) return;
          window.__soykaSuperdrag = true;
          const token = "__SOYKA_TOKEN__";
          const post = window.chrome.webview.postMessage.bind(window.chrome.webview);
          let drag = null;
          document.addEventListener('dragstart', (e) => {
            if (!e.isTrusted) { drag = null; return; }
            const el = e.target && e.target.closest ? e.target.closest('a[href]') : null;
            if (!el) { drag = null; return; }
            let href = '';
            try { href = el.href || ''; } catch (err) { href = ''; }
            if (!/^https?:\/\//i.test(href)) { drag = null; return; }
            drag = { href, x: e.screenX, y: e.screenY };
          }, true);
          document.addEventListener('dragend', (e) => {
            if (!e.isTrusted) return;
            const d = drag;
            drag = null;
            if (!d) return;
            const dx = e.screenX - d.x;
            const dy = e.screenY - d.y;
            if (Math.hypot(dx, dy) < 70) return;
            try { post({ soykaOpenUrl: d.href, token }); } catch (err) { }
          }, true);
        })();
        """;
    private const string KeysScript = """
        (() => {
          if (window.__soykaKeys) return;
          window.__soykaKeys = true;
          const token = "__SOYKA_TOKEN__";
          const post = window.chrome.webview.postMessage.bind(window.chrome.webview);
          document.addEventListener('keydown', (e) => {
            if (!e.isTrusted) return;
            const k = e.key || '';
            const lk = k.toLowerCase();
            let cmd = null;

            if (e.ctrlKey && !e.shiftKey && lk === 't') cmd = 'new-tab';
            else if (e.ctrlKey && e.shiftKey && lk === 't') cmd = 'reopen-tab';
            else if (e.ctrlKey && lk === 'w') cmd = 'close-tab';
            else if (e.ctrlKey && lk === 'l') cmd = 'focus-address';
            else if (e.altKey && lk === 'd') cmd = 'focus-address';
            else if (e.ctrlKey && k === 'Tab') cmd = e.shiftKey ? 'prev-tab' : 'next-tab';
            else if (e.ctrlKey && /^[1-9]$/.test(k)) cmd = 'tab-' + k;
            else if (e.ctrlKey && lk === 'f') cmd = 'find';
            else if (e.ctrlKey && lk === 'p') cmd = 'print';
            else if (e.ctrlKey && e.shiftKey && lk === 's') cmd = 'screenshot';
            else if (e.ctrlKey && lk === 'k') cmd = 'palette';
            else if (e.ctrlKey && lk === 'j') cmd = 'downloads';
            else if (e.ctrlKey && lk === 'h') cmd = 'history';
            else if (e.ctrlKey && lk === 'd') cmd = 'bookmark';
            else if (e.ctrlKey && e.shiftKey && lk === 'a') cmd = 'tab-search';
            else if (e.ctrlKey && e.shiftKey && lk === 'r') cmd = 'reader';
            else if (e.ctrlKey && e.shiftKey && lk === 'e') cmd = 'split';
            else if (k === 'F5' || (e.ctrlKey && lk === 'r')) cmd = 'reload';
            else if (e.altKey && k === 'ArrowLeft') cmd = 'back';
            else if (e.altKey && k === 'ArrowRight') cmd = 'forward';
            else if (k === 'F11') cmd = 'fullscreen';
            else if (e.ctrlKey && (k === '+' || k === '=')) cmd = 'zoom-in';
            else if (e.ctrlKey && k === '-') cmd = 'zoom-out';
            else if (e.ctrlKey && k === '0') cmd = 'zoom-reset';

            if (cmd) {
              e.preventDefault();
              e.stopPropagation();
              post({ soykaCmd: cmd, token });
            }
          }, true);
        })();
        """;

    private static readonly HashSet<string> AllowedPageCommands = new(StringComparer.Ordinal)
    {
        "new-tab", "close-tab", "reopen-tab", "focus-address", "next-tab", "prev-tab",
        "find", "print", "screenshot", "palette", "downloads", "history", "bookmark",
        "tab-search", "reader", "split", "reload", "back", "forward", "fullscreen",
        "zoom-in", "zoom-out", "zoom-reset",
    };

    private static bool IsAllowedPageCommand(string command)
    {
        if (command.StartsWith("gesture-", StringComparison.Ordinal))
            return command is "gesture-left" or "gesture-right" or "gesture-up" or "gesture-down";
        if (command.Length == 5 && command.StartsWith("tab-", StringComparison.Ordinal))
            return command[4] is >= '1' and <= '9';
        return AllowedPageCommands.Contains(command);
    }

    private static string WithToken(string script, string token) =>
        script.Replace("__SOYKA_TOKEN__", token, StringComparison.Ordinal);

    // ---------- вкладки ----------

    public async Task<TabModel> NewTabAsync(string? url = null, bool background = false)
    {
        WebView2 view;
        try
        {
            view = await CreateViewInTreeAsync();
        }
        catch (Exception ex)
        {
            App.Log("newtab: webview create failed: " + ex);
            throw;
        }

        var tab = new TabModel(view);
        Attach(tab);
        Tabs.Add(tab);

        if (!background) Activate(tab);
        TabsChanged?.Invoke();

        var target = string.IsNullOrWhiteSpace(url) ? NewTabUrl : url;
        if (!IsSafeNavigationUrl(target))
        {
            App.Log("blocked new tab url: " + PrivacyGuard.ForLog(target, App.LogUrls));
            target = NewTabUrl;
        }
        view.CoreWebView2!.Navigate(target);
        return tab;
    }

    public static bool IsSafeNavigationUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" or "file";

    /// <summary>Ссылки из веб-контента: локальные file:// и прочие схемы запрещены.</summary>
    public static bool IsSafeRemoteNavigationUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https";

    private static WebView2 CreateView() => new()
    {
        Visibility = Visibility.Collapsed,
        DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 255, 255, 255),
    };

    // WebView2 инициализируется только после того, как контрол попал в визуальное дерево окна
    private async Task<WebView2> CreateViewInTreeAsync()
    {
        var view = CreateView();
        _host.Children.Add(view);
        await view.EnsureCoreWebView2Async(App.WebEnvironment);
        return view;
    }

    private void Attach(TabModel tab)
    {
        var core = tab.View.CoreWebView2!;
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = true;
        settings.IsStatusBarEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsSwipeNavigationEnabled = true;
        settings.IsZoomControlEnabled = true;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/157.0.0.0 Safari/537.36";

        try
        {
            core.SetVirtualHostNameToFolderMapping(
                AssetsHost,
                Path.Combine(AppContext.BaseDirectory, "assets"),
                CoreWebView2HostResourceAccessKind.DenyCors);
        }
        catch (Exception ex)
        {
            App.Log("virtual host failed: " + ex.Message);
        }

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => OnResourceRequested(tab, e);

        core.NavigationStarting += (_, e) =>
        {
            tab.IsLoading = true;
            tab.ResetBlocked();
            tab.CosmeticScript = "";
            Status?.Invoke(e.Uri);
        };

        core.NavigationCompleted += async (_, e) =>
        {
            tab.IsLoading = false;
            tab.Url = core.Source;
            tab.CanGoBack = core.CanGoBack;
            tab.CanGoForward = core.CanGoForward;

            if (e.IsSuccess && !string.IsNullOrWhiteSpace(core.Source))
            {
                var isNewTab = core.Source.StartsWith(NewTabUrl, StringComparison.OrdinalIgnoreCase);
                if (!isNewTab)
                {
                    if (_store.Get("privacy.save_history", "1") == "1")
                        _store.AddVisit(PrivacyGuard.CleanHistoryUrl(core.Source), core.DocumentTitle);
                    tab.IsBookmarked = _store.IsBookmarked(core.Source);
                    ApplySavedZoom(core, tab);
                }
                else
                {
                    await FillNewTabAsync(tab);
                }
            }

            App.Log($"nav {PrivacyGuard.ForLog(core.Source, App.LogUrls)} blocked={tab.BlockedCount} ok={e.IsSuccess} err={e.WebErrorStatus}");
            try
            {
                var bridge = await core.ExecuteScriptAsync("JSON.stringify({b: typeof window.chrome.webview, k: !!window.__soykaKeys})");
                App.Log("bridge " + bridge);
            }
            catch (Exception ex)
            {
                App.Log("bridge check: " + ex.Message);
            }
            if (!string.IsNullOrEmpty(tab.CosmeticScript))
            {
                try { await core.ExecuteScriptAsync(tab.CosmeticScript); } catch { }
            }

            RaiseStatus(core.Source);
        };

        core.SourceChanged += (_, _) => tab.Url = core.Source;

        core.IsDocumentPlayingAudioChanged += (_, _) => tab.IsAudible = core.IsDocumentPlayingAudio;
        core.IsMutedChanged += (_, _) => tab.IsMuted = core.IsMuted;
        try { core.IsMuted = tab.IsMuted; } catch (Exception ex) { App.Log("mute: " + ex.Message); }
        tab.IsAudible = core.IsDocumentPlayingAudio;

        core.DocumentTitleChanged += (_, _) =>
        {
            tab.Title = core.DocumentTitle;
            if (!string.IsNullOrWhiteSpace(core.Source)
                && !core.Source.StartsWith(NewTabUrl, StringComparison.OrdinalIgnoreCase)
                && _store.Get("privacy.save_history", "1") == "1")
                _store.UpdateTitle(PrivacyGuard.CleanHistoryUrl(core.Source), core.DocumentTitle);
        };

        core.FaviconChanged += async (_, _) =>
        {
            try
            {
                var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (stream is null) return;
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory);
                if (memory.Length == 0) return;
                memory.Position = 0;

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = memory;
                image.EndInit();
                image.Freeze();
                tab.Favicon = image;
            }
            catch (Exception ex)
            {
                App.Log("favicon: " + ex.Message);
            }
        };

        core.HistoryChanged += (_, _) =>
        {
            tab.CanGoBack = core.CanGoBack;
            tab.CanGoForward = core.CanGoForward;
        };

        tab.View.ZoomFactorChanged += (_, _) => tab.Zoom = tab.View.ZoomFactor;

        core.NewWindowRequested += async (_, e) =>
        {
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(e.Uri)) return;
            if (!IsSafeRemoteNavigationUrl(e.Uri))
            {
                App.Log("blocked new window scheme: " + PrivacyGuard.ForLog(e.Uri, App.LogUrls));
                Status?.Invoke("Заблокирована ссылка с небезопасной схемой");
                return;
            }
            await NewTabAsync(e.Uri);
        };

        core.PermissionRequested += (_, e) =>
        {
            try
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    e.Handled = true;
                    return;
                }

                var origin = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
                var kind = e.PermissionKind.ToString();
                var saved = _store.GetPermission(origin, kind);
                bool allowed;
                if (saved.HasValue)
                {
                    allowed = saved.Value;
                }
                else
                {
                    allowed = PermissionPrompt?.Invoke(origin, kind) ?? false;
                    _store.SetPermission(origin, kind, allowed);
                    App.Log($"permission {kind} for {origin}: {(allowed ? "allow" : "deny")}");
                }

                e.State = allowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                e.Handled = true;
            }
            catch (Exception ex)
            {
                e.State = CoreWebView2PermissionState.Deny;
                e.Handled = true;
                App.Log("permission handler: " + ex.Message);
            }
        };

        core.ContainsFullScreenElementChanged += (_, _) =>
            FullscreenChanged?.Invoke(core.ContainsFullScreenElement);

        core.DownloadStarting += (_, e) =>
        {
            var operation = e.DownloadOperation;
            var path = e.ResultFilePath;
            var fileName = Path.GetFileName(path);

            if (_store.Get("security.warn_downloads", "1") == "1" && DownloadGuard.IsDangerous(fileName))
            {
                var extension = DownloadGuard.ExtensionOf(fileName);
                var insecure = operation.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    ? "\nФайл скачивается по незащищённому HTTP — его могли подменить."
                    : "";
                var allow = MessageBox.Show(
                    $"Файл «{fileName}» имеет опасное расширение {extension} и может навредить компьютеру.{insecure}\n\nВсё равно скачать?",
                    "Сойка — безопасная загрузка",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes;

                if (!allow)
                {
                    e.Cancel = true;
                    App.Log("download blocked: " + fileName);
                    Status?.Invoke("Загрузка отменена: опасный файл " + fileName);
                    return;
                }
            }

            var id = _store.AddDownload(operation.Uri, path);
            e.Handled = false;
            var tracker = new DownloadTracker(operation);
            lock (_downloadLock) _downloadTrackers[id] = tracker;

            void UpdateLiveState()
            {
                long received = operation.BytesReceived;
                long total = (long)(operation.TotalBytesToReceive ?? 0);
                var now = DateTime.UtcNow;
                string state;
                lock (_downloadLock)
                {
                    if (tracker.CompletedHandled) return;
                    var elapsed = (now - tracker.LastSampleAt).TotalSeconds;
                    if (elapsed >= 0.2)
                    {
                        tracker.SpeedBps = tracker.Paused ? 0 : Math.Max(0, (received - tracker.LastReceived) / elapsed);
                        tracker.LastReceived = received;
                        tracker.LastSampleAt = now;
                    }
                    state = tracker.Paused ? "Paused" : operation.State.ToString();
                }
                _store.UpdateDownload(id, received, total, state);
                DownloadsChanged?.Invoke();
            }

            operation.BytesReceivedChanged += (_, _) => UpdateLiveState();
            operation.StateChanged += (_, _) =>
            {
                if (operation.State == CoreWebView2DownloadState.Completed)
                {
                    lock (_downloadLock)
                    {
                        if (tracker.CompletedHandled) return;
                        tracker.CompletedHandled = true;
                        tracker.SpeedBps = 0;
                        _downloadTrackers.Remove(id);
                    }

                    var total = (long)(operation.TotalBytesToReceive ?? 0);
                    var resultPath = string.IsNullOrWhiteSpace(operation.ResultFilePath) ? path : operation.ResultFilePath;
                    if (DownloadIntegrity.MatchesSize(resultPath, total))
                    {
                        _store.UpdateDownload(id, total > 0 ? total : operation.BytesReceived, total, "Completed");
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                var sha = DownloadIntegrity.ComputeSha256(resultPath);
                                _store.SetDownloadChecksum(id, sha);
                            }
                            catch (Exception ex)
                            {
                                App.Log("download sha256: " + ex.Message);
                            }
                            Application.Current?.Dispatcher.BeginInvoke(new Action(() => DownloadsChanged?.Invoke()));
                        });
                    }
                    else
                    {
                        _store.UpdateDownload(id, operation.BytesReceived, total, "Incomplete");
                    }
                    DownloadsChanged?.Invoke();
                    return;
                }
                UpdateLiveState();
            };

            DownloadsChanged?.Invoke();
            Status?.Invoke("Загрузка: " + Path.GetFileName(path));
        };

        core.WebResourceResponseReceived += (_, e) => OnResponse(tab, e);

        core.ContextMenuRequested += (_, e) =>
        {
            if (DateTime.UtcNow - _lastGestureAt < TimeSpan.FromMilliseconds(700))
            {
                e.Handled = true;
                return;
            }

            ContextMenuRequested?.Invoke(tab, e);
        };

        var bridgeToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(WithToken(CosmeticScript, bridgeToken));
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(WithToken(GestureScript, bridgeToken));
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(WithToken(SuperdragScript, bridgeToken));
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(WithToken(KeysScript, bridgeToken)).ContinueWith(t =>
            App.Log("keyscript: " + (t.IsFaulted ? t.Exception?.GetBaseException().Message : "ok")));
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var root = doc.RootElement;
                var token = root.TryGetProperty("token", out var tokenElement) ? tokenElement.GetString() : null;
                if (!string.Equals(token, bridgeToken, StringComparison.Ordinal))
                {
                    // сообщение не от наших встроенных скриптов — странице верить нельзя
                    return;
                }

                if (root.TryGetProperty("soykaPane", out JsonElement _))
                {
                    FocusPane(tab);
                    return;
                }

                if (root.TryGetProperty("soykaOpenUrl", out var openUrl) &&
                    openUrl.ValueKind == JsonValueKind.String)
                {
                    var target = openUrl.GetString() ?? "";
                    if (Uri.TryCreate(target, UriKind.Absolute, out var dragUri) &&
                        dragUri.Scheme is "http" or "https")
                    {
                        _ = NewTabAsync(target, background: true);
                        Status?.Invoke("Безопасная ссылка открыта в новой вкладке: " + target);
                    }
                    return;
                }

                if (root.TryGetProperty("soykaCss", out JsonElement _))
                {
                    var host = HostOf(tab.Url) ?? HostOf(core.Source);
                    if (string.Equals(host, "soyka.local", StringComparison.OrdinalIgnoreCase)) return;
                    if (Mode != BlockerMode.Full) return;
                    if (host is not null && IsSiteAllowed?.Invoke(host) == true) return;

                    var css = "";
                    if (Native is { Loaded: true })
                    {
                        css = Native.CosmeticCss(core.Source, out var scriptlets);
                        tab.CosmeticScript = scriptlets;
                    }
                    if (css.Length > 80_000)
                    {
                        var cut = css.LastIndexOf(',', 80_000);
                        css = cut > 0 ? css[..cut] : css[..80_000];
                    }
                    App.Log($"css {host}: {css.Length} символов");
                    if (css.Length > 0) core.PostWebMessageAsString("CSS:" + css);
                    return;
                }

                if (root.TryGetProperty("soykaCmd", out var cmd))
                {
                    var value = cmd.GetString();
                    if (!string.IsNullOrWhiteSpace(value) && IsAllowedPageCommand(value!))
                    {
                        if (value!.StartsWith("gesture-", StringComparison.Ordinal)) _lastGestureAt = DateTime.UtcNow;
                        Command?.Invoke(value!);
                    }
                    else
                    {
                        App.Log("webmsg ignored: command not allowed");
                    }
                }
            }
            catch
            {
                // мусор из страницы игнорируем
            }
        };
    }

    private void OnResponse(TabModel tab, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        try
        {
            long length = 0;
            var headers = e.Response.Headers;
            if (headers.Contains("Content-Length") &&
                long.TryParse(headers.GetHeader("Content-Length"), out var parsed))
            {
                length = parsed;
            }

            tab.TrafficRequests++;
            tab.TrafficBytes += length;
            TotalRequests++;
            TotalBytes += length;
            if (length > 0) TrafficChanged?.Invoke();
        }
        catch
        {
            // трафик — не повод падать
        }
    }

    private static string RedirectContentType(Uri uri)
    {
        var extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return extension switch
        {
            ".js" or ".mjs" => "application/javascript",
            ".json" => "application/json",
            ".css" => "text/css",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".html" or ".htm" => "text/html",
            _ => "text/plain",
        };
    }
    private void OnResourceRequested(TabModel tab, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;

            if (App.SendPrivacySignals)
            {
                try
                {
                    e.Request.Headers.SetHeader("DNT", "1");
                    e.Request.Headers.SetHeader("Sec-GPC", "1");
                }
                catch
                {
                    // заголовки запроса менять не всегда разрешено — приватность не должна ломать запрос
                }
            }

            var documentHost = HostOf(tab.Url) ?? HostOf(tab.Core?.Source);
            if (Mode == BlockerMode.Off) return;
            if (documentHost is not null && IsSiteAllowed?.Invoke(documentHost) == true) return;

            var kind = KindOf(e.ResourceContext);
            var native = Native is { Loaded: true };
            if (!native || !Native!.IsBlocked(uri, documentHost, kind)) return;

            if (tab.BlockedCount < 6) App.Log($"block {PrivacyGuard.ForLog(uri.AbsoluteUri, App.LogUrls)} kind={kind} engine=rust rule={Native!.LastRule}");

            var rule = Native!.LastRule;
            tab.BlockedLog.Insert(0, new BlockedEntry(uri.AbsoluteUri, kind.ToString(), rule, DateTime.Now));
            while (tab.BlockedLog.Count > 300) tab.BlockedLog.RemoveAt(tab.BlockedLog.Count - 1);

            if (Native!.LastRedirect is { Length: > 0 } redirectBody)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(redirectBody);
                e.Response = App.WebEnvironment!.CreateWebResourceResponse(
                    new MemoryStream(bytes), 200, "OK",
                    "Content-Type: " + RedirectContentType(uri));
            }
            else
            {
                e.Response = App.WebEnvironment!.CreateWebResourceResponse(null, 403, "Blocked", "Content-Type: text/plain");
            }

            tab.NoteBlocked();
        }
        catch (Exception ex)
        {
            App.Log("resource handler: " + ex.Message + " url=" + PrivacyGuard.ForLog(e.Request.Uri, App.LogUrls));
        }
    }

    private static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : null;

    private static RequestKind KindOf(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Document => RequestKind.Document,
        CoreWebView2WebResourceContext.Stylesheet => RequestKind.Stylesheet,
        CoreWebView2WebResourceContext.Image => RequestKind.Image,
        CoreWebView2WebResourceContext.Media => RequestKind.Media,
        CoreWebView2WebResourceContext.Font => RequestKind.Font,
        CoreWebView2WebResourceContext.Script => RequestKind.Script,
        CoreWebView2WebResourceContext.XmlHttpRequest => RequestKind.Xhr,
        CoreWebView2WebResourceContext.Fetch => RequestKind.Xhr,
        CoreWebView2WebResourceContext.Websocket => RequestKind.Websocket,
        CoreWebView2WebResourceContext.Ping => RequestKind.Ping,
        _ => RequestKind.Other,
    };

    public void Activate(TabModel? tab)
    {
        if (tab is null) return;

        if (tab.IsSleeping)
        {
            var previous = Active;
            // в разделённом экране выбираем ту половину, на которой был фокус
            if (IsSplit && previous is not null)
            {
                if (ReferenceEquals(previous, SplitLeft)) SplitLeft = tab;
                else SplitTab = tab;
            }
            _ = WakeAsync(tab);
            Active = tab;
            tab.LastActiveAt = DateTime.UtcNow;
            ActiveChanged?.Invoke(tab);
            return;
        }

        if (IsSplit && !ReferenceEquals(tab, SplitLeft) && !ReferenceEquals(tab, SplitTab))
        {
            // новая вкладка занимает половину сфокусированной страницы
            if (ReferenceEquals(Active, SplitTab)) SplitTab = tab;
            else SplitLeft = tab;
        }

        Active = tab;
        tab.LastActiveAt = DateTime.UtcNow;
        ApplyVisibility();
        ActiveChanged?.Invoke(tab);
    }

    /// <summary>Показывает активную вкладку, а в разделённом экране — обе половины.</summary>
    private void ApplyVisibility()
    {
        foreach (var other in Tabs)
        {
            other.IsActive = ReferenceEquals(other, Active);
            var visible = other.IsActive
                || (IsSplit && (ReferenceEquals(other, SplitLeft) || ReferenceEquals(other, SplitTab)));

            if (other.View.CoreWebView2 is not null || other.IsSleeping)
                other.View.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        if (IsSplit)
        {
            if (SplitLeft is not null) Grid.SetColumn(SplitLeft.View, 0);
            if (SplitTab is not null) Grid.SetColumn(SplitTab.View, 2);
        }
    }

    /// <summary>Переставляет вкладку на место другой (drag&drop в списке вкладок).</summary>
    public void MoveTab(TabModel tab, TabModel target)
    {
        var from = Tabs.IndexOf(tab);
        var to = Tabs.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;

        Tabs.Move(from, to);
        TabsChanged?.Invoke();
    }

    public void Close(TabModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;

        if (IsSplit && (ReferenceEquals(tab, SplitTab) || ReferenceEquals(tab, SplitLeft))) ExitSplit();
        Tabs.RemoveAt(index);
        _host.Children.Remove(tab.View);
        try { tab.View.Dispose(); } catch { }

        if (Tabs.Count == 0)
        {
            LastTabClosed?.Invoke();
            return;
        }

        if (ReferenceEquals(Active, tab))
            Activate(Tabs[Math.Min(index, Tabs.Count - 1)]);

        TabsChanged?.Invoke();
    }

    public void Sleep(TabModel tab)
    {
        if (tab.IsSleeping || tab.IsPinned || ReferenceEquals(tab, Active)) return;
        if (tab.View.CoreWebView2 is null) return;

        tab.SleepingUrl = tab.Url;
        try
        {
            _host.Children.Remove(tab.View);
            tab.View.Dispose();
        }
        catch (Exception ex)
        {
            App.Log("sleep: " + ex.Message);
        }

        tab.IsSleeping = true;
        tab.IsAudible = false;
    }

    public void SetMuted(TabModel tab, bool muted)
    {
        tab.IsMuted = muted;
        try
        {
            if (tab.Core is { } core) core.IsMuted = muted;
        }
        catch (Exception ex)
        {
            App.Log("mute: " + ex.Message);
        }
    }

    public void ToggleMuted(TabModel tab) => SetMuted(tab, !tab.IsMuted);

    public int SleepIdle(TimeSpan idle)
    {
        if (idle <= TimeSpan.Zero) return 0;
        var now = DateTime.UtcNow;
        var slept = 0;
        foreach (var tab in Tabs.ToList())
        {
            if (!TabSleepPolicy.ShouldAutoSleep(idle, now, tab.LastActiveAt,
                    ReferenceEquals(tab, Active), tab.IsPinned, tab.IsSleeping, tab.IsAudible, tab.IsMuted))
                continue;
            Sleep(tab);
            if (tab.IsSleeping) slept++;
        }
        return slept;
    }

    private async Task WakeAsync(TabModel tab)
    {
        var url = string.IsNullOrWhiteSpace(tab.SleepingUrl) ? tab.Url : tab.SleepingUrl!;
        var view = await CreateViewInTreeAsync();
        tab.View = view;
        tab.IsSleeping = false;
        Attach(tab);
        view.CoreWebView2!.Navigate(string.IsNullOrWhiteSpace(url) ? NewTabUrl : url);
        ApplyVisibility();
    }

    // ---------- разделение экрана ----------

    /// <summary>Правая половина разделённого экрана.</summary>
    public TabModel? SplitTab { get; private set; }
    /// <summary>Левая половина разделённого экрана.</summary>
    public TabModel? SplitLeft { get; private set; }
    public bool IsSplit => SplitTab is not null && SplitLeft is not null;
    private GridSplitter? _splitter;
    private DateTime _lastGestureAt = DateTime.MinValue;

    public bool ToggleSplit()
    {
        if (IsSplit)
        {
            ExitSplit();
            return true;
        }

        var other = Tabs.FirstOrDefault(t => !ReferenceEquals(t, Active) && !t.IsSleeping && t.Core is not null);
        if (other is null || Active is null) return false;

        SplitLeft = Active;
        SplitTab = other;
        _host.ColumnDefinitions.Clear();
        _host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        _host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromRgb(0xE2, 0xE3, 0xE6)),
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ResizeDirection = GridResizeDirection.Columns,
        };
        Grid.SetColumn(_splitter, 1);
        _host.Children.Add(_splitter);

        ApplyVisibility();
        return true;
    }

    public void ExitSplit()
    {
        if (!IsSplit) return;

        if (_splitter is not null)
        {
            _host.Children.Remove(_splitter);
            _splitter = null;
        }

        _host.ColumnDefinitions.Clear();
        _host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var tab in Tabs) Grid.SetColumn(tab.View, 0);

        SplitTab = null;
        SplitLeft = null;
        foreach (var tab in Tabs.Where(t => !ReferenceEquals(t, Active)))
        {
            if (tab.View.CoreWebView2 is not null || tab.IsSleeping)
                tab.View.Visibility = Visibility.Collapsed;
        }
        if (Active is not null) Active.View.Visibility = Visibility.Visible;
    }

    /// <summary>Клик по странице в разделённом экране делает её вкладку активной.</summary>
    public void FocusPane(TabModel tab)
    {
        if (!IsSplit || ReferenceEquals(Active, tab)) return;
        if (ReferenceEquals(tab, SplitLeft) || ReferenceEquals(tab, SplitTab))
            Activate(tab);
    }
    // ---------- навигация ----------

    public void GoBack()
    {
        if (Active?.Core is { CanGoBack: true } core) core.GoBack();
    }

    public void GoForward()
    {
        if (Active?.Core is { CanGoForward: true } core) core.GoForward();
    }

    public void Reload()
    {
        Active?.Core?.Reload();
    }

    public void ReloadActive()
    {
        Active?.Core?.Reload();
    }

    public void Stop()
    {
        Active?.Core?.Stop();
    }

    public void Navigate(string target)
    {
        if (Active?.Core is null) return;
        if (!IsSafeNavigationUrl(target))
        {
            App.Log("blocked navigation: " + PrivacyGuard.ForLog(target, App.LogUrls));
            Status?.Invoke("Переход по небезопасной схеме заблокирован");
            return;
        }
        Active.Core.Navigate(target);
    }

    /// <summary>Очистка кэша, cookie и данных сайтов в профиле WebView2.</summary>
    public async Task<bool> ClearBrowsingDataAsync()
    {
        var core = Active?.Core ?? Tabs.Select(t => t.Core).FirstOrDefault(c => c is not null);
        if (core is null) return false;
        try
        {
            var kinds = CoreWebView2BrowsingDataKinds.Cookies
                        | CoreWebView2BrowsingDataKinds.DiskCache
                        | CoreWebView2BrowsingDataKinds.CacheStorage
                        | CoreWebView2BrowsingDataKinds.AllDomStorage
                        | CoreWebView2BrowsingDataKinds.ServiceWorkers
                        | CoreWebView2BrowsingDataKinds.FileSystems
                        | CoreWebView2BrowsingDataKinds.IndexedDb
                        | CoreWebView2BrowsingDataKinds.LocalStorage
                        | CoreWebView2BrowsingDataKinds.WebSql
                        | CoreWebView2BrowsingDataKinds.AllSite;
            await core.Profile.ClearBrowsingDataAsync(kinds);
            App.Log("browsing data cleared");
            return true;
        }
        catch (Exception ex)
        {
            App.Log("clear browsing data: " + ex.Message);
            return false;
        }
    }

    public async Task SetZoomAsync(double factor)
    {
        if (Active is null) return;
        var view = Active.View;
        view.ZoomFactor = Math.Clamp(factor, 0.25, 3.0);
        Active.Zoom = view.ZoomFactor;
        if (Uri.TryCreate(Active.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            _store.SetZoom(uri.GetLeftPart(UriPartial.Authority), view.ZoomFactor);
        await Task.CompletedTask;
    }

    private void ApplySavedZoom(CoreWebView2 core, TabModel tab)
    {
        if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var uri)) return;
        var zoom = _store.GetZoom(uri.GetLeftPart(UriPartial.Authority));
        if (Math.Abs(zoom - 1.0) > 0.001)
        {
            tab.View.ZoomFactor = zoom;
            tab.Zoom = zoom;
        }
    }

    // ---------- страница новой вкладки ----------

    private async Task FillNewTabAsync(TabModel tab)
    {
        try
        {
            var sites = _store.TopSites(8)
                .Select(s => new
                {
                    title = string.IsNullOrWhiteSpace(s.Title) ? s.Url : s.Title,
                    url = s.Url,
                })
                .ToArray();

            var json = JsonSerializer.Serialize(sites);
            await tab.Core!.ExecuteScriptAsync($"window.soyka && window.soyka.sites({json});");
        }
        catch (Exception ex)
        {
            App.Log("newtab fill: " + ex.Message);
        }
    }

    // ---------- скриншот и печать ----------

    public async Task<string?> ScreenshotAsync()
    {
        var core = Active?.Core;
        if (core is null) return null;

        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Soyka");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"soyka-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.png");

        await using var stream = File.Create(file);
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        return file;
    }

    public void Print()
    {
        Active?.Core?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
    }

    public async Task<bool> SavePdfAsync(string path)
    {
        var core = Active?.Core;
        if (core is null) return false;
        return await core.PrintToPdfAsync(path, null);
    }

    public void OpenDevTools()
    {
        Active?.Core?.OpenDevToolsWindow();
    }

    // ---------- поиск на странице ----------

    public async Task<bool> FindAsync(string text, bool backwards = false)
    {
        var core = Active?.Core;
        if (core is null) return false;

        var script = $$"""
            (() => {
              if (!window.__soykaFind) {
                window.__soykaFind = (needle, back) => {
                  if (!needle) { window.getSelection()?.removeAllRanges(); return false; }
                  return window.find(needle, false, !!back, true, false, true, false);
                };
              }
              return window.__soykaFind({{JsonSerializer.Serialize(text)}}, {{(backwards ? "true" : "false")}});
            })()
            """;

        var result = await core.ExecuteScriptAsync(script);
        return result == "true";
    }

    // ---------- режим чтения ----------

    public const string ReaderUrl = "https://soyka.local/reader.html";

    public async Task<TabModel?> OpenReaderAsync(string title, string html, string source = "")
    {
        var tab = await NewTabAsync(ReaderUrl);
        var core = tab.Core;
        if (core is null) return null;

        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(150);
            try
            {
                var payload = JsonSerializer.Serialize(new { title, html, source });
                var result = await core.ExecuteScriptAsync($"window.soykaReader ? window.soykaReader.render({payload}) : null");
                if (result is not null and not "null") return tab;
            }
            catch
            {
                // страница ещё грузится
            }
        }

        return tab;
    }

    // ---------- управление загрузками ----------

    public double DownloadSpeedBps(long id)
    {
        lock (_downloadLock)
            return _downloadTrackers.TryGetValue(id, out var tracker) ? tracker.SpeedBps : 0;
    }

    public bool IsDownloadActive(long id)
    {
        lock (_downloadLock) return _downloadTrackers.ContainsKey(id);
    }

    public bool PauseDownload(long id)
    {
        DownloadTracker? tracker;
        lock (_downloadLock)
        {
            if (!_downloadTrackers.TryGetValue(id, out tracker) || tracker.Paused || tracker.CompletedHandled) return false;
            try
            {
                tracker.Operation.Pause();
            }
            catch (Exception ex)
            {
                App.Log("download pause: " + ex.Message);
                return false;
            }
            tracker.Paused = true;
            tracker.SpeedBps = 0;
        }

        _store.UpdateDownload(id, tracker.Operation.BytesReceived, (long)(tracker.Operation.TotalBytesToReceive ?? 0), "Paused");
        DownloadsChanged?.Invoke();
        return true;
    }

    public bool ResumeDownload(long id)
    {
        DownloadTracker? tracker;
        lock (_downloadLock)
        {
            if (!_downloadTrackers.TryGetValue(id, out tracker) || tracker.CompletedHandled) return false;
            try
            {
                tracker.Operation.Resume();
            }
            catch (Exception ex)
            {
                App.Log("download resume: " + ex.Message);
                return false;
            }
            tracker.Paused = false;
            tracker.LastReceived = tracker.Operation.BytesReceived;
            tracker.LastSampleAt = DateTime.UtcNow;
        }

        _store.UpdateDownload(id, tracker.Operation.BytesReceived, (long)(tracker.Operation.TotalBytesToReceive ?? 0), "InProgress");
        DownloadsChanged?.Invoke();
        return true;
    }

    public bool CancelDownload(long id)
    {
        DownloadTracker? tracker;
        lock (_downloadLock)
        {
            if (!_downloadTrackers.TryGetValue(id, out tracker)) return false;
            _downloadTrackers.Remove(id);
            try { tracker.Operation.Cancel(); }
            catch (Exception ex) { App.Log("download cancel: " + ex.Message); }
        }

        var path = tracker.Operation.ResultFilePath;
        long received = tracker.Operation.BytesReceived;
        long total = (long)(tracker.Operation.TotalBytesToReceive ?? 0);
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            App.Log("download partial delete: " + ex.Message);
        }
        _store.UpdateDownload(id, received, total, "Cancelled");
        DownloadsChanged?.Invoke();
        return true;
    }

    // ---------- выход ----------

    public void Shutdown()
    {
        ExitSplit();
        foreach (var tab in Tabs.ToList())
        {
            try
            {
                _host.Children.Remove(tab.View);
                tab.View.Dispose();
            }
            catch
            {
                // при выходе молчим
            }
        }

        Tabs.Clear();
        Active = null;
    }

    // ---------- сессия ----------

    public void SaveSession()
    {
        try
        {
            var list = Tabs
                .Where(t => !string.IsNullOrWhiteSpace(t.Url) && !t.Url.StartsWith(NewTabUrl, StringComparison.OrdinalIgnoreCase))
                .Select(t => new SessionTab(t.Url, t.Title, t.IsPinned, t.GroupColor, t.IsMuted))
                .ToList();

            var activeIndex = Active is null ? 0 : Tabs.IndexOf(Active);
            var json = JsonSerializer.Serialize(new { active = activeIndex, tabs = list },
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            File.WriteAllText(_sessionPath, json);
        }
        catch (Exception ex)
        {
            App.Log("save session: " + ex.Message);
        }
    }

    public async Task<bool> RestoreSessionAsync()
    {
        try
        {
            if (!File.Exists(_sessionPath)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(_sessionPath));
            if (!doc.RootElement.TryGetProperty("tabs", out var tabs)) return false;
            if (tabs.GetArrayLength() == 0) return false;

            var first = true;
            foreach (var item in tabs.EnumerateArray())
            {
                var url = StringOf(item, "url");
                if (string.IsNullOrWhiteSpace(url)) continue;
                var tab = await NewTabAsync(url, background: !first);
                tab.IsPinned = BoolOf(item, "pinned");
                // цвет стаи из session.json проходит белый список палитры в TabModel
                tab.GroupColor = StringOf(item, "groupColor") ?? "";
                SetMuted(tab, BoolOf(item, "muted"));
                first = false;
            }

            if (first) return false;

            var activeIndex = 0;
            if (doc.RootElement.TryGetProperty("active", out var activeElement) && activeElement.TryGetInt32(out var index))
                activeIndex = index;

            if (activeIndex > 0 && activeIndex < Tabs.Count) Activate(Tabs[activeIndex]);
            return true;
        }
        catch (Exception ex)
        {
            App.Log("restore session: " + ex.Message);
            return false;
        }
    }

    private static string? StringOf(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String) return value.GetString();
        var pascal = char.ToUpperInvariant(name[0]) + name[1..];
        if (element.TryGetProperty(pascal, out value) && value.ValueKind == JsonValueKind.String) return value.GetString();
        return null;
    }

    private static bool BoolOf(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return value.GetBoolean();
        var pascal = char.ToUpperInvariant(name[0]) + name[1..];
        return element.TryGetProperty(pascal, out value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False && value.GetBoolean();
    }
    // ---------- служебное ----------

    private void RaiseStatus(string url)
    {
        if (Tabs.Count > 0) Status?.Invoke(url);
    }
}

