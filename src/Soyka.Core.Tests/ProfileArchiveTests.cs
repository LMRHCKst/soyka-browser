using System.IO.Compression;
using Soyka.Core.Data;
using Xunit;

namespace Soyka.Core.Tests;

public class ProfileArchiveTests
{
    private static string TempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"soyka-archive-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public void ExportAndImportRoundTrip()
    {
        var root = TempDir("src");
        var target = TempDir("dst");
        var zip = Path.Combine(Path.GetTempPath(), $"soyka-profile-{Guid.NewGuid():N}.zip");
        try
        {
            var store = new Store(Path.Combine(root, "soyka.db"));
            store.AddVisit("https://example.com/roundtrip", "Круговой тест");
            File.WriteAllText(Path.Combine(root, "session.json"), "{\"tabs\":[]}");
            File.WriteAllText(Path.Combine(root, "profile.json"), "{\"id\":\"test\"}");
            Directory.CreateDirectory(Path.Combine(root, "filters"));
            File.WriteAllText(Path.Combine(root, "filters", "list.txt"), "||ads.example^");
            Directory.CreateDirectory(Path.Combine(root, "profile"));
            File.WriteAllText(Path.Combine(root, "profile", "cookies.bin"), "secret");
            Directory.CreateDirectory(Path.Combine(root, "logs"));
            File.WriteAllText(Path.Combine(root, "logs", "soyka.log"), "log");
            File.WriteAllText(Path.Combine(root, "debug.token"), "token");

            var exported = ProfileArchive.Export(root, zip);
            Assert.True(exported.Files >= 4);
            using (var archive = ZipFile.OpenRead(zip))
            {
                var names = archive.Entries.Select(e => e.FullName).ToList();
                Assert.Contains("soyka.db", names);
                Assert.Contains("session.json", names);
                Assert.Contains("filters/list.txt", names);
                Assert.DoesNotContain("profile/cookies.bin", names);
                Assert.DoesNotContain("logs/soyka.log", names);
                Assert.DoesNotContain("debug.token", names);
            }

            var imported = ProfileArchive.Import(zip, target);
            Assert.True(imported.Files >= 4);
            Assert.Equal("{\"tabs\":[]}", File.ReadAllText(Path.Combine(target, "session.json")));
            Assert.Equal("||ads.example^", File.ReadAllText(Path.Combine(target, "filters", "list.txt")));
            Assert.False(File.Exists(Path.Combine(target, "profile", "cookies.bin")));
            Assert.False(File.Exists(Path.Combine(target, "debug.token")));
            var restored = new Store(Path.Combine(target, "soyka.db")).History("круговой");
            Assert.Single(restored);
            Assert.Equal("https://example.com/roundtrip", restored[0].Url);
        }
        finally
        {
            try { if (File.Exists(zip)) File.Delete(zip); } catch { }
            Cleanup(root);
            Cleanup(target);
        }
    }

    [Fact]
    public void RejectsZipSlipEntry()
    {
        var target = TempDir("slip");
        var zip = Path.Combine(Path.GetTempPath(), $"soyka-slip-{Guid.NewGuid():N}.zip");
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../evil.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("evil");
            }
            ProfileArchive.Import(zip, target);
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(target)!, "evil.txt")));
            Assert.False(File.Exists(Path.Combine(target, "evil.txt")));
        }
        finally
        {
            try { if (File.Exists(zip)) File.Delete(zip); } catch { }
            Cleanup(target);
        }
    }
}
