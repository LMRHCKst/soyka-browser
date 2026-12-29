using System.Text.RegularExpressions;
using Soyka.Browser;
using Soyka.Services;
using System.Windows;

namespace Soyka;

public partial class MainWindow
{
    // ---------- режим чтения ----------

    private async void OpenReader()
    {
        var tab = _ws.Active;
        if (tab?.Core is null) return;

        try
        {
            UpdateStatus("Готовлю режим чтения…");
            var result = await ReaderService.ExtractAsync(tab.Core);
            if (!result.Ok)
            {
                UpdateStatus("Режим чтения: " + result.Reason);
                return;
            }

            await _ws.OpenReaderAsync(result.Title, result.Html, result.Source);
            UpdateStatus("Режим чтения открыт");
        }
        catch (Exception ex)
        {
            UpdateStatus("Режим чтения: " + ex.Message);
        }
    }

    private async Task OpenReadingItemAsync(long id)
    {
        var saved = _store.ReadingItem(id);
        if (saved is null)
        {
            UpdateStatus("Сохранённая статья не найдена");
            return;
        }
        if (!Workspace.IsSafeRemoteNavigationUrl(saved.Url))
        {
            UpdateStatus("У сохранённой статьи недопустимый адрес");
            return;
        }

        await _ws.OpenReaderAsync(saved.Title, saved.Html, saved.Url);
        UpdateStatus("Статья открыта из чтения");
    }

    private async Task SaveCurrentToReadingAsync()
    {
        var tab = _ws.Active;
        if (tab?.Core is null)
        {
            UpdateStatus("Нет активной страницы");
            return;
        }
        if (tab.Url.StartsWith(Workspace.ReaderUrl, StringComparison.OrdinalIgnoreCase))
        {
            UpdateStatus("Откройте исходную статью, чтобы сохранить её в чтение");
            return;
        }

        try
        {
            UpdateStatus("Сохраняю статью в чтение…");
            var result = await ReaderService.ExtractAsync(tab.Core);
            if (!result.Ok)
            {
                UpdateStatus("Не удалось сохранить в чтение: " + result.Reason);
                return;
            }
            if (!Workspace.IsSafeRemoteNavigationUrl(result.Source))
            {
                UpdateStatus("Не удалось сохранить: недопустимый адрес статьи");
                return;
            }

            _store.SaveReadingItem(result.Source, result.Title, result.Html, MakeExcerpt(result.Html));
            UpdateStatus("Статья сохранена в чтение");
            if (_panel == PanelKind.Reading) FillPanel(PanelKind.Reading);
        }
        catch (Exception ex)
        {
            UpdateStatus("Не удалось сохранить в чтение: " + ex.Message);
        }
    }

    private static string MakeExcerpt(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var text = Regex.Replace(html, "<[^>]+>", " ", RegexOptions.Singleline);
        text = System.Net.WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 220 ? text[..220] + "…" : text;
    }
}
