using System.Globalization;
using System.IO;

namespace Soyka.Core.Ai;

public sealed record AiModelInfo(string Path, string Name, long SizeBytes)
{
    public string Display => $"{Name} · {SizeBytes / 1_048_576} МБ";
}

/// <summary>Локальный ИИ: выбор модели, поиск llama-server и аргументы запуска на GPU.</summary>
public static class AiRuntime
{
    public const string GpuDevice = "Vulkan0";

    public static IReadOnlyList<AiModelInfo> FindModels(IEnumerable<string> roots, long minBytes = 1_000_000)
    {
        var found = new List<AiModelInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.gguf", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(file).ToLowerInvariant();
                    if (name.Contains("mmproj") || name.Contains("projector")) continue;
                    var normalized = file.Replace('\\', '/').ToLowerInvariant();
                    if (normalized.Contains("embed")) continue;

                    string fullPath;
                    long size;
                    try
                    {
                        fullPath = Path.GetFullPath(file);
                        size = new FileInfo(fullPath).Length;
                    }
                    catch { continue; }
                    if (size < minBytes || !seen.Add(fullPath)) continue;
                    found.Add(new AiModelInfo(fullPath, Path.GetFileNameWithoutExtension(fullPath), size));
                }
            }
            catch
            {
                // недоступная папка не должна ломать поиск остальных
            }
        }

        return found.OrderBy(m => m.SizeBytes).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? FindSmallestModel(IEnumerable<string> roots, long minBytes = 1_000_000) =>
        FindModels(roots, minBytes).FirstOrDefault()?.Path;

    public static string? FindServer(string? explicitPath, IEnumerable<string> candidateDirectories)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            if (Directory.Exists(explicitPath))
            {
                var candidate = Path.Combine(explicitPath, "llama-server.exe");
                if (File.Exists(candidate)) return candidate;
            }
            else if (File.Exists(explicitPath))
            {
                return explicitPath;
            }
        }

        foreach (var directory in candidateDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            var candidate = Path.Combine(directory, "llama-server.exe");
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    public static IReadOnlyList<string> BuildServerArguments(string modelPath, int port, string device = GpuDevice) => new[]
    {
        "-m", modelPath,
        "--host", "127.0.0.1",
        "--port", port.ToString(CultureInfo.InvariantCulture),
        "-c", "4096",
        "-ngl", "99",
        "--device", device,
        "--parallel", "1",
        "--no-warmup",
        "--flash-attn", "on",
        "--jinja",
        "--reasoning", "off",
    };
}
