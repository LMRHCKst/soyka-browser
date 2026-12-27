namespace Soyka.Core.Security;

/// <summary>Классификация файлов, которые могут навредить при скачивании.</summary>
public static class DownloadGuard
{
    private static readonly HashSet<string> DangerousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".bat", ".cmd", ".com", ".scr", ".pif",
        ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".cpl", ".jar", ".reg", ".msc", ".lnk", ".dll", ".sys",
        ".iso", ".img", ".apk", ".appx", ".msix", ".gadget", ".inf", ".url",
    };

    public static string ExtensionOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var ext = Path.GetExtension(path.Trim());
        return ext.ToLowerInvariant();
    }

    public static bool IsDangerous(string? path)
    {
        var ext = ExtensionOf(path);
        return ext.Length > 0 && DangerousExtensions.Contains(ext);
    }

    public static IReadOnlyCollection<string> Extensions => DangerousExtensions;
}
