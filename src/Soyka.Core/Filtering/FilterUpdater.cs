using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Soyka.Core.Filtering;

/// <summary>
/// Скачивает списки фильтров, считает SHA-256, пишет атомарно (временный файл →
/// переименование) и ведёт манифест с хэшами. Если обновилось меньше половины
/// списков, старые файлы остаются нетронутыми.
/// </summary>
public sealed class FilterUpdater
{
    public static readonly (string File, string Url)[] Sources =
    {
        ("10-adguard-russian.txt", "https://filters.adtidy.org/extension/ublock/filters/1.txt"),
        ("11-easylist.txt", "https://easylist.to/easylist/easylist.txt"),
        ("12-easyprivacy.txt", "https://easylist.to/easylist/easyprivacy.txt"),
        ("20-ubo-filters.txt", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters.txt"),
        ("21-ubo-privacy.txt", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/privacy.txt"),
        ("22-ubo-badware.txt", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/badware.txt"),
        ("23-ubo-unbreak.txt", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/unbreak.txt"),
        ("24-ubo-quick-fixes.txt", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/quick-fixes.txt"),
        ("30-hosts-stevenblack.txt", "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts"),
        ("31-hosts-adservers.txt", "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext"),
        ("40-annoyances.txt", "https://easylist.to/easylist/fanboy-annoyance.txt"),
    };

    private const int MinListBytes = 1024;
    private const int MaxListBytes = 15_000_000;

    public sealed record ManifestEntry(string File, long Bytes, string Sha256, DateTime DownloadedAt);

    public static Dictionary<string, string>? LoadManifestHashes(string directory)
    {
        var path = Path.Combine(directory, "filters.manifest.json");
        if (!File.Exists(path)) return null;

        try
        {
            var entries = JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (entries is not null)
            {
                foreach (var entry in entries)
                {
                    if (!string.IsNullOrWhiteSpace(entry.File) && !string.IsNullOrWhiteSpace(entry.Sha256))
                        map[entry.File] = entry.Sha256;
                }
            }
            return map;
        }
        catch
        {
            // повреждённый манифест не должен открывать доверие к скачанным спискам
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task<(int Files, string? Error)> UpdateAsync(string directory, Action<string>? log = null)
    {
        Directory.CreateDirectory(directory);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Soyka/0.1");

        var errors = new List<string>();
        var staged = new List<(string File, string Temp, ManifestEntry Entry)>();

        var tasks = Sources.Select(async source =>
        {
            string? temp = null;
            try
            {
                using var response = await http.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > MaxListBytes)
                    throw new InvalidDataException("файл больше 15 МБ");

                await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var memory = new MemoryStream();
                var buffer = new byte[65_536];
                var total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxListBytes) throw new InvalidDataException("файл больше 15 МБ");
                    memory.Write(buffer, 0, read);
                }

                if (total < MinListBytes) throw new InvalidDataException("пусто");

                var bytes = memory.ToArray();
                var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                temp = Path.Combine(directory, $".{source.File}.{Guid.NewGuid():N}.tmp");
                await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);

                var entry = new ManifestEntry(source.File, bytes.Length, hash, DateTime.UtcNow);
                lock (staged) staged.Add((source.File, temp, entry));
                temp = null;

                log?.Invoke($"{source.File}: {bytes.Length / 1024} КБ, sha256 {hash[..12]}…");
            }
            catch (Exception ex)
            {
                lock (errors) errors.Add(source.File + ": " + ex.Message);
                log?.Invoke(source.File + ": ошибка");
            }
            finally
            {
                if (temp is not null)
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var minFiles = (Sources.Length + 1) / 2;
        if (staged.Count < minFiles)
        {
            foreach (var item in staged)
            {
                try { File.Delete(item.Temp); } catch { }
            }
            return (staged.Count,
                $"обновилось меньше половины списков ({staged.Count} из {Sources.Length}); старые файлы не тронуты");
        }

        var manifest = new List<ManifestEntry>();
        foreach (var item in staged.OrderBy(x => x.File, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var path = Path.Combine(directory, item.File);
                File.Move(item.Temp, path, overwrite: true);
                manifest.Add(item.Entry);
            }
            catch (Exception ex)
            {
                lock (errors) errors.Add(item.File + ": " + ex.Message);
                try { File.Delete(item.Temp); } catch { }
            }
        }

        try
        {
            var manifestPath = Path.Combine(directory, "filters.manifest.json");
            var tempManifest = manifestPath + ".tmp";
            var json = JsonSerializer.Serialize(manifest.OrderBy(m => m.File),
                new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(tempManifest, json).ConfigureAwait(false);
            File.Move(tempManifest, manifestPath, overwrite: true);
        }
        catch (Exception ex)
        {
            log?.Invoke("манифест: " + ex.Message);
        }

        return (manifest.Count, errors.Count == 0 ? null : string.Join("; ", errors));
    }
}
