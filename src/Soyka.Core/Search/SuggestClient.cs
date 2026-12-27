using System.Text.Json;

namespace Soyka.Core.Search;

/// <summary>Подсказки из suggest-сервиса Яндекса, с кэшем и отменой устаревших запросов.</summary>
public sealed class SuggestClient
{
    private static readonly HttpClient Http = CreateClient();
    private readonly Dictionary<string, (DateTime At, string[] Items)> _cache = new();
    private readonly object _lock = new();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(2500) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        return client;
    }

    public async Task<IReadOnlyList<string>> GetAsync(string query, CancellationToken ct)
    {
        query = (query ?? "").Trim();
        if (query.Length < 2) return Array.Empty<string>();

        lock (_lock)
        {
            if (_cache.TryGetValue(query, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(10))
                return hit.Items;
        }

        try
        {
            var url = $"https://suggest.yandex.ru/suggest-ff.cgi?part={Uri.EscapeDataString(query)}&uil=ru&v=4&sn=5";
            var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() < 2)
                return Array.Empty<string>();

            var items = new List<string>();
            foreach (var item in doc.RootElement[1].EnumerateArray())
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text)) items.Add(text);
            }

            lock (_lock)
            {
                _cache[query] = (DateTime.UtcNow, items.ToArray());
                if (_cache.Count > 300) _cache.Clear();
            }
            return items;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
