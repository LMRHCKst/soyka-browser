namespace Soyka.Core.Tabs;

/// <summary>Детерминированная автогруппировка вкладок по доменам.</summary>
public static class SmartGrouping
{
    public static string NormalizeHost(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme is not ("http" or "https")) return "";
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
            host = host[4..];
        return host;
    }

    /// <summary>Стабильный цвет из палитры для домена (FNV-1a, не зависит от процесса).</summary>
    public static string ColorForHost(string host, IReadOnlyList<string> palette)
    {
        if (palette is null || palette.Count == 0) return "";
        var normalized = (host ?? "").Trim().ToLowerInvariant();
        if (normalized.Length == 0) return palette[0];
        uint hash = 2166136261;
        foreach (var ch in normalized)
        {
            hash ^= ch;
            hash *= 16777619;
        }
        return palette[(int)(hash % (uint)palette.Count)];
    }
}
