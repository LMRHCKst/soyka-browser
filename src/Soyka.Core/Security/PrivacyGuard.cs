namespace Soyka.Core.Security;

/// <summary>Приватность: чистка адресов для истории и безопасное логирование.</summary>
public static class PrivacyGuard
{
    private static readonly HashSet<string> TrackingKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "yclid", "ysclid",
        "msclkid", "twclid", "mc_eid", "mc_cid", "igshid", "_openstat",
        "srsltid", "mkt_tok",
    };

    public static bool IsTrackingParam(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        key = key.Trim();
        return key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingKeys.Contains(key);
    }

    /// <summary>
    /// Адрес для истории без utm_* и известных tracking-параметров и без якоря (#...).
    /// Обычные адреса без трекинга возвращаются без изменений.
    /// </summary>
    public static string CleanHistoryUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return url!;

        var hadTracking = false;
        var keptQuery = "";
        if (!string.IsNullOrEmpty(uri.Query))
        {
            var raw = uri.Query.TrimStart('?');
            var parts = raw.Split('&', StringSplitOptions.RemoveEmptyEntries);
            var kept = new List<string>(parts.Length);
            foreach (var part in parts)
            {
                var keyPart = part.Split('=', 2)[0];
                string decoded;
                try { decoded = Uri.UnescapeDataString(keyPart); }
                catch { decoded = keyPart; }

                if (IsTrackingParam(decoded))
                {
                    hadTracking = true;
                    continue;
                }
                kept.Add(part);
            }
            keptQuery = string.Join("&", kept);
        }

        if (hadTracking || !string.IsNullOrEmpty(uri.Fragment))
        {
            var builder = new UriBuilder(uri)
            {
                Query = keptQuery,
                Fragment = "",
            };
            return builder.Uri.AbsoluteUri;
        }

        return url!;
    }

    /// <summary>Адрес для журнала: полный или только схема+хост.</summary>
    public static string ForLog(string? url, bool logFullUrl)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (logFullUrl) return url!;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return uri.GetLeftPart(UriPartial.Authority) + (uri.AbsolutePath is "/" or "" ? "" : "/…");
        return "(неразборчивый адрес)";
    }
}
