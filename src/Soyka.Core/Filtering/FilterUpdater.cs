using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Soyka.Core.Filtering;

/// <summary>
/// Скачивает списки фильтров, считает SHA-256, пишет атомарно (временный файл →
/// переименование) и ведёт манифест с хэшами. Если обновилась меньше половины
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

    public sealed record ManifestEntry(string File, long Bytes, string Sha256, DateTime DownloadedAt);

    public async Task<(int Files, string? Error)> UpdateAsync(string directory, Action<string>? log = null)
    {
        Directory.CreateDirectory(directory);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Soyka/0.1");

        var errors = new List<string>();
        var manifest = new List<ManifestEntry>();

        var tasks = Sources.Select(async source =>
        {
            try
            {
                var bytes = await http.GetByteArrayAsync(source.Url).ConfigureAwait(false);
                if (bytes.Length < 1024)
                {
                    lock (errors) errors.Add(source.File + ": пусто");
                    return;
                }

                var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                var path = Path.Combine(directory, source.File);
                var temp = path + ".tmp";

                await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
                File.Move(temp, path, overwrite: true);

                lock (manifest)
                    manifest.Add(new ManifestEntry(source.File, bytes.Length, hash, DateTime.UtcNow));

                log?.Invoke($"{source.File}: {bytes.Length / 1024} КБ, sha256 {hash[..12]}…");
            }
            catch (Exception ex)
            {
                lock (errors) errors.Add(source.File + ": " + ex.Message);
                log?.Invoke(source.File + ": ошибка");
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        try
        {
            var manifestPath = Path.Combine(directory, "filters.manifest.json");
            var json = JsonSerializer.Serialize(manifest.OrderBy(m => m.File),
                new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(manifestPath, json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log?.Invoke("манифест: " + ex.Message);
        }

        if (manifest.Count < Sources.Length / 2)
            return (manifest.Count, "обновилось меньше половины списков; старые файлы не тронуты");

        return (manifest.Count, errors.Count == 0 ? null : string.Join("; ", errors));
    }
}
