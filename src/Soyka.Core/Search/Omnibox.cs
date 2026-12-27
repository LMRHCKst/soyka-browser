using System.Text.RegularExpressions;

namespace Soyka.Core.Search;

public sealed record OmniboxTarget(bool IsUrl, string Target, string? Bang = null);

/// <summary>Решает, что ввёл человек: адрес или поисковый запрос.</summary>
public static partial class Omnibox
{
    public const string DefaultSearch = "https://yandex.ru/search/?text={0}";

    private static readonly Dictionary<string, (string Name, string Template)> Bangs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["g"] = ("Google", "https://www.google.com/search?q={0}"),
        ["w"] = ("Википедия", "https://ru.wikipedia.org/w/index.php?search={0}"),
        ["yt"] = ("YouTube", "https://www.youtube.com/results?search_query={0}"),
        ["gh"] = ("GitHub", "https://github.com/search?q={0}"),
        ["vk"] = ("ВКонтакте", "https://vk.com/search?c%5Bq%5D={0}&c%5Bsection%5D=auto"),
        ["wp"] = ("Википедия", "https://ru.wikipedia.org/w/index.php?search={0}"),
        ["m"] = ("Маркет", "https://market.yandex.ru/search?text={0}"),
        ["kp"] = ("Кинопоиск", "https://www.kinopoisk.ru/index.php?kp_query={0}"),
    };

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]*://")]
    private static partial Regex Scheme();

    [GeneratedRegex(@"^[a-zA-Z0-9-]+(\.[a-zA-Z0-9-]+)+(:\d+)?([/?#].*)?$")]
    private static partial Regex HostLike();

    [GeneratedRegex(@"^localhost(:\d+)?([/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalHost();

    public static OmniboxTarget Resolve(string raw, string searchTemplate = DefaultSearch)
    {
        var input = (raw ?? "").Trim();
        if (input.Length == 0) return new OmniboxTarget(false, "");

        // бэнги: !w кот
        if (input.StartsWith('!'))
        {
            var space = input.IndexOf(' ');
            if (space > 1)
            {
                var bang = input[1..space];
                var query = input[(space + 1)..].Trim();
                if (Bangs.TryGetValue(bang, out var presets))
                    return new OmniboxTarget(true, string.Format(presets.Template, Uri.EscapeDataString(query)), presets.Name);
            }
        }

        if (Scheme().IsMatch(input))
            return new OmniboxTarget(true, input);

        if (input.Contains(' ') || input.Contains('\n'))
            return new OmniboxTarget(false, string.Format(searchTemplate, Uri.EscapeDataString(input)));

        if (LocalHost().IsMatch(input))
            return new OmniboxTarget(true, "http://" + input);

        if (HostLike().IsMatch(input))
            return new OmniboxTarget(true, "https://" + input);

        return new OmniboxTarget(false, string.Format(searchTemplate, Uri.EscapeDataString(input)));
    }

    public static string BangName(string bang) =>
        Bangs.TryGetValue(bang.TrimStart('!'), out var p) ? p.Name : "поиск";

    public static bool IsSearchTemplate(string target) =>
        target.Contains("search") || target.Contains("text=") || target.Contains("query=");
}
