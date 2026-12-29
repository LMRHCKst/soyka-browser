using Soyka.Core.Data;
using Soyka.Core.Security;
using Xunit;

namespace Soyka.Core.Tests;

public class DownloadManagerTests
{
    [Fact]
    public void ComputesSha256AndChecksSize()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soyka-dl-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllText(path, "hello");
            var hash = DownloadIntegrity.ComputeSha256(path);
            Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", hash);
            Assert.True(DownloadIntegrity.MatchesSize(path, 5));
            Assert.False(DownloadIntegrity.MatchesSize(path, 6));
            Assert.False(DownloadIntegrity.MatchesSize(path + ".missing", 5));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void StorePersistsChecksumAndState()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"soyka-dl-{Guid.NewGuid():N}.db");
        try
        {
            var store = new Store(dbPath);
            var id = store.AddDownload("https://example.com/file.zip", "/tmp/file.zip");
            store.UpdateDownload(id, 100, 100, "Completed");
            store.SetDownloadChecksum(id, "abc123");
            var entry = store.Downloads().Single(d => d.Id == id);
            Assert.Equal("abc123", entry.Sha256);
            Assert.Equal("Completed", entry.State);
            Assert.Equal(100, entry.Received);
            Assert.Equal(100, entry.Total);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix); } catch { }
            }
        }
    }
}
