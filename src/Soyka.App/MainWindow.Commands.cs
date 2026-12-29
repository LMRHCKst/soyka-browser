using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Soyka.Models;

namespace Soyka;

public partial class MainWindow
{
    // ================= палитра команд =================

    private void BuildCommands()
    {
        _commands.Add(new CommandEntry("new-tab", "Новая вкладка", "Ctrl+T", "\uE710", () => _ = _ws.NewTabAsync()));
        _commands.Add(new CommandEntry("tab-search", "Поиск по вкладкам", "Ctrl+Shift+A", "\uE721", () => ShowPalette("", tabsOnly: true)));
        _commands.Add(new CommandEntry("close-tab", "Закрыть вкладку", "Ctrl+W", "\uE711", () =>
        {
            if (_ws.Active is not null) CloseTab(_ws.Active);
        }));
        _commands.Add(new CommandEntry("reopen-tab", "Вернуть закрытую вкладку", "Ctrl+Shift+T", "\uE7A7", ReopenTab));
        _commands.Add(new CommandEntry("bookmark", "В закладки", "Ctrl+D", "\uE734", ToggleBookmark));
        _commands.Add(new CommandEntry("reader", "Режим чтения", "Ctrl+Shift+R", "\uE7BC", OpenReader));
        _commands.Add(new CommandEntry("save-reading", "Сохранить статью в чтение", "", "\uE74E", () => _ = SaveCurrentToReadingAsync()));
        _commands.Add(new CommandEntry("split", "Разделить экран", "Ctrl+Shift+E", "\uE89F", ToggleSplit));
        _commands.Add(new CommandEntry("find", "Найти на странице", "Ctrl+F", "\uE721", ShowFind));
        _commands.Add(new CommandEntry("screenshot", "Скриншот страницы", "Ctrl+Shift+S", "\uE722", () => _ = TakeScreenshotAsync()));
        _commands.Add(new CommandEntry("print", "Печать", "Ctrl+P", "\uE749", _ws.Print));
        _commands.Add(new CommandEntry("export-pdf", "Сохранить страницу в PDF", "", "\uE74E", () => _ = ExportPdfAsync()));
        _commands.Add(new CommandEntry("history", "История", "Ctrl+H", "\uE81C", () => ShowPanel(PanelKind.History)));
        _commands.Add(new CommandEntry("bookmarks", "Закладки", "", "\uE734", () => ShowPanel(PanelKind.Bookmarks)));
        _commands.Add(new CommandEntry("downloads", "Загрузки", "Ctrl+J", "\uE896", () => ShowPanel(PanelKind.Downloads)));
        _commands.Add(new CommandEntry("notes", "Заметки", "", "\uE8A5", () => ShowPanel(PanelKind.Notes)));
        _commands.Add(new CommandEntry("reading", "Библиотека чтения", "", "\uE7BC", () => ShowPanel(PanelKind.Reading)));
        _commands.Add(new CommandEntry("ai-panel", "Локальный ИИ", "Ctrl+Shift+I", "\uE99A", () => ShowPanel(PanelKind.Ai)));
        _commands.Add(new CommandEntry("tabs-panel", "Вкладки и стаи", "", "\uE7C4", () => ShowPanel(PanelKind.Tabs)));
        _commands.Add(new CommandEntry("sleep-background", "Усыпить фоновые вкладки", "", "\uE823", SleepBackgroundTabs));
        _commands.Add(new CommandEntry("group-by-domain", "Собрать вкладки по доменам в стаи", "", "\uE735", GroupTabsByDomain));
        _commands.Add(new CommandEntry("toggle-mute", "Переключить звук вкладки", "Ctrl+M", "\uE767", () =>
        {
            if (_ws.Active is { } tab) ToggleTabMuted(tab);
        }));
        _commands.Add(new CommandEntry("add-note", "Добавить заметку о странице", "", "\uE70B", () => SideAddNote_Click(this, new RoutedEventArgs())));
        _commands.Add(new CommandEntry("save-workspace", "Сохранить окно как пространство", "", "\uE8B7", () => _ = SaveWorkspaceAsync()));
        _commands.Add(new CommandEntry("zoom-reset", "Масштаб 100%", "Ctrl+0", "\uE71E", () => _ = _ws.SetZoomAsync(1.0)));
        _commands.Add(new CommandEntry("fullscreen", "Полный экран", "F11", "\uE740", () => SetFullscreen(!_isFullscreen)));
        _commands.Add(new CommandEntry("devtools", "Инструменты разработчика", "F12", "\uE943", _ws.OpenDevTools));
        _commands.Add(new CommandEntry("clear-history", "Очистить историю", "", "\uE74D", () =>
        {
            if (MessageBox.Show("Удалить всю историю?", "Сойка", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
            {
                _store.ClearHistory();
                if (_panel == PanelKind.History) FillPanel(PanelKind.History);
            }
        }));
        _commands.Add(new CommandEntry("clear-downloads", "Очистить список загрузок", "", "\uE74D", () =>
        {
            if (MessageBox.Show("Очистить список загрузок? Файлы на диске останутся.", "Сойка", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
            {
                _store.ClearDownloads();
                if (_panel == PanelKind.Downloads) FillPanel(PanelKind.Downloads);
                UpdateStatus("Список загрузок очищен");
            }
        }));
        _commands.Add(new CommandEntry("settings", "Настройки", "", "\uE713", OpenSettings));
        _commands.Add(new CommandEntry("import-bookmarks", "Импорт закладок из HTML", "", "\uE8B5", ImportBookmarks));
        _commands.Add(new CommandEntry("filters-update", "Обновить фильтры рекламы", "", "\uE895", () => _ = UpdateFiltersAsync()));
        _commands.Add(new CommandEntry("about", "О Сойке", "", "\uE946", ShowAbout));
    }

    private void ShowPalette(string filter = "", bool tabsOnly = false)
    {
        _paletteTabsOnly = tabsOnly;
        PalettePlaceholder.Text = tabsOnly ? "Поиск по вкладкам: название или адрес" : "Команда или действие";
        PalettePopup.IsOpen = true;
        PaletteBox.Text = filter;
        RebuildPalette(filter, tabsOnly);
        PalettePlaceholder.Visibility = string.IsNullOrEmpty(PaletteBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        PaletteBox.Focus();
        PaletteBox.SelectAll();
    }

    private void PaletteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PalettePlaceholder.Visibility = string.IsNullOrEmpty(PaletteBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildPalette(PaletteBox.Text, _paletteTabsOnly);
    }

    private void PaletteBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                PalettePopup.IsOpen = false;
                break;
            case Key.Enter:
                RunPaletteItem(PaletteList.SelectedItem as Suggestion);
                break;
            case Key.Down:
                if (PaletteList.Items.Count > 0)
                {
                    PaletteList.SelectedIndex = Math.Min(PaletteList.SelectedIndex + 1, PaletteList.Items.Count - 1);
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                }
                e.Handled = true;
                break;
            case Key.Up:
                if (PaletteList.Items.Count > 0)
                {
                    PaletteList.SelectedIndex = Math.Max(PaletteList.SelectedIndex - 1, 0);
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                }
                e.Handled = true;
                break;
        }
    }

    private void PaletteList_Click(object sender, MouseButtonEventArgs e) =>
        RunPaletteItem(PaletteList.SelectedItem as Suggestion);

    private void RunPaletteItem(Suggestion? item)
    {
        if (item is null) return;
        PalettePopup.IsOpen = false;

        if (item.Url.StartsWith("workspace:", StringComparison.Ordinal)
            && long.TryParse(item.Url["workspace:".Length..], out var workspaceId))
        {
            _ = OpenWorkspaceAsync(workspaceId);
            return;
        }

        if (item.Url.StartsWith("tab:", StringComparison.Ordinal))
        {
            var tab = _ws.Tabs.FirstOrDefault(t => t.Id == item.Url[4..]);
            if (tab is not null) _ws.Activate(tab);
            return;
        }

        var command = _commands.FirstOrDefault(c => c.Id == item.Url);
        if (command is not null)
        {
            command.Run();
            return;
        }

        if (Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            _ws.Navigate(item.Url);
            _ws.Active?.View.Focus();
        }
    }
}
