using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Soyka;

/// <summary>
/// Отладочный канал только для разработки (--debug-port N).
/// Позволяет дёргать команды интерфейса из скриптов без имитации клавиатуры.
/// </summary>
public sealed class DebugServer
{
    private readonly TcpListener _listener;
    private readonly MainWindow _window;
    private readonly int _port;
    private readonly string _token;
    private readonly SemaphoreSlim _slots = new(32, 32);

    public DebugServer(MainWindow window, int port, string token)
    {
        _window = window;
        _port = port;
        _token = token;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public void Start()
    {
        try
        {
            _listener.Start();
            App.Log($"debug: http://127.0.0.1:{_port}/");
            _ = Task.Run(AcceptLoopAsync);
        }
        catch (Exception ex)
        {
            App.Log("debug start failed: " + ex.Message);
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync();
            }
            catch
            {
                return;
            }

            if (!_slots.Wait(0))
            {
                try { client.Dispose(); } catch { }
                continue;
            }

            _ = Task.Run(async () =>
            {
                try { await HandleAsync(client); }
                finally { _slots.Release(); }
            });
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            using var _ = client;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 8192, leaveOpen: true);

            var requestLine = await ReadLineLimitedAsync(reader, 8192, cts.Token) ?? "";
            var headerCount = 0;
            var headerChars = 0;
            while (true)
            {
                var line = await ReadLineLimitedAsync(reader, 4096, cts.Token);
                if (string.IsNullOrEmpty(line)) break;
                headerCount++;
                headerChars += line.Length;
                if (headerCount > 64 || headerChars > 16384)
                {
                    await RespondAsync(stream, 400, "headers too large");
                    return;
                }
            }

            var parts = requestLine.Split(' ');
            if (parts.Length < 2)
            {
                await RespondAsync(stream, 400, "bad request");
                return;
            }

            var path = parts[1];
            var queryIndex = path.IndexOf('?');
            var route = queryIndex >= 0 ? path[..queryIndex] : path;
            var query = queryIndex >= 0 ? ParseQuery(path[(queryIndex + 1)..]) : new Dictionary<string, string>();

            if (!query.TryGetValue("token", out var suppliedToken) || !TokenMatches(suppliedToken, _token))
            {
                await RespondAsync(stream, 403, "forbidden");
                return;
            }

            switch (route)
            {
                case "/state":
                    await RespondAsync(stream, 200, JsonSerializer.Serialize(_window.DebugState()));
                    break;

                case "/cmd":
                    if (!query.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
                    {
                        await RespondAsync(stream, 400, "no name");
                        break;
                    }
                    _window.DebugCommand(name);
                    await RespondAsync(stream, 200, "ok");
                    break;

                case "/js":
                    if (!query.TryGetValue("code", out var code))
                    {
                        await RespondAsync(stream, 400, "no code");
                        break;
                    }
                    var result = await _window.DebugScriptAsync(Encoding.UTF8.GetString(Convert.FromBase64String(code)));
                    await RespondAsync(stream, 200, result ?? "null");
                    break;

                case "/quit":
                    await RespondAsync(stream, 200, "bye");
                    _window.Dispatcher.Invoke(() => _window.ForceClose());
                    break;

                default:
                    await RespondAsync(stream, 404, "not found");
                    break;
            }
        }
        catch (Exception ex)
        {
            App.Log("debug handler: " + ex.Message);
        }
    }

    private static async Task RespondAsync(Stream stream, int status, string body)
    {
        var payload = Encoding.UTF8.GetBytes(body ?? "");
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {(status == 200 ? "OK" : "ERR")}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {payload.Length}\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(header);
        await stream.WriteAsync(payload);
        await stream.FlushAsync();
    }

    private static async Task<string?> ReadLineLimitedAsync(StreamReader reader, int maxChars,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var one = new char[1];
        while (true)
        {
            var read = await reader.ReadAsync(one.AsMemory(0, 1), cancellationToken);
            if (read == 0) return builder.Length == 0 ? null : builder.ToString();
            var c = one[0];
            if (c == '\n') return builder.ToString();
            if (c == '\r') continue;
            if (builder.Length >= maxChars) throw new InvalidDataException("request line too long");
            builder.Append(c);
        }
    }

    private static bool TokenMatches(string supplied, string expected)
    {
        var left = Encoding.UTF8.GetBytes(supplied);
        var right = Encoding.UTF8.GetBytes(expected);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static Dictionary<string, string> ParseQuery(string raw)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index < 0) continue;
            result[Uri.UnescapeDataString(pair[..index])] = Uri.UnescapeDataString(pair[(index + 1)..]);
        }
        return result;
    }
}
