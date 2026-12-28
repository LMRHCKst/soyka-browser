namespace Soyka.Core.Security;

/// <summary>Классификация файлов, которые могут навредить при скачивании.</summary>
public static class DownloadGuard
{
    private static readonly HashSet<string> DangerousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".msu", ".bat", ".cmd", ".com", ".scr", ".pif",
        ".ps1", ".psm1", ".vbs", ".vbe", ".vb", ".vba", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".cpl", ".jar", ".reg", ".msc", ".lnk", ".dll", ".sys", ".ocx", ".xll",
        ".iso", ".img", ".apk", ".appx", ".appxbundle", ".msix", ".msixbundle", ".appinstaller",
        ".gadget", ".inf", ".url", ".chm", ".diagcab", ".settingcontent-ms", ".search-ms",
        ".library-ms", ".website", ".contact", ".scf", ".shs", ".docm", ".xlsm", ".pptm",
        ".xlam", ".xlsb",
    };

    /// <summary>
    /// Имя файла в том виде, в каком его увидит Windows: без пути, ADS-потока и
    /// завершающих точек/пробелов, которые NTFS отбрасывает при создании файла.
    /// </summary>
    public static string NormalizeFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var name = Path.GetFileName(path.Trim());

        var colon = name.IndexOf(':');
        if (colon >= 0) name = name[..colon];

        name = name.TrimEnd(' ', '.', '\t', '\r', '\n');
        return name;
    }

    public static string ExtensionOf(string? path)
    {
        var name = NormalizeFileName(path);
        if (name.Length == 0) return "";
        var ext = Path.GetExtension(name);
        return ext.ToLowerInvariant();
    }

    public static bool IsDangerous(string? path)
    {
        var ext = ExtensionOf(path);
        return ext.Length > 0 && DangerousExtensions.Contains(ext);
    }

    public static IReadOnlyCollection<string> Extensions => DangerousExtensions;
}
