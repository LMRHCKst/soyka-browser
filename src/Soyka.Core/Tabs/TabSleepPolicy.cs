namespace Soyka.Core.Tabs;

/// <summary>Правила автоусыпления фоновых вкладок и разбор настройки таймаута.</summary>
public static class TabSleepPolicy
{
    public const int DefaultMinutes = 15;

    /// <summary>Варианты для выпадающего списка в настройках: 0 — никогда.</summary>
    public static readonly int[] PresetMinutes = { 5, 15, 30, 60, 0 };

    public static int ParseMinutes(string? raw)
    {
        if (!int.TryParse(raw?.Trim(), out var minutes)) return DefaultMinutes;
        return minutes is >= 0 and <= 1440 ? minutes : DefaultMinutes;
    }

    /// <summary>Таймаут автоусыпления; null — автоусыпление выключено.</summary>
    public static TimeSpan? Timeout(string? raw)
    {
        var minutes = ParseMinutes(raw);
        return minutes <= 0 ? null : TimeSpan.FromMinutes(minutes);
    }

    public static bool ShouldAutoSleep(
        TimeSpan threshold,
        DateTime nowUtc,
        DateTime lastActiveUtc,
        bool isActive,
        bool isPinned,
        bool isSleeping,
        bool isAudible,
        bool isMuted)
    {
        if (threshold <= TimeSpan.Zero) return false;
        if (isActive || isPinned || isSleeping) return false;
        // Вкладка, которая реально играет звук, не засыпает; выключенный звук не считается.
        if (isAudible && !isMuted) return false;
        return nowUtc - lastActiveUtc >= threshold;
    }
}
