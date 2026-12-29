using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Soyka.Core.Data;
using Soyka.Core.Filtering;
using Soyka.Core.Tabs;

namespace Soyka;

public partial class SettingsWindow : Window
{
    private readonly Store _store;
    private readonly List<ProfileInfo> _profiles = new();

    public BlockerMode Mode { get; private set; } = BlockerMode.Domains;
    public bool ClearBrowsingDataRequested { get; private set; }

    public SettingsWindow(Store store, string? currentHost = null, string engineStatus = "")
    {
        InitializeComponent();
        _store = store;
        EngineText.Text = string.IsNullOrWhiteSpace(engineStatus) ? "Движок не определён." : engineStatus;

        var saved = _store.Get("blocker.mode", "domains");
        Mode = saved switch
        {
            "off" => BlockerMode.Off,
            "full" => BlockerMode.Full,
            _ => BlockerMode.Domains,
        };

        ModeOff.IsChecked = Mode == BlockerMode.Off;
        ModeDomains.IsChecked = Mode == BlockerMode.Domains;
        ModeFull.IsChecked = Mode == BlockerMode.Full;

        ModeOff.Checked += (_, _) => SetMode(BlockerMode.Off);
        ModeDomains.Checked += (_, _) => SetMode(BlockerMode.Domains);
        ModeFull.Checked += (_, _) => SetMode(BlockerMode.Full);

        AutoFiltersCheck.IsChecked = _store.Get("filters.auto", "1") == "1";
        var sleepMinutes = TabSleepPolicy.ParseMinutes(_store.Get("tabs.sleep_minutes", "15")).ToString();
        foreach (var item in SleepCombo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), sleepMinutes, StringComparison.Ordinal))
                SleepCombo.SelectedItem = item;
        }
        if (SleepCombo.SelectedItem is null) SleepCombo.SelectedIndex = 1;
        GlobalHotkeyCheck.IsChecked = _store.Get("global.hotkey", "1") == "1";
        TrayCloseCheck.IsChecked = _store.Get("tray.close", "1") == "1";
        WarnDownloadsCheck.IsChecked = _store.Get("security.warn_downloads", "1") == "1";
        DntCheck.IsChecked = _store.Get("privacy.dnt", "1") == "1";
        SaveHistoryCheck.IsChecked = _store.Get("privacy.save_history", "1") == "1";
        SaveSessionCheck.IsChecked = _store.Get("privacy.save_session", "1") == "1";
        SuggestCheck.IsChecked = _store.Get("privacy.suggest", "1") == "1";
        LogUrlsCheck.IsChecked = _store.Get("privacy.log_urls", "0") == "1";
        ClearOnExitCheck.IsChecked = _store.Get("privacy.clear_on_exit", "0") == "1";
        BlockThirdPartyCookiesCheck.IsChecked = _store.Get("privacy.block_third_party_cookies", "1") == "1";

        ReloadPermissions();
        ReloadWorkspaces();
        if (!string.IsNullOrWhiteSpace(currentHost)) HostBox.Text = currentHost;
        ReloadHosts();
        ReloadProfiles();
    }

    // ---------- профили ----------

    private void ReloadProfiles()
    {
        _profiles.Clear();
        _profiles.AddRange(ProfileManager.List(App.BaseRoot));

        var current = _profiles.FirstOrDefault(p => p.Id == App.ProfileId) ?? _profiles[0];
        CurrentProfileText.Text = $"Текущий профиль: {current.Name} (id: {current.Id})";

        ProfilesList.ItemsSource = null;
        ProfilesList.ItemsSource = _profiles;
        ProfilesList.SelectedItem = _profiles.FirstOrDefault(p => p.Id == App.ProfileId);
    }

    private void CreateProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = NewProfileBox.Text.Trim();
        if (name.Length < 2)
        {
            Hint.Text = "Введите название профиля (минимум 2 символа).";
            return;
        }

        try
        {
            var profile = ProfileManager.Create(App.BaseRoot, name);
            NewProfileBox.Text = "";
            ReloadProfiles();
            ProfilesList.SelectedItem = _profiles.FirstOrDefault(p => p.Id == profile.Id);
            Hint.Text = $"Профиль «{profile.Name}» создан. Нажмите «Открыть в новом окне».";
        }
        catch (Exception ex)
        {
            Hint.Text = "Не удалось создать профиль: " + ex.Message;
        }
    }

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileInfo profile)
        {
            Hint.Text = "Выберите профиль в списке.";
            return;
        }

        if (profile.Id == App.ProfileId)
        {
            Hint.Text = "Этот профиль уже открыт в текущем окне.";
            return;
        }

        try
        {
            var executable = Environment.ProcessPath!;
            var arguments = profile.IsDefault ? "" : $"--profile \"{profile.Id}\"";
            Process.Start(new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
            });
            Hint.Text = $"Профиль «{profile.Name}» открывается в новом окне.";
        }
        catch (Exception ex)
        {
            Hint.Text = "Не удалось открыть профиль: " + ex.Message;
        }
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileInfo profile)
        {
            Hint.Text = "Выберите профиль в списке.";
            return;
        }

        if (profile.IsDefault)
        {
            Hint.Text = "Профиль по умолчанию удалить нельзя.";
            return;
        }

        if (profile.Id == App.ProfileId)
        {
            Hint.Text = "Нельзя удалить профиль, открытый в текущем окне.";
            return;
        }

        var answer = MessageBox.Show(this,
            $"Удалить профиль «{profile.Name}»?\n\nЕго cookie, история, закладки, заметки и настройки будут удалены безвозвратно.",
            "Сойка — профили", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;

        if (ProfileManager.Delete(App.BaseRoot, profile.Id, out var error))
        {
            ReloadProfiles();
            Hint.Text = $"Профиль «{profile.Name}» удалён.";
        }
        else
        {
            Hint.Text = "Не удалось удалить профиль: " + error +
                        (error.Contains("используется", StringComparison.OrdinalIgnoreCase) ? "" : " (закройте его окно и повторите)");
        }
    }

    private void SetMode(BlockerMode mode)
    {
        Mode = mode;
        _store.Set("blocker.mode", mode switch
        {
            BlockerMode.Off => "off",
            BlockerMode.Full => "full",
            _ => "domains",
        });
        Hint.Text = "Режим сохранён.";
    }

    private void ReloadHosts()
    {
        HostsList.ItemsSource = null;
        HostsList.ItemsSource = _store.AllowedHosts();
    }

    private void AddHost_Click(object sender, RoutedEventArgs e) => AddHost(HostBox.Text);

    private void AddCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow main && main.TryGetCurrentHost(out var host)) AddHost(host);
    }

    private void AddHost(string? host)
    {
        host = (host ?? "").Trim().ToLowerInvariant();
        if (host.Length < 3 || !host.Contains('.'))
        {
            Hint.Text = "Нужен домен вида example.ru";
            return;
        }

        _store.SetAllowedHost(host, true);
        HostBox.Text = "";
        ReloadHosts();
        Hint.Text = $"Сайт {host} больше не блокируется.";
    }

    private void AutoFilters_Click(object sender, RoutedEventArgs e)
    {
        var on = AutoFiltersCheck.IsChecked == true;
        _store.Set("filters.auto", on ? "1" : "0");
        Hint.Text = on ? "Списки будут обновляться автоматически раз в 3 дня." : "Автообновление списков выключено.";
    }

    private void GlobalHotkey_Click(object sender, RoutedEventArgs e)
    {
        var on = GlobalHotkeyCheck.IsChecked == true;
        _store.Set("global.hotkey", on ? "1" : "0");
        Hint.Text = on ? "Глобальная клавиша Ctrl+Alt+S включена." : "Глобальная клавиша выключена.";
    }

    private void Dnt_Click(object sender, RoutedEventArgs e)
    {
        var on = DntCheck.IsChecked == true;
        _store.Set("privacy.dnt", on ? "1" : "0");
        Hint.Text = on ? "Сайты будут получать DNT и Sec-GPC." : "Сигналы DNT и Sec-GPC отключены.";
    }

    private void SaveHistory_Click(object sender, RoutedEventArgs e)
    {
        var on = SaveHistoryCheck.IsChecked == true;
        _store.Set("privacy.save_history", on ? "1" : "0");
        Hint.Text = on ? "История посещений сохраняется." : "История посещений больше не записывается.";
    }

    private void SaveSession_Click(object sender, RoutedEventArgs e)
    {
        var on = SaveSessionCheck.IsChecked == true;
        _store.Set("privacy.save_session", on ? "1" : "0");
        Hint.Text = on ? "Открытые вкладки будут запоминаться." : "Вкладки не сохраняются между запусками (session.json удаляется).";
    }

    private void Suggest_Click(object sender, RoutedEventArgs e)
    {
        var on = SuggestCheck.IsChecked == true;
        _store.Set("privacy.suggest", on ? "1" : "0");
        Hint.Text = on
            ? "Подсказки Яндекса включены: набранный текст отправляется в suggest.yandex.ru."
            : "Подсказки Яндекса выключены; остаются только история и закладки.";
    }

    private void LogUrls_Click(object sender, RoutedEventArgs e)
    {
        var on = LogUrlsCheck.IsChecked == true;
        _store.Set("privacy.log_urls", on ? "1" : "0");
        Hint.Text = on ? "В отладочный журнал пишутся полные адреса." : "В журнал пишутся только домены.";
    }

    private void ClearOnExit_Click(object sender, RoutedEventArgs e)
    {
        var on = ClearOnExitCheck.IsChecked == true;
        _store.Set("privacy.clear_on_exit", on ? "1" : "0");
        Hint.Text = on
            ? "При выходе cookie, кэш и данные сайтов будут очищены при следующем запуске."
            : "Данные сайтов при выходе очищаться не будут.";
    }

    private void BlockThirdPartyCookies_Click(object sender, RoutedEventArgs e)
    {
        var on = BlockThirdPartyCookiesCheck.IsChecked == true;
        _store.Set("privacy.block_third_party_cookies", on ? "1" : "0");
        Hint.Text = on
            ? "Сторонние cookie будут блокироваться после перезапуска Сойки."
            : "Блокировка сторонних cookie отключена — изменение вступит в силу после перезапуска Сойки.";
    }

    private void WarnDownloads_Click(object sender, RoutedEventArgs e)
    {
        var on = WarnDownloadsCheck.IsChecked == true;
        _store.Set("security.warn_downloads", on ? "1" : "0");
        Hint.Text = on ? "Опасные файлы будут запрашивать подтверждение." : "Предупреждения о скачивании опасных файлов выключены.";
    }

    private void ReloadPermissions()
    {
        PermissionsList.ItemsSource = null;
        PermissionsList.ItemsSource = _store.Permissions();
    }

    private void ReloadWorkspaces()
    {
        WorkspacesList.ItemsSource = null;
        WorkspacesList.ItemsSource = _store.Workspaces();
    }

    private void DeleteWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (WorkspacesList.SelectedItem is not WorkspaceEntry workspace)
        {
            Hint.Text = "Выберите пространство в списке.";
            return;
        }

        _store.RemoveWorkspace(workspace.Id);
        ReloadWorkspaces();
        Hint.Text = $"Пространство «{workspace.Name}» удалено.";
    }

    private void ClearPermissions_Click(object sender, RoutedEventArgs e)
    {
        _store.ClearPermissions();
        ReloadPermissions();
        Hint.Text = "Разрешения сайтов сброшены — при следующем запросе Сойка спросит снова.";
    }

    private void RemovePermission_Click(object sender, RoutedEventArgs e)
    {
        if (PermissionsList.SelectedItem is not SitePermissionEntry permission)
        {
            Hint.Text = "Выберите разрешение в списке.";
            return;
        }

        _store.RemovePermission(permission.Origin, permission.Kind);
        ReloadPermissions();
        Hint.Text = $"Разрешение для {permission.Origin} убрано — при следующем запросе Сойка спросит снова.";
    }

    private void ClearBrowsingData_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Очистить кэш, куки и данные сайтов?\n\nВы выйдете из всех сайтов, а некоторые настройки сайтов сбросятся. История, закладки и заметки останутся.",
            "Сойка — безопасность",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK)
        {
            Hint.Text = "Очистка отменена.";
            return;
        }

        ClearBrowsingDataRequested = true;
        Hint.Text = "Данные сайтов будут очищены после закрытия настроек.";
    }

    private void SleepCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_store is null || SleepCombo.SelectedItem is not ComboBoxItem item) return;
        var raw = item.Tag?.ToString() ?? "15";
        _store.Set("tabs.sleep_minutes", raw);
        Hint.Text = raw == "0"
            ? "Автоусыпление фоновых вкладок выключено."
            : $"Фоновые вкладки будут засыпать через {raw} мин без активности (вкладки со звуком не трогаем).";
    }

    private void TrayClose_Click(object sender, RoutedEventArgs e)
    {
        var on = TrayCloseCheck.IsChecked == true;
        _store.Set("tray.close", on ? "1" : "0");
        Hint.Text = on ? "При закрытии окна Сойка останется в трее." : "Закрытие окна будет завершать работу.";
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _store.ClearHistory();
        Hint.Text = "История очищена.";
    }

    private void ClearDownloads_Click(object sender, RoutedEventArgs e)
    {
        _store.ClearDownloads();
        Hint.Text = "Список загрузок очищен — скачанные файлы на диске остались.";
    }

    private void ExportData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт данных Сойки",
            Filter = "Резервная копия Сойки (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = $"soyka-backup-{DateTime.Now:yyyy-MM-dd}.json",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, _store.ExportJson(), new UTF8Encoding(false));
            Hint.Text = "Данные экспортированы: " + dialog.FileName;
        }
        catch (Exception ex)
        {
            Hint.Text = "Не удалось экспортировать: " + ex.Message;
        }
    }

    private void ImportData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт данных Сойки",
            Filter = "Резервная копия Сойки (*.json)|*.json|Все файлы (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > 25_000_000)
                throw new InvalidDataException("Файл больше 25 МБ.");

            var result = _store.ImportJson(File.ReadAllText(dialog.FileName));
            Hint.Text = $"Импортировано: история {result.History}, закладки {result.Bookmarks}, заметки {result.Notes}; пропущено {result.Skipped}.";
        }
        catch (Exception ex)
        {
            Hint.Text = "Не удалось импортировать: " + ex.Message;
        }
    }

    private void ExportProfileZip_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт профиля Сойки",
            Filter = "Архив профиля Сойки (*.zip)|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            FileName = $"soyka-profile-{App.ProfileId}-{DateTime.Now:yyyy-MM-dd}.zip",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var result = ProfileArchive.Export(App.Root, dialog.FileName);
            Hint.Text = $"Профиль экспортирован: {dialog.FileName} ({result.Files} файлов, {result.Bytes / 1024} КБ). Кэш и cookie WebView2 не входят.";
        }
        catch (Exception ex)
        {
            Hint.Text = "Не удалось экспортировать профиль: " + ex.Message;
        }
    }

    private void ImportProfileZip_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт профиля Сойки",
            Filter = "Архив профиля Сойки (*.zip)|*.zip|Все файлы (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        var answer = MessageBox.Show(this,
            "Импортировать профиль из ZIP?\n\nТекущие данные профиля (история, закладки, заметки, настройки, сессия, фильтры) будут заменены. Cookie и кэш сайтов не меняются. После импорта перезапустите Сойку.",
            "Сойка — профиль",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;

        try
        {
            var result = ProfileArchive.Import(dialog.FileName, App.Root);
            Hint.Text = $"Профиль импортирован: {result.Files} файлов. Перезапустите Сойку, чтобы изменения вступили в силу.";
        }
        catch (Exception ex)
        {
            Hint.Text = "Не удалось импортировать профиль: " + ex.Message;
        }
    }

    private void ClearHosts_Click(object sender, RoutedEventArgs e)
    {
        foreach (var host in _store.AllowedHosts()) _store.SetAllowedHost(host, false);
        ReloadHosts();
        Hint.Text = "Исключения сняты.";
    }

    private void ResetCache_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var cache = Path.Combine(App.Root, "filters.cache");
            if (File.Exists(cache)) File.Delete(cache);
            Hint.Text = "Кэш удалён. Пересоберётся при следующем запуске.";
        }
        catch (Exception ex)
        {
            Hint.Text = "Не удалось удалить кэш: " + ex.Message;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
