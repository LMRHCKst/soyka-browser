using System.Windows;
using System.Windows.Controls;
using Soyka.Core.Data;
using Soyka.Core.Tabs;
using Soyka.Models;
using Soyka.Tabs;

namespace Soyka;

public partial class MainWindow
{
    // ================= панели =================

    private void SideClose_Click(object sender, RoutedEventArgs e) => HidePanel();

    private void SideBookmarks_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Bookmarks);

    private void SideHistory_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.History);

    private void SideNotes_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Notes);

    private void SideTabs_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Tabs);

    private void SideReading_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Reading);

    private void SideAi_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelKind.Ai);

    private void SideAddNote_Click(object sender, RoutedEventArgs e)
    {
        var tab = _ws.Active;
        var url = tab?.Url?.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true ? tab.Url : "";
        var pageTitle = tab?.Title ?? "";
        var dialog = new NoteEditWindow(url, pageTitle) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var title = string.IsNullOrWhiteSpace(dialog.NoteTitle)
            ? (string.IsNullOrWhiteSpace(pageTitle) ? url : pageTitle)
            : dialog.NoteTitle;
        _store.AddNote(url, title, dialog.NoteBody);
        UpdateStatus("Заметка сохранена");
        ShowPanel(PanelKind.Notes);
    }

    private void ShowPanel(PanelKind kind)
    {
        var switching = _panel != kind;
        _panel = kind;
        SidePanel.Visibility = Visibility.Visible;
        SideTitle.Text = kind switch
        {
            PanelKind.Bookmarks => "Закладки",
            PanelKind.History => "История",
            PanelKind.Downloads => "Загрузки",
            PanelKind.Notes => "Заметки",
            PanelKind.Reading => "Чтение",
            PanelKind.Ai => "Локальный ИИ",
            PanelKind.Tabs => "Вкладки и стаи",
            PanelKind.Blocked => "Заблокировано на странице",
            _ => "Панель",
        };
        if (switching && SideSearchBox.Text.Length > 0)
        {
            _suppressSideSearch = true;
            SideSearchBox.Text = "";
            _suppressSideSearch = false;
        }
        SideSearchHint.Visibility = SideSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (kind == PanelKind.Ai)
        {
            SideSearchRow.Visibility = Visibility.Collapsed;
            SideActionsRow.Visibility = Visibility.Collapsed;
            SideList.Visibility = Visibility.Collapsed;
            AiView.Visibility = Visibility.Visible;
            if (_aiMessages.Count == 0)
            {
                AppendAiMessage(new AiChatMessage(false,
                    "Привет! Я локальный ИИ Сойки. Отвечаю локально на видеокарте; модель можно выбрать сверху."));
            }
            RefreshAiModels();
            _ = EnsureAiReadyAsync();
            return;
        }
        SideSearchRow.Visibility = Visibility.Visible;
        SideList.Visibility = Visibility.Visible;
        AiView.Visibility = Visibility.Collapsed;
        SideActionsRow.Visibility = kind is PanelKind.History or PanelKind.Downloads or PanelKind.Bookmarks
            or PanelKind.Tabs or PanelKind.Reading
            ? Visibility.Visible
            : Visibility.Collapsed;
        SideActionButton.Content = kind switch
        {
            PanelKind.History => "Очистить историю",
            PanelKind.Downloads => "Очистить список",
            PanelKind.Bookmarks => "Импорт из HTML…",
            PanelKind.Tabs => "Усыпить фоновые",
            PanelKind.Reading => "Очистить чтение",
            _ => "",
        };
        FillPanel(kind);
    }

    private void SideActionButton_Click(object sender, RoutedEventArgs e)
    {
        switch (_panel)
        {
            case PanelKind.Bookmarks:
                ImportBookmarks();
                break;
            case PanelKind.History:
                if (MessageBox.Show("Удалить всю историю?", "Сойка", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
                _store.ClearHistory();
                FillPanel(PanelKind.History);
                UpdateStatus("История очищена");
                break;
            case PanelKind.Downloads:
                if (MessageBox.Show(
                        "Очистить список загрузок? Скачанные файлы на диске останутся.",
                        "Сойка", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
                _store.ClearDownloads();
                FillPanel(PanelKind.Downloads);
                UpdateStatus("Список загрузок очищен");
                break;
            case PanelKind.Tabs:
                SleepBackgroundTabs();
                break;
            case PanelKind.Reading:
                if (MessageBox.Show("Очистить библиотеку чтения? Сохранённые статьи будут удалены.",
                        "Сойка", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
                _store.ClearReadingItems();
                FillPanel(PanelKind.Reading);
                UpdateStatus("Библиотека чтения очищена");
                break;
        }
    }

    private void ToggleTabMuted(TabModel tab)
    {
        _ws.ToggleMuted(tab);
        UpdateChrome();
        if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
    }

    private void SleepBackgroundTabs()
    {
        var slept = 0;
        foreach (var tab in _ws.Tabs.ToList())
        {
            if (tab.IsSleeping || tab.IsPinned || tab.IsActive) continue;
            if (tab.IsAudible && !tab.IsMuted) continue;
            _ws.Sleep(tab);
            if (tab.IsSleeping) slept++;
        }

        UpdateChrome();
        if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
        UpdateStatus(slept > 0
            ? $"Усыплено фоновых вкладок: {slept}"
            : "Нечего усыплять: фоновые вкладки уже спят, закреплены или играют звук");
    }

    private void GroupTabsByDomain()
    {
        var groups = _ws.Tabs
            .Select(tab => (
                Tab: tab,
                Host: SmartGrouping.NormalizeHost(
                    string.IsNullOrWhiteSpace(tab.Url) && tab.IsSleeping ? tab.SleepingUrl : tab.Url)))
            .Where(x => x.Host.Length > 0)
            .GroupBy(x => x.Host, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= 2)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (groups.Count == 0)
        {
            UpdateStatus("Нет доменов с двумя и более вкладками для стай");
            return;
        }

        var tabsCount = 0;
        foreach (var group in groups)
        {
            var color = SmartGrouping.ColorForHost(group.Key, TabModel.GroupColorPalette);
            foreach (var item in group)
            {
                item.Tab.GroupColor = color;
                tabsCount++;
            }
        }

        UpdateChrome();
        if (_panel == PanelKind.Tabs) FillPanel(PanelKind.Tabs);
        UpdateStatus($"Собрано по доменам: стай {groups.Count}, вкладок {tabsCount}");
    }

    private void SideSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SideSearchHint is not null)
            SideSearchHint.Visibility = string.IsNullOrEmpty(SideSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_suppressSideSearch || _panel == PanelKind.None || _panel == PanelKind.Ai) return;
        FillPanel(_panel);
    }

    private void HidePanel()
    {
        _panel = PanelKind.None;
        SidePanel.Visibility = Visibility.Collapsed;
        _panelItems.Clear();
    }

    private void FillPanel(PanelKind kind)
    {
        _panelItems.Clear();

        switch (kind)
        {
            case PanelKind.Bookmarks:
                foreach (var bookmark in _store.Bookmarks())
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(bookmark.Title) ? bookmark.Url : bookmark.Title,
                        ShortUrl(bookmark.Url), bookmark.Url, "\uE734", bookmark.Id));
                break;

            case PanelKind.History:
                foreach (var entry in _store.History("", 200))
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(entry.Title) ? entry.Url : entry.Title,
                        Store.FormatTime(entry.VisitedAt) + " · " + ShortUrl(entry.Url),
                        entry.Url, "\uE81C"));
                break;

            case PanelKind.Notes:
                foreach (var note in _store.Notes())
                {
                    var excerpt = note.Body.Replace("\r", " ").Replace("\n", " ").Trim();
                    if (excerpt.Length > 64) excerpt = excerpt[..64] + "…";
                    var subtitle = string.IsNullOrWhiteSpace(note.Url)
                        ? excerpt
                        : (excerpt.Length > 0 ? excerpt + " · " : "") + ShortUrl(note.Url);
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(note.Title) ? "Без названия" : note.Title,
                        subtitle, note.Url, "\uE8A5", note.Id, "note"));
                }
                break;

            case PanelKind.Reading:
                foreach (var saved in _store.ReadingItems())
                {
                    var readingTitle = string.IsNullOrWhiteSpace(saved.Title) ? ShortUrl(saved.Url) : saved.Title;
                    var readingExcerpt = saved.Excerpt.Length > 70 ? saved.Excerpt[..70] + "…" : saved.Excerpt;
                    var readingSubtitle = Store.FormatTime(saved.CreatedAt)
                                          + (readingExcerpt.Length > 0 ? " · " + readingExcerpt : "");
                    _panelItems.Add(new PanelItem(readingTitle, readingSubtitle, saved.Url, "\uE7BC", saved.Id, "reading"));
                }
                break;

            case PanelKind.Tabs:
                var groups = _ws.Tabs
                    .Where(t => t.HasGroup)
                    .GroupBy(t => t.GroupColor, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => Array.FindIndex(TabModel.GroupColorPalette,
                        c => string.Equals(c, g.Key, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                foreach (var group in groups)
                {
                    var groupTabs = group.ToList();
                    _panelItems.Add(new PanelItem(
                        $"Стая «{GroupName(group.Key)}» · {groupTabs.Count} {TabWord(groupTabs.Count)}",
                        "Двойной клик — к первой вкладке; правой — усыпить, снять или закрыть",
                        "", "\uE735", 0, "group:" + group.Key));
                }

                foreach (var tab in _ws.Tabs)
                {
                    var parts = new List<string>();
                    if (tab.IsActive) parts.Add("активная");
                    if (tab.IsPinned) parts.Add("закреплена");
                    if (tab.IsSleeping) parts.Add("спит");
                    if (tab.IsMuted) parts.Add("без звука");
                    else if (tab.IsAudible) parts.Add("играет звук");
                    if (tab.HasGroup) parts.Add("стая: " + GroupName(tab.GroupColor));
                    var tabUrlPart = ShortUrl(tab.Url);
                    if (!string.IsNullOrWhiteSpace(tabUrlPart)) parts.Add(tabUrlPart);
                    _panelItems.Add(new PanelItem(
                        string.IsNullOrWhiteSpace(tab.Title) ? ShortUrl(tab.Url) : tab.Title,
                        string.Join(" · ", parts), tab.Url, "\uE7C4", 0, "tab:" + tab.Id));
                }
                break;

            case PanelKind.Blocked:
                var activeTab = _ws.Active;
                if (activeTab is not null)
                {
                    foreach (var entry in activeTab.BlockedLog)
                    {
                        var rule = entry.Rule ?? "";
                        if (rule.Length > 80) rule = rule[..80] + "…";
                        _panelItems.Add(new PanelItem(
                            ShortUrl(entry.Url),
                            rule.Length > 0 ? entry.Kind + " · " + rule : entry.Kind,
                            entry.Url, "\uE8D8"));
                    }
                }
                break;

            case PanelKind.Downloads:
                FillDownloadsPanel();
                break;
        }

        var query = (SideSearchBox?.Text ?? "").Trim();
        if (query.Length > 0)
        {
            for (var i = _panelItems.Count - 1; i >= 0; i--)
            {
                var item = _panelItems[i];
                var matches = item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || item.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || item.Url.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!matches) _panelItems.RemoveAt(i);
            }
        }

        var visibleCount = _panelItems.Count;
        if (_panelItems.Count == 0)
        {
            _panelItems.Add(new PanelItem("Пусто", "Пока ничего нет", "", "\uE946"));
        }

        if (SideCountText is not null)
        {
            var count = _panel == PanelKind.Tabs
                ? _panelItems.Count(i => i.State.StartsWith("tab:", StringComparison.Ordinal))
                : visibleCount;
            var word = _panel == PanelKind.Tabs ? TabWord(count)
                : _panel == PanelKind.Reading ? ArticleWord(count)
                : RecordWord(count);
            SideCountText.Text = count == 0 ? "Пусто" : $"{count} {word}";
        }
    }
}
