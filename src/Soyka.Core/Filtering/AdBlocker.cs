using System.Text;
using System.Text.RegularExpressions;

namespace Soyka.Core.Filtering;

public enum BlockerMode
{
    Off,
    Domains,
    Full,
}

public enum RequestKind
{
    Other,
    Document,
    Subdocument,
    Script,
    Image,
    Stylesheet,
    Font,
    Media,
    Xhr,
    Ping,
    Websocket,
}

/// <summary>
/// Managed-эталон для unit-тестов и сверки семантики (в приложении не используется:
/// живой движок — NativeFilterEngine/adblock-rust). Понимает якоря ||domain^, маски,
/// регулярки, исключения @@, опции ($third-party, $script, $domain=...), hosts-листы
/// и косметические правила (##селектор, domain##селектор, domain#@#селектор, ~domain##...).
/// Контракт потокобезопасности: счётчики и LastMatch не синхронизированы, вызывать из одного потока.
/// PSL в managed-ветке не реализован (оставлено Rust-движку).
/// </summary>
public sealed class AdBlocker
{
    private sealed class Rule
    {
        public string? Host;
        public string? Path;
        public string? Token;
        public Regex? Pattern;
        public string? Literal;
        public bool Exception;
        public bool ThirdPartyOnly;
        public bool FirstPartyOnly;
        public RequestKind? Kind;
        public bool DocumentAllowed;
        public string Source = "";
        public string[] Domains = Array.Empty<string>();
        public string[] NotDomains = Array.Empty<string>();
    }

    private readonly Dictionary<string, List<Rule>> _hostRules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Rule>> _tokenRules = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Rule> _genericRules = new();
    private readonly Dictionary<string, List<string>> _cosmetic = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _cosmeticExceptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _genericCosmetic = new();

    private readonly object _sync = new();
    private string _currentLine = "";

    public int BlockRuleCount { get; private set; }
    public int ExceptionCount { get; private set; }
    public int CosmeticCount { get; private set; }
    public int SkippedCount { get; private set; }
    public string LastMatch { get; private set; } = "";
    public int BlockedRequests { get; private set; }
    public long RequestsChecked { get; private set; }
    public long RequestsBlocked { get; private set; }
    public long MatchTicks { get; private set; }
    public int GenericRuleCount { get { lock (_sync) return _genericRules.Count; } }

    public void ResetCounters() => BlockedRequests = 0;

    public void LoadFromDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*.txt").OrderBy(f => f))
        {
            try
            {
                LoadFromText(File.ReadAllText(file));
            }
            catch (Exception ex)
            {
                Skip(1);
                _ = ex.Message;
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _hostRules.Clear();
            _tokenRules.Clear();
            _genericRules.Clear();
            _cosmetic.Clear();
            _cosmeticExceptions.Clear();
            _genericCosmetic.Clear();
            BlockRuleCount = 0;
            ExceptionCount = 0;
            CosmeticCount = 0;
            SkippedCount = 0;
        }
    }

    public void LoadFromText(string text)
    {
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim().Trim('\r');
            if (line.Length == 0) continue;
            if (line[0] == '!' || line.StartsWith("[Adblock")) continue;
            if (line.StartsWith("# ") || line.StartsWith("#\t")) continue;

            try
            {
                ParseLine(line);
            }
            catch
            {
                Skip(1);
            }
        }
    }

    private void Skip(int count) => SkippedCount += count;

    private void ParseLine(string line)
    {
        _currentLine = line;
        // косметика: ##селектор, domain##селектор, domain#@#селектор
        var cosmeticIndex = line.IndexOf("##", StringComparison.Ordinal);
        var exceptionIndex = line.IndexOf("#@#", StringComparison.Ordinal);
        if (cosmeticIndex >= 0 || exceptionIndex >= 0)
        {
            var isException = exceptionIndex >= 0 && (cosmeticIndex < 0 || exceptionIndex < cosmeticIndex);
            var index = isException ? exceptionIndex : cosmeticIndex;
            var markerLength = isException ? 3 : 2;
            var domainsPart = line[..index];
            var selector = line[(index + markerLength)..].Trim();

            if (selector.Length == 0 || selector.StartsWith("+js", StringComparison.Ordinal) ||
                selector.StartsWith("^", StringComparison.Ordinal) || selector.Contains("{", StringComparison.Ordinal))
            {
                Skip(1);
                return;
            }

            if (domainsPart.Length == 0)
            {
                lock (_sync)
                {
                    if (!isException && !_genericCosmetic.Contains(selector))
                    {
                        _genericCosmetic.Add(selector);
                        CosmeticCount++;
                    }
                }
                return;
            }

            var positives = new List<string>();
            var negatives = new List<string>();
            foreach (var rawDomain in domainsPart.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var domainToken = rawDomain.Trim();
                if (domainToken.Length == 0) continue;
                var negated = domainToken.StartsWith('~');
                var clean = (negated ? domainToken[1..] : domainToken).Trim().ToLowerInvariant();
                if (clean.Length == 0) continue;
                if (negated) negatives.Add(clean); else positives.Add(clean);
            }
            if (positives.Count == 0 && negatives.Count == 0) return;

            // ~example.com##.ad — общее правило, исключённое для example.com (и поддоменов)
            if (!isException && positives.Count == 0)
            {
                lock (_sync)
                {
                    if (!_genericCosmetic.Contains(selector))
                    {
                        _genericCosmetic.Add(selector);
                        CosmeticCount++;
                    }
                    foreach (var neg in negatives)
                    {
                        if (!_cosmeticExceptions.TryGetValue(neg, out var excludedList))
                            _cosmeticExceptions[neg] = excludedList = new List<string>();
                        if (!excludedList.Contains(selector)) excludedList.Add(selector);
                    }
                }
                return;
            }

            var target = isException ? _cosmeticExceptions : _cosmetic;
            foreach (var clean in positives)
            {
                lock (_sync)
                {
                    if (!target.TryGetValue(clean, out var list))
                        target[clean] = list = new List<string>();
                    if (!isException && !list.Contains(selector)) CosmeticCount++;
                    if (!list.Contains(selector)) list.Add(selector);
                }
            }
            if (!isException)
            {
                lock (_sync)
                {
                    foreach (var neg in negatives)
                    {
                        if (!_cosmeticExceptions.TryGetValue(neg, out var excludedList))
                            _cosmeticExceptions[neg] = excludedList = new List<string>();
                        if (!excludedList.Contains(selector)) excludedList.Add(selector);
                    }
                }
            }
            return;
        }

        var ruleText = line;
        var exception = ruleText.StartsWith("@@", StringComparison.Ordinal);
        if (exception) ruleText = ruleText[2..];

        // опции после $: у регулярки /.../$опции закрывающая косая черта идёт до $,
        // у обычного правила опции начинаются с последнего $
        var options = "";
        if (ruleText.StartsWith('/'))
        {
            var close = ruleText.LastIndexOf('/');
            if (close > 0 && close + 1 < ruleText.Length && ruleText[close + 1] == '$')
            {
                options = ruleText[(close + 2)..];
                ruleText = ruleText[..(close + 1)];
            }
        }
        else
        {
            var dollar = ruleText.LastIndexOf('$');
            if (dollar > 0)
            {
                options = ruleText[(dollar + 1)..];
                ruleText = ruleText[..dollar];
            }
        }

        if (ruleText.Length == 0) { Skip(1); return; }

        var rule = new Rule { Exception = exception, Source = _currentLine.Length > 160 ? _currentLine[..160] : _currentLine };

        // hosts-формат: 0.0.0.0 example.com
        var parts = ruleText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && (parts[0] is "0.0.0.0" or "127.0.0.1" or "::1" or "::"))
        {
            rule.Host = NormalizeHost(parts[1]);
            if (rule.Host is null) { Skip(1); return; }
            AddHostRule(rule);
            return;
        }

        // регулярка /.../
        if (ruleText.Length > 2 && ruleText[0] == '/' && ruleText[^1] == '/')
        {
            try
            {
                        rule.Pattern = new Regex(ruleText[1..^1], RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(10));
                rule.Literal = LongestLiteral(ruleText[1..^1]);
            }
            catch
            {
                Skip(1);
                return;
            }
            if (!ApplyOptions(rule, options)) { Skip(1); return; }
            AddGeneric(rule, options);
            return;
        }

        var pattern = ruleText;

        // ||domain^
        if (pattern.StartsWith("||", StringComparison.Ordinal))
        {
            var body = pattern[2..];
            var end = body.IndexOfAny(new[] { '^', '/', '*', '?' });
            var host = NormalizeHost(end >= 0 ? body[..end] : body);
            if (host is null) { Skip(1); return; }

            rule.Host = host;
            var rest = end >= 0 ? body[end..] : "";
            rest = rest.TrimStart('^');
            if (rest.Length > 0)
            {
                if (rest.Contains('*') || rest.Contains('^'))
                {
                    var regexBody = "^https?://([a-z0-9-]+\\.)*" + Regex.Escape(host) + Regex.Escape(rest).Replace("\\^", "[^a-z0-9._%-]").Replace("\\*", ".*");
                    try
                    {
                        rule.Pattern = new Regex(regexBody, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(10));
                        rule.Literal = LongestLiteral(rest);
                    }
                    catch
                    {
                        Skip(1);
                        return;
                    }
                }
                else
                {
                    rule.Path = rest.ToLowerInvariant();
                }
            }

            if (!ApplyOptions(rule, options)) { Skip(1); return; }
            if (!AddHostRule(rule)) Skip(1);
            return;
        }

        // однодоменный якорь вида |http://...
        if (pattern.StartsWith('|'))
        {
            var body = pattern.TrimStart('|');
            if (Uri.TryCreate(body, UriKind.Absolute, out var uri))
            {
                rule.Host = uri.Host.ToLowerInvariant();
                rule.Path = uri.PathAndQuery.ToLowerInvariant();
                if (!ApplyOptions(rule, options)) { Skip(1); return; }
                if (!AddHostRule(rule)) Skip(1);
                return;
            }
            pattern = body;
        }

        // просто домен: "an.yandex.ru" или "an.yandex.ru^"
        var hostOnly = pattern.TrimEnd('^');
        if (IsHostLike(hostOnly))
        {
            rule.Host = NormalizeHost(hostOnly);
            if (rule.Host is null) { Skip(1); return; }
            if (!ApplyOptions(rule, options)) { Skip(1); return; }
            if (!AddHostRule(rule)) Skip(1);
            return;
        }

        // обычное правило: токен или путь
        var cleaned = pattern.TrimEnd('^');
        if (cleaned.Length < 4) { Skip(1); return; }

        var token = ExtractToken(cleaned);
        if (token is null) { Skip(1); return; }

        rule.Token = token;
        rule.Path = cleaned.Contains('/') ? cleaned.ToLowerInvariant() : null;
        if (!ApplyOptions(rule, options)) { Skip(1); return; }
        AddGeneric(rule, options);
    }

    private static bool IsHostLike(string text)
    {
        if (text.Length < 4 || !text.Contains('.')) return false;
        if (!char.IsLetterOrDigit(text[0])) return false;
        foreach (var ch in text)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not ('.' or '-' or '_')) return false;
        }
        return !text.EndsWith('.');
    }
    private static string? LongestLiteral(string pattern)
    {
        var best = "";
        var current = new System.Text.StringBuilder();

        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (ch is '\\' or '[' or ']' or '(' or ')' or '?' or '+' or '*' or '|' or '{' or '}' or '^' or '$' or '.')
            {
                if (current.Length > best.Length) best = current.ToString();
                current.Clear();
                if (ch == '\\') i++;
                continue;
            }

            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
                current.Append(char.ToLowerInvariant(ch));
            else
            {
                if (current.Length > best.Length) best = current.ToString();
                current.Clear();
            }
        }

        if (current.Length > best.Length) best = current.ToString();
        return best.Length >= 4 ? best : null;
    }
    private static string? ExtractToken(string pattern)
    {
        var best = "";
        var current = new StringBuilder();
        foreach (var ch in pattern)
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')
            {
                current.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                if (current.Length > best.Length) best = current.ToString();
                current.Clear();
            }
        }
        if (current.Length > best.Length) best = current.ToString();
        return best.Length >= 4 ? best : null;
    }

    private static string? NormalizeHost(string raw)
    {
        var host = raw.Trim().TrimEnd('.').TrimStart('|').TrimEnd('^').ToLowerInvariant();
        if (host.Length < 4 || !host.Contains('.')) return null;
        if (host.Any(c => char.IsWhiteSpace(c))) return null;
        if (!host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_')) return null;
        return host;
    }

    private bool ApplyOptions(Rule rule, string options)
    {
        if (string.IsNullOrWhiteSpace(options)) return true;

        foreach (var raw in options.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var option = raw.Trim();
            var negated = option.StartsWith('~');
            if (negated) option = option[1..];

            switch (option.ToLowerInvariant())
            {
                case "third-party":
                case "3p":
                    if (negated) rule.FirstPartyOnly = true; else rule.ThirdPartyOnly = true;
                    break;
                case "first-party":
                case "1p":
                    if (negated) rule.ThirdPartyOnly = true; else rule.FirstPartyOnly = true;
                    break;
                case "script": rule.Kind = RequestKind.Script; break;
                case "image": rule.Kind = RequestKind.Image; break;
                case "stylesheet": rule.Kind = RequestKind.Stylesheet; break;
                case "font": rule.Kind = RequestKind.Font; break;
                case "media": rule.Kind = RequestKind.Media; break;
                case "xmlhttprequest": rule.Kind = RequestKind.Xhr; break;
                case "subdocument": rule.Kind = RequestKind.Subdocument; break;
                case "document":
                    rule.Kind = null;
                    rule.DocumentAllowed = true;
                    break;
                case "websocket": rule.Kind = RequestKind.Websocket; break;
                case "ping": rule.Kind = RequestKind.Ping; break;
                case "popup":
                    return false;
                case "important":
                case "all":
                    rule.DocumentAllowed = true;
                    break;
                case "elemhide":
                case "generichide":
                case "genericblock":
                case "match-case":
                    break;
                default:
                    if (option.StartsWith("domain=", StringComparison.OrdinalIgnoreCase))
                    {
                        var value = option[7..];
                        var include = new List<string>();
                        var exclude = new List<string>();
                        foreach (var domain in value.Split('|', StringSplitOptions.RemoveEmptyEntries))
                        {
                            var clean = domain.Trim().TrimStart('~');
                            if (clean.Length == 0) continue;
                            if (domain.TrimStart().StartsWith('~')) exclude.Add(clean);
                            else include.Add(clean);
                        }
                        rule.Domains = include.ToArray();
                        rule.NotDomains = exclude.ToArray();
                    }
                    else
                    {
                        // Незнакомая опция меняет смысл правила ($popup, from=, to=, redirect=,
                        // removeparam, csp, header= и т.п.). Такое правило не применяем:
                        // лучше пропустить, чем заблокировать лишнее.
                        return false;
                    }
                    break;
            }
        }

        return true;
    }

    private bool AddHostRule(Rule rule)
    {
        if (rule.Host is null) return false;
        lock (_sync)
        {
            if (!_hostRules.TryGetValue(rule.Host, out var list))
                _hostRules[rule.Host] = list = new List<Rule>();
            list.Add(rule);
            if (rule.Exception) ExceptionCount++; else BlockRuleCount++;
        }
        return true;
    }

    private void AddGeneric(Rule rule, string options)
    {
        lock (_sync)
        {
            if (rule.Token is not null)
            {
                if (!_tokenRules.TryGetValue(rule.Token, out var list))
                    _tokenRules[rule.Token] = list = new List<Rule>();
                list.Add(rule);
            }
            else
            {
                _genericRules.Add(rule);
            }

            if (rule.Exception) ExceptionCount++; else BlockRuleCount++;
        }
    }

    // ---------- сопоставление ----------

    public bool IsBlocked(Uri uri, string? documentHost, RequestKind kind, bool hostRulesOnly = false)
    {
        if (uri.Scheme is not ("http" or "https")) return false;

        var started = Environment.TickCount64;
        RequestsChecked++;
        try
        {
            return IsBlockedCore(uri, documentHost, kind, hostRulesOnly);
        }
        finally
        {
            MatchTicks += Environment.TickCount64 - started;
        }
    }

    private bool IsBlockedCore(Uri uri, string? documentHost, RequestKind kind, bool hostRulesOnly)
    {

        var host = uri.Host.ToLowerInvariant();
        var pathAndQuery = uri.PathAndQuery.ToLowerInvariant();
        var full = uri.AbsoluteUri.ToLowerInvariant();
        var thirdParty = IsThirdParty(host, documentHost);

        var exception = false;
        var blocked = false;

        var candidate = host;
        while (true)
        {
            if (_hostRules.TryGetValue(candidate, out var rules))
            {
                foreach (var rule in rules)
                {
                    if (!Matches(rule, host, pathAndQuery, full, thirdParty, kind, documentHost)) continue;
                    if (rule.Exception) exception = true;
                    else { blocked = true; LastMatch = rule.Source; }
                    if (exception) return false;
                }
            }

            var dot = candidate.IndexOf('.');
            if (dot < 0) break;
            candidate = candidate[(dot + 1)..];
            if (!candidate.Contains('.')) break;
        }

        if (!hostRulesOnly)
        {
        foreach (var tokenRule in TokenCandidates(host + pathAndQuery))
        {
            if (!Matches(tokenRule, host, pathAndQuery, full, thirdParty, kind, documentHost)) continue;
            if (tokenRule.Exception) return false;
            blocked = true;
            LastMatch = tokenRule.Source;
        }

        foreach (var rule in _genericRules)
        {
            if (!Matches(rule, host, pathAndQuery, full, thirdParty, kind, documentHost)) continue;
            if (rule.Exception) return false;
            blocked = true;
            LastMatch = rule.Source;
        }
        }

        if (blocked)
        {
            BlockedRequests++;
            RequestsBlocked++;
        }

        return blocked;
    }

    private IEnumerable<Rule> TokenCandidates(string hostAndPath)
    {
        // вместо перебора всех токенов берём токены из самого URL и смотрим их корзины
        var seen = new HashSet<Rule>();
        var start = -1;

        for (var i = 0; i <= hostAndPath.Length; i++)
        {
            var isTokenChar = i < hostAndPath.Length &&
                              (char.IsLetterOrDigit(hostAndPath[i]) || hostAndPath[i] is '-' or '_');

            if (isTokenChar && start < 0) start = i;
            if (isTokenChar || start < 0) continue;

            var length = i - start;
            if (length >= 4 && _tokenRules.TryGetValue(hostAndPath.Substring(start, length), out var rules))
            {
                foreach (var rule in rules)
                {
                    if (seen.Add(rule)) yield return rule;
                }
            }

            start = -1;
        }
    }

    private static bool Matches(Rule rule, string host, string pathAndQuery, string full, bool thirdParty,
        RequestKind kind, string? documentHost)
    {
        if (kind == RequestKind.Document && !rule.DocumentAllowed) return false;
        if (rule.Kind is not null && rule.Kind != kind) return false;
        if (rule.ThirdPartyOnly && !thirdParty) return false;
        if (rule.FirstPartyOnly && thirdParty) return false;

        if (rule.Domains.Length > 0 || rule.NotDomains.Length > 0)
        {
            var site = (documentHost ?? host).ToLowerInvariant();
            if (rule.Domains.Length > 0 && !rule.Domains.Any(d => MatchesDomain(site, d))) return false;
            if (rule.NotDomains.Length > 0 && rule.NotDomains.Any(d => MatchesDomain(site, d))) return false;
        }

        if (rule.Pattern is not null)
        {
            if (rule.Literal is not null && !full.Contains(rule.Literal, StringComparison.Ordinal)) return false;
            try
            {
                return rule.Pattern.IsMatch(full);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
        if (rule.Host is not null && !MatchesDomain(host, rule.Host)) return false;
        if (rule.Path is not null && !pathAndQuery.Contains(rule.Path, StringComparison.Ordinal)) return false;
        if (rule.Token is not null && !(host + pathAndQuery).Contains(rule.Token, StringComparison.Ordinal)) return false;
        return true;
    }

    private static bool MatchesDomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static bool IsThirdParty(string host, string? documentHost)
    {
        if (string.IsNullOrWhiteSpace(documentHost)) return false;
        return !MatchesDomain(host, documentHost) && !MatchesDomain(documentHost, host);
    }

    // ---------- косметика ----------

    public string CosmeticCss(string? host, int maxGeneric = 600, int maxTotal = 4000)
    {
        var selectors = new List<string>();
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(host))
        {
            var candidate = host.ToLowerInvariant();
            while (true)
            {
                if (_cosmetic.TryGetValue(candidate, out var list)) selectors.AddRange(list);
                if (_cosmeticExceptions.TryGetValue(candidate, out var excludedList))
                    foreach (var selector in excludedList) excluded.Add(selector);

                var dot = candidate.IndexOf('.');
                if (dot < 0) break;
                candidate = candidate[(dot + 1)..];
                if (!candidate.Contains('.')) break;
            }
        }

        var seen = new HashSet<string>(selectors, StringComparer.Ordinal);
        foreach (var selector in _genericCosmetic)
        {
            if (seen.Count >= maxTotal) break;
            if (!seen.Add(selector)) continue;
            selectors.Add(selector);
            if (--maxGeneric <= 0) break;
        }

        var unique = selectors.Where(s => !excluded.Contains(s)).Distinct().Take(maxTotal).ToArray();
        if (unique.Length == 0) return "";
        return string.Join(",", unique) + "{display:none!important}";
    }
}
