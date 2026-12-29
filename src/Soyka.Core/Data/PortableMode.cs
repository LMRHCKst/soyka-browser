namespace Soyka.Core.Data;

/// <summary>Портативный режим: данные рядом с exe, если есть portable.flag или --portable.</summary>
public static class PortableMode
{
    public const string FlagFileName = "portable.flag";
    public const string DataDirName = "SoykaData";
    public const string SwitchName = "--portable";

    public static bool HasPortableFlag(string[]? args) =>
        args is not null && args.Any(a => string.Equals(a, SwitchName, StringComparison.OrdinalIgnoreCase));

    public static bool IsPortable(string appDirectory, string[]? args) =>
        HasPortableFlag(args) || File.Exists(Path.Combine(appDirectory, FlagFileName));

    public static string ResolveBaseRoot(string appDirectory, string localAppData, string[]? args) =>
        IsPortable(appDirectory, args)
            ? Path.Combine(appDirectory, DataDirName)
            : Path.Combine(localAppData, "Soyka");
}
