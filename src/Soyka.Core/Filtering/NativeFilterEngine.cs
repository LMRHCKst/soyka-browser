using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Soyka.Core.Filtering;

/// <summary>
/// Движок фильтрации на adblock-rust (Brave). Загружается из soyka_filters.dll.
/// Все вызовы — с одного потока (в Сойке это поток WebView2).
/// </summary>
public sealed class NativeFilterEngine : IDisposable
{
    private const string Lib = "soyka_filters";
    private const string CacheMagic = "SOYKA-CACHE-1";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr soyka_engine_create();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int soyka_engine_add_list(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int soyka_engine_build(IntPtr handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int soyka_engine_check(
        IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string url,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string kind,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string method);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr soyka_engine_last_redirect(IntPtr handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr soyka_engine_last_rewrite(IntPtr handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr soyka_engine_last_rule(IntPtr handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr soyka_engine_cosmetic(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string pageUrl);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr soyka_engine_serialize(IntPtr handle, out UIntPtr length);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int soyka_engine_deserialize(IntPtr handle, byte[] bytes, UIntPtr length);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void soyka_string_free(IntPtr pointer);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void soyka_bytes_free(IntPtr pointer, UIntPtr length);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void soyka_engine_free(IntPtr handle);

    private readonly IntPtr _handle;
    private bool _disposed;

    public bool Loaded { get; private set; }
    public long LoadMs { get; private set; }
    public bool LoadedFromCache { get; private set; }
    public long ListBytes { get; private set; }
    public int ListFiles { get; private set; }

    public long RequestsChecked { get; private set; }
    public long RequestsBlocked { get; private set; }
    public long MatchTicks { get; private set; }

    /// <summary>Скриптлеты uBO для последней страницы, куда просили косметику.</summary>
    public string Scriptlets { get; private set; } = "";

    public string? LastRule { get; private set; }
    public string? LastRedirect { get; private set; }
    public string? LastRewrite { get; private set; }

    private NativeFilterEngine(IntPtr handle)
    {
        _handle = handle;
    }

    public static NativeFilterEngine? TryCreate(string filtersDirectory, string cachePath, out string status)
    {
        status = "";
        var stopwatch = Stopwatch.StartNew();

        IntPtr handle;
        try
        {
            handle = soyka_engine_create();
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            status = "dll не загрузилась: " + ex.Message;
            return null;
        }

        if (handle == IntPtr.Zero)
        {
            status = "движок не создался";
            return null;
        }

        var engine = new NativeFilterEngine(handle);

        try
        {
            if (!Directory.Exists(filtersDirectory))
            {
                status = "нет папки фильтров";
                engine.Dispose();
                return null;
            }

            var allFiles = Directory.GetFiles(filtersDirectory, "*.txt");
            var sourceNames = new HashSet<string>(FilterUpdater.Sources.Select(s => s.File), StringComparer.OrdinalIgnoreCase);
            var hashes = FilterUpdater.LoadManifestHashes(filtersDirectory);
            var files = allFiles.Where(file =>
            {
                var name = Path.GetFileName(file);
                if (!sourceNames.Contains(name)) return true;
                if (hashes is null || !hashes.TryGetValue(name, out var expected)) return false;
                try
                {
                    var bytes = File.ReadAllBytes(file);
                    var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    return false;
                }
            }).ToArray();

            if (files.Length == 0)
            {
                status = "нет проверенных файлов фильтров";
                engine.Dispose();
                return null;
            }

            var newestList = files.Max(f => File.GetLastWriteTimeUtc(f));

            if (File.Exists(cachePath) && File.GetLastWriteTimeUtc(cachePath) > newestList)
            {
                var cachedFile = File.ReadAllBytes(cachePath);
                var magic = System.Text.Encoding.ASCII.GetBytes(CacheMagic);
                var valid = cachedFile.Length > magic.Length + 16 &&
                            cachedFile.AsSpan(0, magic.Length).SequenceEqual(magic);
                var cached = valid ? cachedFile[magic.Length..] : Array.Empty<byte>();

                if (cached.Length > 0 &&
                    soyka_engine_deserialize(handle, cached, (UIntPtr)(ulong)cached.Length) == 0)
                {
                    engine.Loaded = true;
                    engine.LoadedFromCache = true;
                    engine.ListFiles = files.Length;
                }
            }

            if (!engine.Loaded)
            {
                foreach (var file in files.OrderBy(f => f))
                {
                    var text = File.ReadAllText(file);
                    engine.ListBytes += text.Length;
                    if (soyka_engine_add_list(handle, text) != 0)
                    {
                        status = "не разобрался список " + Path.GetFileName(file);
                        engine.Dispose();
                        return null;
                    }
                }

                if (soyka_engine_build(handle) != 0)
                {
                    status = "движок не собрался";
                    engine.Dispose();
                    return null;
                }

                engine.Loaded = true;
                engine.ListFiles = files.Length;
                TryWriteCache(handle, cachePath);
            }

            engine.LoadMs = stopwatch.ElapsedMilliseconds;
            status = $"rust: {engine.ListFiles} списков, {(engine.LoadedFromCache ? "из кэша" : engine.ListBytes / 1024 + " КБ разобрано")}, {engine.LoadMs} мс";
            return engine;
        }
        catch (Exception ex)
        {
            status = "rust-движок упал: " + ex.Message;
            engine.Dispose();
            return null;
        }
    }

    private static void TryWriteCache(IntPtr handle, string cachePath)
    {
        try
        {
            var pointer = soyka_engine_serialize(handle, out var length);
            var size = (int)(ulong)length;
            if (pointer == IntPtr.Zero || size <= 0) return;

            var buffer = new byte[size];
            Marshal.Copy(pointer, buffer, 0, size);
            soyka_bytes_free(pointer, length);

            var magic = System.Text.Encoding.ASCII.GetBytes(CacheMagic);
            var payload = new byte[magic.Length + buffer.Length];
            magic.CopyTo(payload, 0);
            buffer.CopyTo(payload, magic.Length);

            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temp = cachePath + ".tmp";
            File.WriteAllBytes(temp, payload);
            File.Move(temp, cachePath, overwrite: true);
        }
        catch
        {
            // кэш — необязательная оптимизация
        }
    }

    public bool IsBlocked(Uri uri, string? documentHost, RequestKind kind)
    {
        if (!Loaded || _disposed) return false;
        if (uri.Scheme is not ("http" or "https")) return false;

        var started = Environment.TickCount64;
        RequestsChecked++;

        try
        {
            var source = string.IsNullOrWhiteSpace(documentHost) ? "" : "https://" + documentHost + "/";
            var flags = soyka_engine_check(_handle, uri.AbsoluteUri, source, KindName(kind), "GET");

            LastRedirect = (flags & 2) != 0 ? ReadString(soyka_engine_last_redirect(_handle)) : null;
            LastRewrite = (flags & 4) != 0 ? ReadString(soyka_engine_last_rewrite(_handle)) : null;
            if ((flags & 1) != 0)
            {
                // правило храним только для заблокированного запроса: иначе
                // следующая разрешённая загрузка затирает его пустотой
                LastRule = ReadString(soyka_engine_last_rule(_handle));
                RequestsBlocked++;
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            MatchTicks += Environment.TickCount64 - started;
        }
    }

    /// <summary>CSS скрытия и скриптлеты для страницы. Пустая строка — нечего скрывать.</summary>
    public string CosmeticCss(string? pageUrl, out string script)
    {
        script = "";
        if (!Loaded || _disposed || string.IsNullOrWhiteSpace(pageUrl)) return "";

        try
        {
            var pointer = soyka_engine_cosmetic(_handle, pageUrl);
            if (pointer == IntPtr.Zero) return "";

            try
            {
                var json = Marshal.PtrToStringUTF8(pointer);
                if (string.IsNullOrWhiteSpace(json)) return "";

                using var doc = JsonDocument.Parse(json);
                var css = doc.RootElement.TryGetProperty("css", out var cssElement) ? cssElement.GetString() ?? "" : "";
                script = doc.RootElement.TryGetProperty("script", out var scriptElement) ? scriptElement.GetString() ?? "" : "";
                Scriptlets = script;
                return css;
            }
            finally
            {
                soyka_string_free(pointer);
            }
        }
        catch
        {
            return "";
        }
    }

    private static string? ReadString(IntPtr pointer) =>
        pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);

    private static string KindName(RequestKind kind) => kind switch
    {
        RequestKind.Document => "Document",
        RequestKind.Subdocument => "Subdocument",
        RequestKind.Script => "Script",
        RequestKind.Image => "Image",
        RequestKind.Stylesheet => "Stylesheet",
        RequestKind.Font => "Font",
        RequestKind.Media => "Media",
        RequestKind.Xhr => "Xmlhttprequest",
        RequestKind.Ping => "Ping",
        RequestKind.Websocket => "Websocket",
        _ => "Other",
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loaded = false;

        try
        {
            soyka_engine_free(_handle);
        }
        catch
        {
            // при выходе молчим
        }
    }
}
