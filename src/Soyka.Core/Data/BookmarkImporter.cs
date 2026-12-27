using System.Net;
using System.Text.RegularExpressions;

namespace Soyka.Core.Data;

/// <summary>
/// Разбор HTML-экспорта закладок (Netscape Bookmark File) — формат одинаковый
/// у Яндекса, Edge и любого Chromium. Чужие профили не читаем: только файл,
/// который человек выгрузил сам.
/// </summary>
public static partial class BookmarkImporter
{
    [GeneratedRegex("<A\\s+[^>]*HREF\\s*=\\s*[\"'](?<url>[^\"']+)[\"'][^>]*>(?<title>.*?)</A>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Link();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    public static IReadOnlyList<(string Url, string Title)> Parse(string html)
    {
        var result = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in Link().Matches(html))
        {
            var url = WebUtility.HtmlDecode(match.Groups["url"].Value).Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                continue;

            var title = Tag().Replace(WebUtility.HtmlDecode(match.Groups["title"].Value), " ").Trim();
            if (title.Length == 0) title = url;
            if (!seen.Add(url)) continue;

            result.Add((url, title));
        }

        return result;
    }
}
