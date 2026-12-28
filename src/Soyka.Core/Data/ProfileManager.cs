using System.Text;
using System.Text.Json;

namespace Soyka.Core.Data;

public sealed record ProfileInfo(string Id, string Name, bool IsDefault, string Root)
{
    public string Display => IsDefault ? $"{Name} (по умолчанию)" : Name;
}

/// <summary>
/// Профили Сойки: у каждого профиля свой каталог с базой, сессией, настройками
/// и отдельным профилем WebView2 (cookie, кэш, хранилища сайтов).
/// </summary>
public static class ProfileManager
{
    public const string DefaultId = "default";
    public const string DefaultName = "Личный";

    private static readonly Dictionary<char, string> Translit = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d",
        ['е'] = "e", ['ё'] = "e", ['ж'] = "zh", ['з'] = "z", ['и'] = "i",
        ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n",
        ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t",
        ['у'] = "u", ['ф'] = "f", ['х'] = "h", ['ц'] = "ts", ['ч'] = "ch",
        ['ш'] = "sh", ['щ'] = "sch", ['ъ'] = "", ['ы'] = "y", ['ь'] = "",
        ['э'] = "e", ['ю'] = "yu", ['я'] = "ya",
    };

    public static string ProfilesDirectory(string baseRoot) => Path.Combine(baseRoot, "Profiles");

    public static IReadOnlyList<ProfileInfo> List(string baseRoot)
    {
        var list = new List<ProfileInfo>
        {
            new(DefaultId, DefaultName, true, baseRoot),
        };

        var dir = ProfilesDirectory(baseRoot);
        if (Directory.Exists(dir))
        {
            foreach (var sub in Directory.GetDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var id = Path.GetFileName(sub);
                var name = ReadName(sub) ?? id;
                list.Add(new ProfileInfo(id, name, false, sub));
            }
        }

        return list;
    }

    public static ProfileInfo? Find(string baseRoot, string id) =>
        List(baseRoot).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Возвращает существующий профиль по id/названию или создаёт новый по названию.</summary>
    public static ProfileInfo GetOrCreate(string baseRoot, string request)
    {
        request = (request ?? "").Trim();
        if (request.Length == 0 || string.Equals(request, DefaultId, StringComparison.OrdinalIgnoreCase))
            return new ProfileInfo(DefaultId, DefaultName, true, baseRoot);

        var existing = List(baseRoot).FirstOrDefault(p => !p.IsDefault
            && (string.Equals(p.Id, request, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.Name, request, StringComparison.OrdinalIgnoreCase)));
        if (existing is not null) return existing;

        return Create(baseRoot, request);
    }

    public static ProfileInfo Create(string baseRoot, string displayName)
    {
        displayName = (displayName ?? "").Trim();
        if (displayName.Length == 0) throw new ArgumentException("Название профиля не может быть пустым.");
        if (displayName.Length > 40) displayName = displayName[..40].Trim();

        var baseId = Slugify(displayName);
        if (baseId == DefaultId) baseId = "user";

        var profilesDir = ProfilesDirectory(baseRoot);
        Directory.CreateDirectory(profilesDir);

        var id = baseId;
        var suffix = 2;
        while (Directory.Exists(Path.Combine(profilesDir, id)))
            id = baseId + "-" + suffix++;

        var root = Path.Combine(profilesDir, id);
        Directory.CreateDirectory(root);

        var meta = new ProfileMeta(id, displayName, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        File.WriteAllText(Path.Combine(root, "profile.json"),
            JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
        return new ProfileInfo(id, displayName, false, root);
    }

    public static bool Delete(string baseRoot, string id, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(id) || string.Equals(id, DefaultId, StringComparison.OrdinalIgnoreCase))
        {
            error = "Профиль по умолчанию удалить нельзя.";
            return false;
        }

        var cleanId = (id ?? "").Trim();
        if (cleanId is "." or ".."
            || cleanId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || cleanId.Contains('/') || cleanId.Contains('\\'))
        {
            error = "Недопустимый идентификатор профиля.";
            return false;
        }

        var profilesRoot = Path.GetFullPath(ProfilesDirectory(baseRoot));
        var dir = Path.GetFullPath(Path.Combine(profilesRoot, cleanId));
        var prefix = profilesRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        if (!dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "Недопустимый идентификатор профиля.";
            return false;
        }

        if (!Directory.Exists(dir))
        {
            error = "Профиль не найден.";
            return false;
        }

        try
        {
            var attributes = File.GetAttributes(dir);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                error = "Профиль является ссылкой/точкой монтирования — удалять его так нельзя.";
                return false;
            }

            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static string Slugify(string name)
    {
        var builder = new StringBuilder();
        foreach (var raw in (name ?? "").Trim().ToLowerInvariant())
        {
            if (Translit.TryGetValue(raw, out var latin))
            {
                builder.Append(latin);
                continue;
            }

            if (raw is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(raw);
                continue;
            }

            if (char.IsLetterOrDigit(raw))
            {
                builder.Append(raw);
                continue;
            }

            if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0) slug = "profile";
        if (slug.Length > 32) slug = slug[..32].Trim('-');
        return slug.Length == 0 ? "profile" : slug;
    }

    private static string? ReadName(string directory)
    {
        try
        {
            var metaPath = Path.Combine(directory, "profile.json");
            if (!File.Exists(metaPath)) return null;
            var meta = JsonSerializer.Deserialize<ProfileMeta>(File.ReadAllText(metaPath));
            return string.IsNullOrWhiteSpace(meta?.Name) ? null : meta!.Name;
        }
        catch
        {
            return null;
        }
    }

    private sealed record ProfileMeta(string Id, string Name, long Created);
}
