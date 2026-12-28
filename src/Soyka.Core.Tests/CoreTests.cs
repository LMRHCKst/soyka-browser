using Soyka.Core.Data;
using Soyka.Core.Search;
using Soyka.Core.Security;
using Xunit;

namespace Soyka.Core.Tests;

public class OmniboxTests
{
    [Theory]
    [InlineData("ya.ru", "https://ya.ru")]
    [InlineData("habr.com/ru", "https://habr.com/ru")]
    [InlineData("http://example.com", "http://example.com")]
    [InlineData("localhost:3000", "http://localhost:3000")]
    public void ResolvesAddresses(string input, string expected)
    {
        var result = Omnibox.Resolve(input);
        Assert.True(result.IsUrl);
        Assert.Equal(expected, result.Target);
    }

    [Fact]
    public void ResolvesSearchQuery()
    {
        var result = Omnibox.Resolve("сойка птица");
        Assert.False(result.IsUrl);
        Assert.Contains("yandex.ru/search", result.Target);
        Assert.Contains(Uri.EscapeDataString("сойка птица"), result.Target);
    }

    [Fact]
    public void ResolvesBang()
    {
        var result = Omnibox.Resolve("!w сойка");
        Assert.True(result.IsUrl);
        Assert.Contains("wikipedia.org", result.Target);
        Assert.Contains(Uri.EscapeDataString("сойка"), result.Target);
    }
}

public class StoreNotesTests
{
    [Fact]
    public void NotesRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-notes-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            var id = store.AddNote("https://example.com", "Пример", "Первая строка\nвторая строка");
            var notes = store.Notes();
            Assert.Single(notes);
            Assert.Equal(id, notes[0].Id);
            Assert.Equal("https://example.com", notes[0].Url);
            Assert.Equal("Пример", notes[0].Title);
            Assert.Contains("вторая строка", notes[0].Body);

            store.UpdateNote(id, "Новое имя", "Обновлённый текст");
            var updated = store.Notes()[0];
            Assert.Equal("Новое имя", updated.Title);
            Assert.Equal("Обновлённый текст", updated.Body);

            store.RemoveNote(id);
            Assert.Empty(store.Notes());
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

public class StoreClosedTabsTests
{
    [Fact]
    public void RecentlyClosedAndHistoryRemoval()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-closed-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            store.AddClosedTab("https://example.com", "Пример");
            store.AddClosedTab("https://ya.ru", "Яндекс");
            var closed = store.RecentlyClosed(10);
            Assert.Equal(2, closed.Count);
            Assert.Equal("https://ya.ru", closed[0].Url);

            store.RemoveClosedTab(closed[0].Id);
            Assert.Single(store.RecentlyClosed(10));
            Assert.Equal("https://example.com", store.RecentlyClosed(10)[0].Url);

            store.AddVisit("https://example.com", "Пример");
            store.AddVisit("https://ya.ru", "Яндекс");
            Assert.Equal(2, store.History().Count);
            store.RemoveHistory("https://example.com");
            Assert.Single(store.History());
            Assert.Equal("https://ya.ru", store.History()[0].Url);
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

public class DownloadGuardTests
{
    [Theory]
    [InlineData("setup.exe", true)]
    [InlineData("installer.MSI", true)]
    [InlineData("run.bat", true)]
    [InlineData("script.ps1", true)]
    [InlineData("photo.jpg", false)]
    [InlineData("document.pdf", false)]
    [InlineData("archive.zip", false)]
    [InlineData("", false)]
    public void ClassifiesDangerousFiles(string name, bool expected)
    {
        Assert.Equal(expected, DownloadGuard.IsDangerous(name));
    }
}

public class StorePermissionsTests
{
    [Fact]
    public void SitePermissionsRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-perm-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            Assert.Null(store.GetPermission("https://example.com", "Camera"));
            store.SetPermission("https://Example.com", "Camera", true);
            Assert.True(store.GetPermission("https://example.com", "Camera"));
            Assert.Equal(1, store.PermissionCount());

            store.SetPermission("https://example.com", "Camera", false);
            Assert.False(store.GetPermission("https://example.com", "Camera"));
            store.SetPermission("https://example.com", "Microphone", true);
            Assert.Equal(2, store.PermissionCount());

            store.ClearPermissions();
            Assert.Null(store.GetPermission("https://example.com", "Camera"));
            Assert.Equal(0, store.PermissionCount());
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

public class ProfileManagerTests
{
    [Fact]
    public void CreatesListsAndDeletesProfiles()
    {
        var baseRoot = Path.Combine(Path.GetTempPath(), "soyka-profiles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(baseRoot);
            var initial = ProfileManager.List(baseRoot);
            Assert.Single(initial);
            Assert.Equal("default", initial[0].Id);

            var first = ProfileManager.Create(baseRoot, "Работа");
            Assert.Equal("rabota", first.Id);
            Assert.Equal("Работа", first.Name);
            Assert.False(first.IsDefault);
            Assert.True(File.Exists(Path.Combine(first.Root, "profile.json")));

            var duplicate = ProfileManager.Create(baseRoot, "Работа");
            Assert.Equal("rabota-2", duplicate.Id);

            var list = ProfileManager.List(baseRoot);
            Assert.Equal(3, list.Count);
            Assert.Equal("Работа", list.First(p => p.Id == "rabota").Name);

            var found = ProfileManager.GetOrCreate(baseRoot, "rabota");
            Assert.Equal("rabota", found.Id);
            var study = ProfileManager.GetOrCreate(baseRoot, "Учёба");
            Assert.Equal("ucheba", study.Id);

            Assert.True(ProfileManager.Delete(baseRoot, "rabota-2", out var error), error);
            Assert.False(ProfileManager.Delete(baseRoot, "default", out var blocked));
            Assert.Contains("по умолчанию", blocked);
        }
        finally
        {
            try { if (Directory.Exists(baseRoot)) Directory.Delete(baseRoot, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("Работа", "rabota")]
    [InlineData("Учёба 2026", "ucheba-2026")]
    [InlineData("  ", "profile")]
    public void SlugifiesNames(string input, string expected)
    {
        Assert.Equal(expected, ProfileManager.Slugify(input));
    }
}

public class PrivacyGuardTests
{
    [Theory]
    [InlineData("https://ya.ru/?utm_referrer=https%3A%2F%2Fsoyka.local", "https://ya.ru/")]
    [InlineData("https://example.com/page?utm_source=x&foo=1", "https://example.com/page?foo=1")]
    [InlineData("https://example.com/page?fbclid=abc&ysclid=def", "https://example.com/page")]
    [InlineData("https://example.com/page?a=1&b=2", "https://example.com/page?a=1&b=2")]
    [InlineData("https://example.com/page?a=1#section", "https://example.com/page?a=1")]
    public void CleansHistoryUrls(string input, string expected)
    {
        Assert.Equal(expected, PrivacyGuard.CleanHistoryUrl(input));
    }

    [Theory]
    [InlineData("utm_source", true)]
    [InlineData("UTM_MEDIUM", true)]
    [InlineData("fbclid", true)]
    [InlineData("ysclid", true)]
    [InlineData("foo", false)]
    public void DetectsTrackingParams(string key, bool expected)
    {
        Assert.Equal(expected, PrivacyGuard.IsTrackingParam(key));
    }

    [Fact]
    public void RedactsLogUrlsByDefault()
    {
        Assert.Equal("https://example.com", PrivacyGuard.ForLog("https://example.com/?utm_source=x", false));
        Assert.Equal("https://example.com/…", PrivacyGuard.ForLog("https://example.com/secret/path?q=1", false));
        Assert.Equal("https://example.com/secret/path?q=1", PrivacyGuard.ForLog("https://example.com/secret/path?q=1", true));
    }
}

public class StorePermissionsManagerTests
{
    [Fact]
    public void ListsAndRemovesSinglePermission()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-perm2-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            store.SetPermission("https://example.com", "Geolocation", false);
            store.SetPermission("https://example.com", "Microphone", true);
            store.SetPermission("https://ya.ru", "Notifications", false);

            var list = store.Permissions();
            Assert.Equal(3, list.Count);
            Assert.Contains(list, p => p.Origin == "https://example.com" && p.Kind == "Geolocation" && !p.Allowed);
            Assert.Contains("геолокация", list.First(p => p.Kind == "Geolocation").Display);

            store.RemovePermission("https://example.com", "Geolocation");
            Assert.Equal(2, store.PermissionCount());
            Assert.Null(store.GetPermission("https://example.com", "Geolocation"));
            Assert.NotNull(store.GetPermission("https://example.com", "Microphone"));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

public class StoreBackupTests
{
    [Fact]
    public void ExportImportRoundTrip()
    {
        var srcPath = Path.Combine(Path.GetTempPath(), "soyka-bk-src-" + Guid.NewGuid().ToString("N") + ".db");
        var dstPath = Path.Combine(Path.GetTempPath(), "soyka-bk-dst-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var src = new Store(srcPath);
            src.AddVisit("https://example.com/", "Example");
            src.AddBookmark("https://example.com/", "Example");
            src.AddNote("https://example.com/", "Заметка", "Текст заметки");
            var json = src.ExportJson();
            Assert.Contains("soyka-backup", json);

            var dst = new Store(dstPath);
            var result = dst.ImportJson(json);
            Assert.Equal(1, result.History);
            Assert.Equal(1, result.Bookmarks);
            Assert.Equal(1, result.Notes);
            Assert.Single(dst.History());
            Assert.Single(dst.Bookmarks());
            Assert.Single(dst.Notes());

            var again = dst.ImportJson(json);
            Assert.Equal(0, again.Notes);
            Assert.Equal(1, again.Skipped);
        }
        finally
        {
            try { if (File.Exists(srcPath)) File.Delete(srcPath); } catch { }
            try { if (File.Exists(dstPath)) File.Delete(dstPath); } catch { }
        }
    }

    [Fact]
    public void ImportRejectsBadDataAndUnsafeSchemes()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-bk-bad-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            Assert.Throws<InvalidDataException>(() => store.ImportJson(""));
            Assert.Throws<InvalidDataException>(() => store.ImportJson("{}"));

            const string json = """
                {
                  "format": "soyka-backup",
                  "version": 1,
                  "history": [
                    {"url":"javascript:alert(1)","title":"bad","visitedAt":1,"visits":1},
                    {"url":"https://ok.example/","title":"ok","visitedAt":1,"visits":2}
                  ],
                  "bookmarks": [
                    {"url":"file:///C:/secret.txt","title":"bad","createdAt":1}
                  ],
                  "notes": [
                    {"url":"data:text/html,x","title":"bad","body":"x","createdAt":1}
                  ]
                }
                """;
            var result = store.ImportJson(json);
            Assert.Equal(1, result.History);
            Assert.Equal(0, result.Bookmarks);
            Assert.Equal(0, result.Notes);
            Assert.True(result.Skipped >= 3);
            Assert.Single(store.History());
            Assert.Equal("https://ok.example/", store.History()[0].Url);
            Assert.Empty(store.Bookmarks());
            Assert.Empty(store.Notes());
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

public class StoreWorkspacesTests
{
    [Fact]
    public void SavesUpdatesListsAndRemoves()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-ws-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            Assert.Empty(store.Workspaces());

            var id = store.SaveWorkspace("Работа", "[{\"Url\":\"https://example.com\"}]", 1);
            Assert.True(id > 0);
            var entry = store.Workspace(id);
            Assert.NotNull(entry);
            Assert.Equal("Работа", entry!.Name);
            Assert.Equal(1, entry.TabCount);
            Assert.Contains("1 вкл", entry.Display);

            var sameId = store.SaveWorkspace("  Работа  ", "[{\"Url\":\"https://ya.ru\"},{\"Url\":\"https://example.org\"}]", 2);
            Assert.Equal(id, sameId);
            var updated = store.Workspace(id);
            Assert.Equal(2, updated!.TabCount);
            Assert.Contains("ya.ru", updated.TabsJson);
            Assert.Single(store.Workspaces());

            var second = store.SaveWorkspace("Учёба", "[]", 0);
            Assert.Equal(2, store.Workspaces().Count);
            store.RemoveWorkspace(id);
            Assert.Single(store.Workspaces());
            Assert.Null(store.Workspace(id));
            Assert.NotNull(store.Workspace(second));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void RejectsEmptyNameOrTabs()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-ws-bad-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            Assert.Throws<ArgumentException>(() => store.SaveWorkspace("", "[]", 0));
            Assert.Throws<ArgumentException>(() => store.SaveWorkspace("Имя", "", 0));
            Assert.Empty(store.Workspaces());
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

public class StoreLibraryTests
{
    [Fact]
    public void RemovesHistoryBySiteAndKeepsOthers()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-lib-h-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            store.AddVisit("https://ya.ru/", "Яндекс");
            store.AddVisit("https://ya.ru/news", "Новости");
            store.AddVisit("http://ya.ru/page", "HTTP");
            store.AddVisit("https://yandex.ru/", "Яндекс другой");
            store.AddVisit("https://ya.ru.example.com/", "Чужой сайт");

            var removed = store.RemoveHistorySite("YA.RU");
            Assert.Equal(3, removed);
            var left = store.History("", 50);
            Assert.Equal(2, left.Count);
            Assert.Contains(left, h => h.Url == "https://yandex.ru/");
            Assert.Contains(left, h => h.Url == "https://ya.ru.example.com/");
            Assert.Equal(0, store.RemoveHistorySite(""));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void RemovesAndClearsDownloadsWithoutTouchingFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-lib-d-" + Guid.NewGuid().ToString("N") + ".db");
        var file = Path.Combine(Path.GetTempPath(), "soyka-lib-file-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(file, "скачанный файл");
            var store = new Store(path);
            var id = store.AddDownload("https://example.com/file.txt", file);
            var second = store.AddDownload("https://example.com/other.bin", file + ".2");
            store.UpdateDownload(id, 15, 15, "Completed");
            Assert.Equal(2, store.Downloads().Count);
            Assert.Contains(store.Downloads(), d => d.Id == id && d.State == "Completed");

            store.RemoveDownload(id);
            Assert.Single(store.Downloads());
            Assert.Equal(second, store.Downloads()[0].Id);
            Assert.True(File.Exists(file));

            store.ClearDownloads();
            Assert.Empty(store.Downloads());
            Assert.True(File.Exists(file));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }
}

public class AuditHardeningTests
{
    [Fact]
    public void DownloadGuardNormalizesTrailingCharactersAndAds()
    {
        Assert.True(DownloadGuard.IsDangerous("evil.exe."));
        Assert.True(DownloadGuard.IsDangerous("evil.exe "));
        Assert.True(DownloadGuard.IsDangerous("evil.exe ."));
        Assert.True(DownloadGuard.IsDangerous("C:\\tmp\\evil.exe::$DATA"));
        Assert.True(DownloadGuard.IsDangerous("evil.chm"));
        Assert.Equal(".exe", DownloadGuard.ExtensionOf("C:\\tmp\\evil.exe."));
        Assert.False(DownloadGuard.IsDangerous("report.pdf"));
        Assert.False(DownloadGuard.IsDangerous("photo.jpeg"));
    }

    [Fact]
    public void ProfileDeleteRejectsTraversalAndDotNames()
    {
        var baseRoot = Path.Combine(Path.GetTempPath(), "soyka-profile-sec-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(baseRoot, "Profiles", "work"));
            Assert.False(ProfileManager.Delete(baseRoot, "..", out _));
            Assert.False(ProfileManager.Delete(baseRoot, ".", out _));
            Assert.False(ProfileManager.Delete(baseRoot, "work/..", out _));
            Assert.True(Directory.Exists(baseRoot));
            Assert.True(Directory.Exists(Path.Combine(baseRoot, "Profiles", "work")));

            Assert.True(ProfileManager.Delete(baseRoot, "work", out var error), error);
            Assert.False(ProfileManager.Delete(baseRoot, "work", out _));
            Assert.True(Directory.Exists(baseRoot));
        }
        finally
        {
            try { if (Directory.Exists(baseRoot)) Directory.Delete(baseRoot, true); } catch { }
        }
    }
}

public class StoreReadingListTests
{
    [Fact]
    public void SavesUpdatesListsReadsAndRemoves()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-read-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            Assert.Empty(store.ReadingItems());

            var id = store.SaveReadingItem("https://example.com/article", "Статья", "<p>Первый текст</p>", "Первый текст");
            Assert.True(id > 0);
            var list = store.ReadingItems();
            Assert.Single(list);
            Assert.Equal("Статья", list[0].Title);
            Assert.Equal("Первый текст", list[0].Excerpt);

            var content = store.ReadingItem(id);
            Assert.NotNull(content);
            Assert.Equal("<p>Первый текст</p>", content!.Html);

            var sameId = store.SaveReadingItem("https://example.com/article", "Статья 2", "<p>Новый текст</p>", "Новый текст");
            Assert.Equal(id, sameId);
            Assert.Single(store.ReadingItems());
            Assert.Equal("<p>Новый текст</p>", store.ReadingItem(id)!.Html);

            var second = store.SaveReadingItem("https://example.org/read", "", "<p>Другая</p>", "");
            Assert.Equal(2, store.ReadingItems().Count);
            store.RemoveReadingItem(id);
            Assert.Single(store.ReadingItems());
            Assert.Null(store.ReadingItem(id));
            Assert.NotNull(store.ReadingItem(second));

            store.ClearReadingItems();
            Assert.Empty(store.ReadingItems());
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void RejectsUnsafeUrlsAndCapsSizes()
    {
        var path = Path.Combine(Path.GetTempPath(), "soyka-read-bad-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new Store(path);
            Assert.Throws<ArgumentException>(() => store.SaveReadingItem("javascript:alert(1)", "x", "<p>x</p>", ""));
            Assert.Throws<ArgumentException>(() => store.SaveReadingItem("file:///C:/secret.txt", "x", "<p>x</p>", ""));
            Assert.Throws<ArgumentException>(() => store.SaveReadingItem("https://example.com", "x", "", ""));
            Assert.Throws<ArgumentException>(() => store.SaveReadingItem("https://example.com", "x", "   ", ""));

            var bigHtml = new string('a', 900_000);
            var id = store.SaveReadingItem("https://example.com/big", new string('t', 600), bigHtml, new string('e', 600));
            var saved = store.ReadingItem(id);
            Assert.NotNull(saved);
            Assert.True(saved!.Html.Length <= 800_000);
            Assert.True(saved.Title.Length <= 500);
            Assert.True(saved.Excerpt.Length <= 500);
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

public class BookmarkImporterTests
{
    [Fact]
    public void ParsesNetscapeExport()
    {
        const string html = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <DL><p>
              <DT><A HREF="https://ya.ru" ADD_DATE="1">Яндекс</A>
              <DT><A HREF="https://habr.com/ru/">Хабр &amp; всё</A>
              <DT><A HREF="javascript:alert(1)">плохая</A>
            </DL>
            """;

        var items = BookmarkImporter.Parse(html);
        Assert.Equal(2, items.Count);
        Assert.Equal("https://ya.ru", items[0].Url);
        Assert.Equal("Яндекс", items[0].Title);
        Assert.Equal("Хабр & всё", items[1].Title);
    }
}
