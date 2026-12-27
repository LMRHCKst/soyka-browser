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
