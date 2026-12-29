using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Soyka.Core.Data;
using Soyka.Core.Security;

namespace Soyka;

public partial class App : Application
{
    /// <summary>Общий каталог всех профилей: %LOCALAPPDATA%\Soyka.</summary>
    public static string Version { get; } = ResolveVersion();

    private static readonly BlockingCollection<string> LogQueue = new(8192);
    private static readonly object LogWorkerLock = new();
    private static bool _logWorkerStarted;

    private static string ResolveVersion()
    {
        var info = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(info) ? "0.0" : info.Split('+')[0];
    }

    public static string BaseRoot { get; private set; } = "";
    /// <summary>Каталог текущего профиля (данные, сессия, база, кэш фильтров).</summary>
    public static string Root { get; private set; } = "";
    public static string ProfileId { get; private set; } = ProfileManager.DefaultId;
    public static string ProfileName { get; private set; } = ProfileManager.DefaultName;
    public static string LogPath { get; private set; } = "";
    public static CoreWebView2Environment? WebEnvironment { get; private set; }
    public static MainWindow? Instance { get; private set; }
    /// <summary>Писать полные URL в отладочный журнал (по умолчанию только домен).</summary>
    public static bool LogUrls { get; set; }
    /// <summary>Отправлять DNT и Sec-GPC вместе с запросами.</summary>
    public static bool SendPrivacySignals { get; set; } = true;

    private static string MutexName => ProfileId == ProfileManager.DefaultId
        ? "SoykaBrowserInstance_v1"
        : "SoykaBrowserInstance_v1_" + ProfileId;

    private static string PipeName => ProfileId == ProfileManager.DefaultId
        ? "SoykaBrowserPipe_v1"
        : "SoykaBrowserPipe_v1_" + ProfileId;

    private static Mutex? _instanceMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log("unhandled dispatcher: " + args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log("unhandled appdomain: " + args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log("unobserved task: " + args.Exception);
            args.SetObserved();
        };

        BaseRoot = PortableMode.ResolveBaseRoot(
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            e.Args);
        Directory.CreateDirectory(BaseRoot);

        var requestedProfile = ProfileArgument(e.Args);
        if (string.IsNullOrWhiteSpace(requestedProfile))
        {
            ProfileId = ProfileManager.DefaultId;
            ProfileName = ProfileManager.DefaultName;
            Root = BaseRoot;
        }
        else
        {
            var profile = ProfileManager.GetOrCreate(BaseRoot, requestedProfile);
            ProfileId = profile.Id;
            ProfileName = profile.Name;
            Root = profile.Root;
        }

        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Path.Combine(Root, "logs"));
        LogPath = Path.Combine(Root, "logs", "soyka.log");

        _instanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            ForwardToRunningInstance(e.Args);
            Shutdown(0);
            return;
        }

        Log($"start {DateTime.Now:HH:mm:ss.fff} profile={ProfileId}");

        var clearFlag = Path.Combine(Root, "clear_on_exit.flag");
        if (File.Exists(clearFlag))
        {
            try
            {
                var profileData = Path.Combine(Root, "profile");
                if (Directory.Exists(profileData)) Directory.Delete(profileData, recursive: true);
                File.Delete(clearFlag);
                Log("profile cleared on exit");
            }
            catch (Exception ex)
            {
                Log("profile clear failed: " + ex.Message);
            }
        }

        try
        {
            // WebView2 environment создаётся один раз на процесс, поэтому настройка
            // читается из БД до старта окна и применяется только после перезапуска.
            // При любой ошибке чтения остаёмся на приватном значении по умолчанию (блокируем).
            var blockThirdPartyCookies = true;
            try
            {
                var bootstrapStore = new Store(Path.Combine(Root, "soyka.db"));
                blockThirdPartyCookies = bootstrapStore.Get("privacy.block_third_party_cookies", "1") == "1";
            }
            catch (Exception ex)
            {
                Log("privacy setting read failed, defaulting to block third-party cookies: " + ex.Message);
            }

            var browserArguments = BrowserArguments.Build(blockThirdPartyCookies);
            Log("browser args: " + browserArguments);

            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = browserArguments,
                Language = "ru-RU",
            };
            WebEnvironment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(Root, "profile"),
                options: options);
            Log("webview2 " + WebEnvironment.BrowserVersionString);
        }
        catch (Exception ex)
        {
            Log("webview2 init failed: " + ex);
            MessageBox.Show("Не удалось поднять WebView2:\n" + ex.Message, "Soyka");
            Shutdown(1);
            return;
        }

        base.OnStartup(e);

        var window = new MainWindow();
        Instance = window;
        window.Show();
        StartPipeServer();

        var debugIndex = Array.IndexOf(e.Args, "--debug-port");
        if (debugIndex >= 0 && debugIndex + 1 < e.Args.Length && int.TryParse(e.Args[debugIndex + 1], out var debugPort))
        {
            var debugToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            try
            {
                // токен не пишем в общий журнал: только отдельный файл профиля для отладки
                var tokenPath = Path.Combine(Root, "debug.token");
                File.WriteAllText(tokenPath, debugToken);
                Log("debug token file: " + tokenPath);
            }
            catch (Exception ex)
            {
                Log("debug token file failed: " + ex.Message);
            }
            new DebugServer(window, debugPort, debugToken).Start();
        }
    }

    private static string? ProfileArgument(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--profile", StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Length ? args[i + 1] : null;
            if (arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
                return arg["--profile=".Length..];
        }
        return null;
    }

    private static void ForwardToRunningInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(900);

            using var writer = new StreamWriter(client) { AutoFlush = true };
            var url = args.FirstOrDefault(a => Uri.TryCreate(a, UriKind.Absolute, out var uri)
                                               && uri.Scheme is "http" or "https" or "file");
            writer.WriteLine(url ?? "activate");
        }
        catch
        {
            // работающий экземпляр не ответил — второй просто закроется
        }
    }

    private static void StartPipeServer() => _ = Task.Run(async () =>
    {
        while (true)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync();

                using var reader = new StreamReader(server);
                var line = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(line)) continue;

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    var window = Instance;
                    if (window is null) return;

                    if (line == "activate") window.ActivateExisting();
                    else window.OpenExternalUrl(line);
                });
            }
            catch
            {
                await Task.Delay(500);
            }
        }
    });

    public static void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
        EnsureLogWorker();
        if (LogQueue.TryAdd(line)) return;

        try
        {
            if (LogPath.Length > 0) File.AppendAllText(LogPath, line + "\r\n");
        }
        catch
        {
        }
    }

    private static void EnsureLogWorker()
    {
        lock (LogWorkerLock)
        {
            if (_logWorkerStarted) return;
            _logWorkerStarted = true;
            Task.Factory.StartNew(LogWriterLoop, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    private static void LogWriterLoop()
    {
        var batch = new List<string>(64);
        try
        {
            foreach (var first in LogQueue.GetConsumingEnumerable())
            {
                batch.Clear();
                batch.Add(first);
                while (batch.Count < 64 && LogQueue.TryTake(out var more)) batch.Add(more);
                if (LogPath.Length == 0) continue;
                try
                {
                    var info = new FileInfo(LogPath);
                    if (info.Exists && info.Length > 2_000_000)
                    {
                        var old = LogPath + ".old";
                        try { File.Move(LogPath, old, overwrite: true); } catch { }
                    }
                    File.AppendAllText(LogPath, string.Join("\r\n", batch) + "\r\n");
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }
}
