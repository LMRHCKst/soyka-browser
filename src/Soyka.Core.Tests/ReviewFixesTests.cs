using Soyka.Core.Data;
using Xunit;

namespace Soyka.Core.Tests;

public class ReviewFixesTests
{
    private static string TempDb(string tag) =>
        Path.Combine(Path.GetTempPath(), $"soyka-review-{tag}-{Guid.NewGuid():N}.db");

    private static void Cleanup(string path)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { if (File.Exists(path + suffix)) File.Delete(path + suffix); } catch { }
        }
    }

    [Fact]
    public void HistoryLikeFallbackEscapesWildcards()
    {
        var path = TempDb("like");
        try
        {
            var store = new Store(path);
            store.AddVisit("https://example.com/page", "Обычная страница");
            store.AddVisit("https://example.com/100%25", "Скидка 100%");
            store.AddVisit("https://example.com/a_b", "Подчёркивание");

            // Одиночные % и _ не дают токенов FTS и идут через LIKE-fallback;
            // без ESCAPE они матчили бы любую запись.
            var percent = store.History("%");
            Assert.Single(percent);
            Assert.Contains("100%", percent[0].Title);

            var underscore = store.History("_");
            Assert.Single(underscore);
            Assert.Equal("https://example.com/a_b", underscore[0].Url);
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void SettingsCacheWritesAndReadsAcrossInstances()
    {
        var path = TempDb("settings");
        try
        {
            var first = new Store(path);
            first.Set("review.key", "value-1");
            Assert.Equal("value-1", first.Get("review.key", "fallback"));

            var second = new Store(path);
            Assert.Equal("value-1", second.Get("review.key", "fallback"));
            second.Set("review.key", "value-2");
            Assert.Equal("value-2", first.Get("review.key", "fallback"));
            Assert.Equal("fallback", first.Get("review.missing", "fallback"));
        }
        finally { Cleanup(path); }
    }
}
