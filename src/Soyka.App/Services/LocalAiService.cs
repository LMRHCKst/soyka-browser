using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Soyka.Core.Ai;

namespace Soyka.Services;

public sealed record AiChatTurn(string Role, string Content);

/// <summary>
/// Локальный ИИ без LM Studio: сама Сойка запускает llama-server (Vulkan) на
/// самой маленькой скачанной GGUF-модели и общается с ним по localhost.
/// </summary>
public sealed class LocalAiService : IDisposable
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StringBuilder _log = new();
    private readonly object _logLock = new();
    private Process? _server;
    private int _port;
    private bool _ready;
    private List<AiModelInfo> _models = new();

    public bool IsReady => _ready && _server is { HasExited: false };
    public IReadOnlyList<AiModelInfo> Models => _models;
    public string? SelectedModelPath { get; private set; }
    public string ModelName { get; private set; } = "";
    public string StatusText { get; private set; } = "не запущен";
    public string LastError { get; private set; } = "";

    public IReadOnlyList<AiModelInfo> RefreshModels(string? preferredPath = null)
    {
        var envModel = Environment.GetEnvironmentVariable("SOYKA_LLM_MODEL");
        _models = AiRuntime.FindModels(FindModelRoots()).ToList();
        if (!string.IsNullOrWhiteSpace(envModel) && File.Exists(envModel))
        {
            var full = Path.GetFullPath(envModel);
            if (_models.All(m => !string.Equals(m.Path, full, StringComparison.OrdinalIgnoreCase)))
            {
                var info = new FileInfo(full);
                _models.Add(new AiModelInfo(full, Path.GetFileNameWithoutExtension(full), info.Length));
                _models = _models.OrderBy(m => m.SizeBytes).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        if (_models.Count == 0)
        {
            SelectedModelPath = null;
            ModelName = "";
            return _models;
        }

        AiModelInfo? chosen = null;
        if (!string.IsNullOrWhiteSpace(preferredPath))
            chosen = _models.FirstOrDefault(m => string.Equals(m.Path, preferredPath, StringComparison.OrdinalIgnoreCase));
        if (chosen is null && !string.IsNullOrWhiteSpace(SelectedModelPath))
            chosen = _models.FirstOrDefault(m => string.Equals(m.Path, SelectedModelPath, StringComparison.OrdinalIgnoreCase));
        if (chosen is null && !string.IsNullOrWhiteSpace(envModel))
            chosen = _models.FirstOrDefault(m => string.Equals(m.Path, Path.GetFullPath(envModel), StringComparison.OrdinalIgnoreCase));
        chosen ??= _models[0]; // по умолчанию — самая маленькая

        if (!string.Equals(SelectedModelPath, chosen.Path, StringComparison.OrdinalIgnoreCase))
            DisposeServer();
        SelectedModelPath = chosen.Path;
        ModelName = chosen.Name;
        return _models;
    }

    public bool SelectModel(AiModelInfo model)
    {
        if (_models.All(m => !string.Equals(m.Path, model.Path, StringComparison.OrdinalIgnoreCase))) return false;
        if (string.Equals(SelectedModelPath, model.Path, StringComparison.OrdinalIgnoreCase)) return true;
        SelectedModelPath = model.Path;
        ModelName = model.Name;
        DisposeServer();
        StatusText = $"выбрана модель {ModelName} · запуск на Vulkan0";
        return true;
    }

    public async Task<bool> EnsureReadyAsync(Action<string>? progress = null, CancellationToken ct = default)
    {
        if (IsReady) return true;
        await _gate.WaitAsync(ct);
        try
        {
            if (IsReady) return true;
            LastError = "";

            if (string.IsNullOrWhiteSpace(SelectedModelPath) || !File.Exists(SelectedModelPath))
                RefreshModels();
            if (string.IsNullOrWhiteSpace(SelectedModelPath) || !File.Exists(SelectedModelPath))
                throw new InvalidOperationException(
                    "Не нашла GGUF-модель. Скачай модель в LM Studio или положи .gguf в %LOCALAPPDATA%\\Soyka\\ai\\models.");
            var modelPath = SelectedModelPath;
            ModelName = Path.GetFileNameWithoutExtension(modelPath);

            progress?.Invoke("Ищу локальный llama.cpp…");
            var serverPath = FindRuntime();
            if (serverPath is null)
                throw new InvalidOperationException(
                    "Не нашла llama-server.exe. Положи Vulkan-рантайм в %LOCALAPPDATA%\\Soyka\\ai\\llama или задай SOYKA_LLAMA_SERVER.");

            var runtimeDir = Path.GetDirectoryName(serverPath)!;
            progress?.Invoke("Запускаю модель на видеокарте (Vulkan0)…");
            _port = FreePort();
            StartServer(serverPath, runtimeDir, modelPath, _port);

            progress?.Invoke("Загружаю модель в память видеокарты…");
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (_server is null || _server.HasExited)
                    throw new InvalidOperationException("llama-server завершился: " + LogTail());

                try
                {
                    using var response = await Http.GetAsync($"http://127.0.0.1:{_port}/health", ct);
                    if (response.IsSuccessStatusCode)
                    {
                        _ready = true;
                        StatusText = $"{ModelName} · Vulkan0 · GPU, все слои";
                        progress?.Invoke("Модель загружена на видеокарту");
                        return true;
                    }
                }
                catch (HttpRequestException)
                {
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                }

                await Task.Delay(350, ct);
            }

            throw new TimeoutException("Модель не запустилась за 60 секунд: " + LogTail());
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            StatusText = "Ошибка: " + ex.Message;
            DisposeServer();
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static List<string> FindModelRoots()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Soyka", "ai", "models"),
            Path.Combine(user, ".lmstudio", "models"),
            Path.Combine(user, ".cache", "lm-studio", "models"),
        };
        var envDir = Environment.GetEnvironmentVariable("SOYKA_LLM_DIR");
        if (!string.IsNullOrWhiteSpace(envDir)) roots.Insert(0, envDir);
        return roots;
    }

    private static string? FindRuntime()
    {
        var env = Environment.GetEnvironmentVariable("SOYKA_LLAMA_SERVER");
        var directories = new List<string>();
        if (!string.IsNullOrWhiteSpace(env)) directories.Add(env);
        directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Soyka", "ai", "llama"));
        try { directories.Add(Path.Combine(Soyka.App.BaseRoot, "ai", "llama")); } catch { }
        directories.Add(Path.Combine(AppContext.BaseDirectory, "runtime", "llama"));
        directories.Add(Path.Combine(AppContext.BaseDirectory, "llama"));
        return AiRuntime.FindServer(env, directories);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private void StartServer(string exe, string workingDir, string modelPath, int port)
    {
        DisposeServer();
        lock (_logLock) _log.Clear();

        var info = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in AiRuntime.BuildServerArguments(modelPath, port))
            info.ArgumentList.Add(argument);

        var server = new Process { StartInfo = info };
        server.OutputDataReceived += (_, e) => AppendLog(e.Data);
        server.ErrorDataReceived += (_, e) => AppendLog(e.Data);
        server.Start();
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
        _server = server;
        _ready = false;
    }

    private void AppendLog(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_logLock)
        {
            _log.AppendLine(line);
            if (_log.Length > 8000) _log.Remove(0, _log.Length - 6000);
        }
    }

    private string LogTail()
    {
        lock (_logLock)
        {
            var text = _log.ToString().Trim();
            return text.Length > 1200 ? text[^1200..] : text;
        }
    }

    public async Task<string> ChatAsync(IReadOnlyList<AiChatTurn> history,
        Action<string>? progress = null, CancellationToken ct = default)
    {
        if (!await EnsureReadyAsync(progress, ct))
            throw new InvalidOperationException(LastError.Length > 0 ? LastError : "Локальный ИИ не готов.");

        try
        {
            return await SendChatAsync(history, ct);
        }
        catch (HttpRequestException ex)
        {
            LastError = ex.Message;
            _ready = false;
            DisposeServer();
            if (!await EnsureReadyAsync(progress, ct))
                throw new InvalidOperationException(LastError.Length > 0 ? LastError : "Локальный ИИ не готов.");
            return await SendChatAsync(history, ct);
        }
    }

    private async Task<string> SendChatAsync(IReadOnlyList<AiChatTurn> history, CancellationToken ct)
    {
        var messages = new List<object>
        {
            new
            {
                role = "system",
                content = "Ты — локальный ИИ-помощник в браузере Сойка. Отвечай на языке пользователя, кратко и по делу. Не выдумывай факты.",
            },
        };
        foreach (var turn in history.TakeLast(6))
        {
            messages.Add(new
            {
                role = turn.Role == "assistant" ? "assistant" : "user",
                content = Truncate(turn.Content, 800),
            });
        }

        var payload = JsonSerializer.Serialize(new
        {
            model = "local",
            messages,
            temperature = 0.6,
            max_tokens = 512,
            stream = false,
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/v1/chat/completions")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        using var response = await Http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"llama-server HTTP {(int)response.StatusCode}: {Truncate(text, 400)}");

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
            throw new InvalidOperationException("Пустой ответ модели.");

        var message = choices[0].GetProperty("message");
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
        {
            var answer = (content.GetString() ?? "").Trim();
            if (answer.Length > 0) return answer;
        }
        if (message.TryGetProperty("reasoning_content", out var reasoning) && reasoning.ValueKind == JsonValueKind.String)
            return (reasoning.GetString() ?? "").Trim();

        return "";
    }

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= max ? value : value[..max] + "…";
    }

    public void Dispose()
    {
        DisposeServer();
        _gate.Dispose();
    }

    private void DisposeServer()
    {
        _ready = false;
        var server = _server;
        _server = null;
        if (server is null) return;
        try { if (!server.HasExited) server.Kill(entireProcessTree: true); } catch { }
        try { server.Dispose(); } catch { }
    }
}
