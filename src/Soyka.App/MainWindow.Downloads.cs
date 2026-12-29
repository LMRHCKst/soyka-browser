using System.IO;
using System.Windows;
using Soyka.Models;

namespace Soyka;

public partial class MainWindow
{
    // ================= загрузки =================

    private void Downloads_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Downloads);

    private void SideDownloads_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Downloads);

    private void FillDownloadsPanel()
    {
        foreach (var download in _store.Downloads())
        {
            var parts = new List<string>();
            parts.Add(download.Total > 0
                ? $"{HumanSize(download.Received)} из {HumanSize(download.Total)}"
                : HumanSize(download.Received));
            if (download.State is "InProgress" or "active" && _ws.IsDownloadActive(download.Id))
            {
                var speed = _ws.DownloadSpeedBps(download.Id);
                if (speed > 0) parts.Add(HumanSize((long)speed) + "/с");
            }
            parts.Add(TranslateState(download.State));
            if (!string.IsNullOrWhiteSpace(download.Sha256))
                parts.Add("SHA-256 " + (download.Sha256.Length > 12 ? download.Sha256[..12] + "…" : download.Sha256));
            _panelItems.Add(new PanelItem(
                Path.GetFileName(download.Path) is { Length: > 0 } name ? name : download.Url,
                string.Join(" · ", parts), download.Path, "\uE896", download.Id, download.State));
        }
    }

    private static string HumanSize(long bytes)
    {
        if (bytes <= 0) return "0 КБ";
        string[] units = { "Б", "КБ", "МБ", "ГБ" };
        var value = (double)bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return $"{value:0.#} {units[index]}";
    }

    private static string TranslateState(string state) => state switch
    {
        "InProgress" => "качается",
        "active" => "качается",
        "Paused" => "пауза",
        "Completed" => "готово",
        "Interrupted" => "прервано",
        "Cancelled" => "отменено",
        "Incomplete" => "неполный файл",
        _ => state,
    };
}
