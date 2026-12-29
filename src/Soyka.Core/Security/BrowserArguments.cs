namespace Soyka.Core.Security;

/// <summary>
/// Аргументы командной строки Chromium для AdditionalBrowserArguments в WebView2.
/// Чистые функции без зависимостей от UI/SQLite — покрыты тестами.
/// </summary>
public static class BrowserArguments
{
    /// <summary>Отключает авто-затемнение страниц (WebContentsForceDark). Нужен всегда.</summary>
    public const string DisableForceDark = "--disable-features=WebContentsForceDark";

    /// <summary>
    /// Флаг Chromium, включающий ограничение сторонних cookie (тот же, что
    /// chrome://flags/#test-third-party-cookie-phaseout). Официально документирован
    /// Chromium для симуляции phase-out: "In Chrome 121 and higher ... run Chrome
    /// from the command line with the flag --test-third-party-cookie-phaseout".
    /// В Chromium на момент 2026 года это по-прежнему тестовый, а не продуктовый
    /// флаг (Google отказался от тотального phase-out в Chrome), но он реально
    /// переводит net-стек в режим блокировки сторонних cookie.
    /// </summary>
    public const string BlockThirdPartyCookies = "--test-third-party-cookie-phaseout";

    /// <summary>
    /// Собирает строку AdditionalBrowserArguments. При выключенной блокировке —
    /// только базовый флаг; при включённой добавляет флаг блокировки сторонних
    /// cookie. Дубликатов не бывает: строка собирается из констант один раз.
    /// </summary>
    public static string Build(bool blockThirdPartyCookies) =>
        blockThirdPartyCookies
            ? DisableForceDark + " " + BlockThirdPartyCookies
            : DisableForceDark;
}
