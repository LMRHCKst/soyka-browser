using System.Security.Cryptography;

namespace Soyka.Core.Security;

/// <summary>Проверка целостности скачанного файла и вычисление SHA-256.</summary>
public static class DownloadIntegrity
{
    public static bool MatchesSize(string? path, long expectedTotal)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        var info = new FileInfo(path);
        return expectedTotal <= 0 ? info.Length >= 0 : info.Length == expectedTotal;
    }

    public static string ComputeSha256(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("Файл загрузки не найден.", path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
