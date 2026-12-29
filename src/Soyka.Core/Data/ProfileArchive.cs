using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace Soyka.Core.Data;

public sealed record ProfileArchiveResult(int Files, long Bytes);

/// <summary>
/// Экспорт и импорт данных профиля одним ZIP: SQLite-база (через online backup),
/// session.json, profile.json, фильтры и прочие файлы профиля. Кэш/cookie WebView2
/// (папка profile), журналы и служебные lock/token-файлы в архив не попадают.
/// </summary>
public static class ProfileArchive
{
    private const long MaxUncompressedBytes = 250L * 1024 * 1024;
    private const int MaxEntries = 5000;

    private static readonly HashSet<string> ExcludedTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "profile", "logs",
    };

    private static readonly HashSet<string> ExcludedExportNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "debug.token", "clear_on_exit.flag", "filters.cache", "soyka.db", "soyka.db-wal", "soyka.db-shm",
    };

    private static readonly HashSet<string> ExcludedImportNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "debug.token", "clear_on_exit.flag", "filters.cache", "soyka.db-wal", "soyka.db-shm",
    };

    public static ProfileArchiveResult Export(string profileRoot, string zipPath)
    {
        if (string.IsNullOrWhiteSpace(profileRoot) || !Directory.Exists(profileRoot))
            throw new DirectoryNotFoundException("Каталог профиля не найден: " + profileRoot);

        var root = Path.GetFullPath(profileRoot);
        var outPath = Path.GetFullPath(zipPath);
        if (File.Exists(outPath)) File.Delete(outPath);

        var tempDir = Path.Combine(Path.GetTempPath(), "soyka-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string? dbSnapshot = null;
            var sourceDb = Path.Combine(root, "soyka.db");
            if (File.Exists(sourceDb))
            {
                dbSnapshot = Path.Combine(tempDir, "soyka.db");
                using var src = new SqliteConnection($"Data Source={sourceDb};Mode=ReadOnly;Pooling=False");
                src.Open();
                using var dst = new SqliteConnection($"Data Source={dbSnapshot};Pooling=False");
                dst.Open();
                src.BackupDatabase(dst);
            }

            var files = 0;
            using var zip = ZipFile.Open(outPath, ZipArchiveMode.Create);
            if (dbSnapshot is not null)
            {
                zip.CreateEntryFromFile(dbSnapshot, "soyka.db", CompressionLevel.Optimal);
                files++;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (ExcludedExportNames.Contains(name) || name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
                zip.CreateEntryFromFile(file, name, CompressionLevel.Optimal);
                files++;
            }

            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly))
            {
                var dirName = Path.GetFileName(dir);
                if (ExcludedTopDirs.Contains(dirName)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(file);
                    if (ExcludedExportNames.Contains(name) || name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
                    var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                    zip.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                    files++;
                }
            }

            zip.Dispose();
            return new ProfileArchiveResult(files, new FileInfo(outPath).Length);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static ProfileArchiveResult Import(string zipPath, string profileRoot)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("Архив профиля не найден.", zipPath);
        if (new FileInfo(zipPath).Length > 300L * 1024 * 1024)
            throw new InvalidDataException("Архив профиля больше 300 МБ.");

        var root = Path.GetFullPath(profileRoot);
        var tempDir = Path.Combine(Path.GetTempPath(), "soyka-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var extracted = new List<(string TempFile, string RelativePath)>();
            long total = 0;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                if (zip.Entries.Count > MaxEntries)
                    throw new InvalidDataException("В архиве слишком много файлов.");

                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    var rel = EntryToSafeRelativePath(entry.FullName);
                    if (rel is null) continue; // запрещённые или служебные пути пропускаем

                    if (entry.Length < 0) throw new InvalidDataException("Повреждённая запись архива.");
                    total += entry.Length;
                    if (total > MaxUncompressedBytes)
                        throw new InvalidDataException("Архив профиля слишком большой после распаковки.");

                    var tempFile = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
                    entry.ExtractToFile(tempFile, overwrite: true);
                    if (new FileInfo(tempFile).Length > MaxUncompressedBytes)
                        throw new InvalidDataException("Файл архива слишком большой.");
                    extracted.Add((tempFile, rel));
                }
            }

            Directory.CreateDirectory(root);
            foreach (var (tempFile, rel) in extracted)
            {
                var dest = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsInside(root, dest))
                    throw new InvalidDataException("Путь файла выходит за пределы профиля.");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(tempFile, dest, overwrite: true);
            }
            return new ProfileArchiveResult(extracted.Count, new FileInfo(zipPath).Length);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static string? EntryToSafeRelativePath(string fullName)
    {
        var rel = (fullName ?? "").Replace('\\', '/').Trim();
        if (rel.Length == 0 || rel.StartsWith('/') || Path.IsPathRooted(rel)) return null;
        var parts = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p == "." || p == "..")) return null;
        if (parts.Any(p => p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;
        if (ExcludedTopDirs.Contains(parts[0])) return null;
        var name = parts[^1];
        if (ExcludedImportNames.Contains(name) || name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return null;
        return string.Join('/', parts);
    }

    private static bool IsInside(string root, string path)
    {
        var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
    }
}
