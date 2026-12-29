using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Soyka.Core.Data;

public sealed record HistoryEntry(string Url, string Title, long VisitedAt, int Visits);
public sealed record BookmarkEntry(long Id, string Url, string Title, long CreatedAt);
public sealed record DownloadEntry(long Id, string Url, string Path, long Total, long Received, string State, long StartedAt, string Sha256 = "");
public sealed record TopSite(string Url, string Title, int Visits);
public sealed record NoteEntry(long Id, string Url, string Title, string Body, long CreatedAt);
public sealed record ClosedTabEntry(long Id, string Url, string Title, long ClosedAt);
public sealed record BackupImportResult(int History, int Bookmarks, int Notes, int Skipped);
public sealed record WorkspaceEntry(long Id, string Name, string TabsJson, int TabCount, long CreatedAt)
{
    public string Display => $"{Name} — {TabCount} вкл.";
}
public sealed record WorkspaceTab(string Url, string Title, bool Pinned = false, string GroupColor = "");
public sealed record ReadingItemEntry(long Id, string Url, string Title, string Excerpt, long CreatedAt);
public sealed record ReadingItemContent(long Id, string Url, string Title, string Html, string Excerpt, long CreatedAt);
public sealed record SitePermissionEntry(string Origin, string Kind, bool Allowed, long UpdatedAt)
{
    public string Display
    {
        get
        {
            var kind = Kind switch
            {
                "Camera" => "камера",
                "Microphone" => "микрофон",
                "Geolocation" => "геолокация",
                "Notifications" => "уведомления",
                "ClipboardRead" => "буфер обмена",
                "OtherSensors" => "датчики",
                "MultipleAutomaticDownloads" => "автозагрузки",
                "FileReadWrite" => "файлы",
                "Autoplay" => "автозвук",
                "LocalFonts" => "шрифты",
                "MidiSystemExclusiveMessages" => "MIDI",
                "WindowManagement" => "окна",
                "PersistentStorage" => "хранилище",
                _ => Kind,
            };
            return $"{Origin} · {kind} · {(Allowed ? "разрешено" : "запрещено")}";
        }
    }
}
public sealed record BackupFile(string Format, int Version, long ExportedAt,
    List<BackupHistory>? History, List<BackupBookmark>? Bookmarks, List<BackupNote>? Notes);
public sealed record BackupHistory(string Url, string Title, long VisitedAt, int Visits);
public sealed record BackupBookmark(string Url, string Title, long CreatedAt);
public sealed record BackupNote(string Url, string Title, string Body, long CreatedAt);

/// <summary>Всё, что браузер помнит о себе: история, закладки, загрузки, настройки.</summary>
public sealed class Store
{
    private readonly string _path;
    private readonly string _cacheRoot;
    private static readonly ConcurrentDictionary<string, byte> PragmaInitialized = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> SettingsCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _historyFtsReady;

    public Store(string path)
    {
        _path = path;
        _cacheRoot = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Initialize();
    }

    public string Path_ => _path;

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path};Cache=Shared");
        connection.Open();
        // journal_mode=WAL сохраняется в файле БД; повторно дёргать PRAGMA на каждый
        // запрос не нужно — достаточно один раз на путь в пределах процесса.
        if (PragmaInitialized.TryAdd(_cacheRoot, 0))
        {
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }
        return connection;
    }

    private void Initialize()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS history(
                id INTEGER PRIMARY KEY,
                url TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                visited_at INTEGER NOT NULL,
                visits INTEGER NOT NULL DEFAULT 1);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_history_url ON history(url);
            CREATE INDEX IF NOT EXISTS ix_history_time ON history(visited_at DESC);

            CREATE TABLE IF NOT EXISTS bookmarks(
                id INTEGER PRIMARY KEY,
                url TEXT NOT NULL UNIQUE,
                title TEXT NOT NULL DEFAULT '',
                created_at INTEGER NOT NULL);

            CREATE TABLE IF NOT EXISTS downloads(
                id INTEGER PRIMARY KEY,
                url TEXT NOT NULL DEFAULT '',
                path TEXT NOT NULL DEFAULT '',
                total INTEGER NOT NULL DEFAULT 0,
                received INTEGER NOT NULL DEFAULT 0,
                state TEXT NOT NULL DEFAULT 'active',
                started_at INTEGER NOT NULL,
                sha256 TEXT NOT NULL DEFAULT '');

            CREATE TABLE IF NOT EXISTS settings(
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL);

            CREATE TABLE IF NOT EXISTS blocker_allow(
                host TEXT PRIMARY KEY,
                added_at INTEGER NOT NULL);

            CREATE TABLE IF NOT EXISTS site_settings(
                origin TEXT PRIMARY KEY,
                zoom REAL NOT NULL DEFAULT 1.0,
                dark INTEGER NOT NULL DEFAULT 0);

            CREATE TABLE IF NOT EXISTS notes(
                id INTEGER PRIMARY KEY,
                url TEXT NOT NULL DEFAULT '',
                title TEXT NOT NULL DEFAULT '',
                body TEXT NOT NULL DEFAULT '',
                created_at INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_notes_time ON notes(created_at DESC);

            CREATE TABLE IF NOT EXISTS recently_closed(
                id INTEGER PRIMARY KEY,
                url TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                closed_at INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_closed_time ON recently_closed(closed_at DESC);

            CREATE TABLE IF NOT EXISTS site_permissions(
                origin TEXT NOT NULL,
                kind TEXT NOT NULL,
                allowed INTEGER NOT NULL DEFAULT 0,
                updated_at INTEGER NOT NULL,
                PRIMARY KEY(origin, kind));

            CREATE TABLE IF NOT EXISTS workspaces(
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL UNIQUE,
                tabs_json TEXT NOT NULL,
                tab_count INTEGER NOT NULL DEFAULT 0,
                created_at INTEGER NOT NULL);

            CREATE TABLE IF NOT EXISTS reading_items(
                id INTEGER PRIMARY KEY,
                url TEXT NOT NULL UNIQUE,
                title TEXT NOT NULL,
                html TEXT NOT NULL,
                excerpt TEXT NOT NULL DEFAULT '',
                created_at INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_reading_time ON reading_items(created_at DESC);
            """;
        cmd.ExecuteNonQuery();
        EnsureDownloadSchema(db);
        EnsureHistoryFts(db);
    }

    private static void EnsureDownloadSchema(SqliteConnection db)
    {
        try
        {
            using var check = db.CreateCommand();
            check.CommandText = "SELECT sha256 FROM downloads LIMIT 1";
            check.ExecuteScalar();
            return;
        }
        catch (SqliteException)
        {
            // Старая база без колонки sha256 — добавим ниже.
        }

        try
        {
            using var alter = db.CreateCommand();
            alter.CommandText = "ALTER TABLE downloads ADD COLUMN sha256 TEXT NOT NULL DEFAULT ''";
            alter.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // Параллельный запуск уже добавил колонку — ничего страшного.
        }
    }

    /// <summary>
    /// Создаёт FTS5-индекс по истории и триггеры синхронизации. Если сборка SQLite
    /// не поддерживает FTS5, индекс не создаётся, а поиск работает через LIKE.
    /// </summary>
    private void EnsureHistoryFts(SqliteConnection db)
    {
        _historyFtsReady = false;
        try
        {
            using var tx = db.BeginTransaction();

            using (var cmd = db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE VIRTUAL TABLE IF NOT EXISTS history_fts USING fts5(
                        title, url,
                        content='history',
                        content_rowid='id',
                        tokenize='unicode61 remove_diacritics 2');

                    CREATE TRIGGER IF NOT EXISTS history_fts_ai AFTER INSERT ON history BEGIN
                        INSERT INTO history_fts(rowid, title, url) VALUES (new.id, new.title, new.url);
                    END;

                    CREATE TRIGGER IF NOT EXISTS history_fts_ad AFTER DELETE ON history BEGIN
                        INSERT INTO history_fts(history_fts, rowid, title, url)
                        VALUES('delete', old.id, old.title, old.url);
                    END;

                    CREATE TRIGGER IF NOT EXISTS history_fts_au AFTER UPDATE OF title, url ON history BEGIN
                        INSERT INTO history_fts(history_fts, rowid, title, url)
                        VALUES('delete', old.id, old.title, old.url);
                        INSERT INTO history_fts(rowid, title, url) VALUES (new.id, new.title, new.url);
                    END;
                    """;
                cmd.ExecuteNonQuery();
            }

            // Первичное наполнение индекса существующими записями (один раз при миграции).
            string? marker;
            using (var check = db.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT value FROM settings WHERE key = 'schema.history_fts'";
                marker = check.ExecuteScalar() as string;
            }

            if (marker != "1")
            {
                using var rebuild = db.CreateCommand();
                rebuild.Transaction = tx;
                rebuild.CommandText = """
                    INSERT INTO history_fts(history_fts) VALUES('rebuild');
                    INSERT INTO settings(key, value) VALUES('schema.history_fts', '1')
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                    """;
                rebuild.ExecuteNonQuery();
            }

            tx.Commit();
            _historyFtsReady = true;
        }
        catch (SqliteException)
        {
            _historyFtsReady = false;
            // Если таблица не создалась, триггеров тоже быть не должно.
            try
            {
                using var cleanup = db.CreateCommand();
                cleanup.CommandText = """
                    DROP TRIGGER IF EXISTS history_fts_ai;
                    DROP TRIGGER IF EXISTS history_fts_ad;
                    DROP TRIGGER IF EXISTS history_fts_au;
                    """;
                cleanup.ExecuteNonQuery();
            }
            catch (SqliteException) { }
        }
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---------- история ----------

    public void AddVisit(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO history(url, title, visited_at, visits) VALUES($u, $t, $ts, 1)
            ON CONFLICT(url) DO UPDATE SET
                title = CASE WHEN excluded.title <> '' THEN excluded.title ELSE history.title END,
                visited_at = excluded.visited_at,
                visits = history.visits + 1;
            """;
        cmd.Parameters.AddWithValue("$u", url);
        cmd.Parameters.AddWithValue("$t", title ?? "");
        cmd.Parameters.AddWithValue("$ts", Now());
        cmd.ExecuteNonQuery();
    }

    public void UpdateTitle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(title)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE history SET title = $t WHERE url = $u";
        cmd.Parameters.AddWithValue("$t", title);
        cmd.Parameters.AddWithValue("$u", url);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<HistoryEntry> History(string query = "", int limit = 200)
    {
        using var db = Open();
        if (string.IsNullOrWhiteSpace(query))
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT url, title, visited_at, visits FROM history ORDER BY visited_at DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", limit);
            return ReadHistory(cmd);
        }

        var ftsQuery = BuildFtsQuery(query);
        if (_historyFtsReady && ftsQuery.Length > 0)
        {
            try
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    SELECT h.url, h.title, h.visited_at, h.visits
                    FROM history_fts
                    JOIN history h ON h.id = history_fts.rowid
                    WHERE history_fts MATCH $q
                    ORDER BY bm25(history_fts), h.visits DESC, h.visited_at DESC
                    LIMIT $n
                    """;
                cmd.Parameters.AddWithValue("$q", ftsQuery);
                cmd.Parameters.AddWithValue("$n", limit);
                var found = ReadHistory(cmd);
                if (found.Count > 0) return found;
            }
            catch (SqliteException)
            {
                // Повреждённый или недоступный индекс — уходим в LIKE-поиск ниже.
            }
        }

        var escaped = query.Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        using var like = db.CreateCommand();
        like.CommandText = """
            SELECT url, title, visited_at, visits FROM history
            WHERE title LIKE $q ESCAPE '\' OR url LIKE $q ESCAPE '\'
            ORDER BY visits DESC, visited_at DESC LIMIT $n
            """;
        like.Parameters.AddWithValue("$q", "%" + escaped + "%");
        like.Parameters.AddWithValue("$n", limit);
        return ReadHistory(like);
    }

    private static List<HistoryEntry> ReadHistory(SqliteCommand cmd)
    {
        var result = new List<HistoryEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new HistoryEntry(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt32(3)));
        return result;
    }

    /// <summary>
    /// Превращает пользовательский ввод в безопасный запрос FTS5: только буквы и цифры
    /// становятся токенами в кавычках с префиксным «*», операторы FTS не попадают в запрос.
    /// </summary>
    private static string BuildFtsQuery(string query)
    {
        const int maxTokens = 8;
        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (var ch in query)
        {
            if (char.IsLetterOrDigit(ch))
            {
                current.Append(ch);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
                if (tokens.Count >= maxTokens) break;
            }
        }
        if (current.Length > 0 && tokens.Count < maxTokens) tokens.Add(current.ToString());
        if (tokens.Count == 0) return "";
        return string.Join(" AND ", tokens.Select(t => "\"" + t + "\"*"));
    }

    public IReadOnlyList<TopSite> TopSites(int limit = 8)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT url, title, visits FROM history
            WHERE url LIKE 'http%'
            GROUP BY url ORDER BY visits DESC, visited_at DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$n", limit);

        var result = new List<TopSite>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new TopSite(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        return result;
    }

    public void ClearHistory()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM history";
        cmd.ExecuteNonQuery();
    }

    // ---------- закладки ----------

    public IReadOnlyList<BookmarkEntry> Bookmarks()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, url, title, created_at FROM bookmarks ORDER BY created_at DESC";
        var result = new List<BookmarkEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new BookmarkEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
        return result;
    }

    public bool IsBookmarked(string url)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM bookmarks WHERE url = $u LIMIT 1";
        cmd.Parameters.AddWithValue("$u", url);
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>Возвращает true, если закладка добавлена, false — если удалена.</summary>
    public bool ToggleBookmark(string url, string title)
    {
        using var db = Open();
        if (IsBookmarked(url))
        {
            using var del = db.CreateCommand();
            del.CommandText = "DELETE FROM bookmarks WHERE url = $u";
            del.Parameters.AddWithValue("$u", url);
            del.ExecuteNonQuery();
            return false;
        }

        using var add = db.CreateCommand();
        add.CommandText = "INSERT INTO bookmarks(url, title, created_at) VALUES($u, $t, $ts)";
        add.Parameters.AddWithValue("$u", url);
        add.Parameters.AddWithValue("$t", title ?? "");
        add.Parameters.AddWithValue("$ts", Now());
        add.ExecuteNonQuery();
        return true;
    }

    public void AddBookmark(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO bookmarks(url, title, created_at) VALUES($u, $t, $ts)
            ON CONFLICT(url) DO UPDATE SET title = excluded.title
            """;
        cmd.Parameters.AddWithValue("$u", url);
        cmd.Parameters.AddWithValue("$t", title ?? "");
        cmd.Parameters.AddWithValue("$ts", Now());
        cmd.ExecuteNonQuery();
    }

    public void RemoveBookmark(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM bookmarks WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    // ---------- недавно закрытые вкладки ----------

    public void AddClosedTab(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO recently_closed(url, title, closed_at) VALUES($u, $t, $ts);
            DELETE FROM recently_closed WHERE id NOT IN (
                SELECT id FROM recently_closed ORDER BY closed_at DESC, id DESC LIMIT 50);
            """;
        cmd.Parameters.AddWithValue("$u", url);
        cmd.Parameters.AddWithValue("$t", title ?? "");
        cmd.Parameters.AddWithValue("$ts", Now());
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ClosedTabEntry> RecentlyClosed(int limit = 20)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, url, title, closed_at FROM recently_closed ORDER BY closed_at DESC, id DESC LIMIT $n";
        cmd.Parameters.AddWithValue("$n", limit);
        var result = new List<ClosedTabEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new ClosedTabEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
        return result;
    }

    public void RemoveClosedTab(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM recently_closed WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void RemoveHistory(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM history WHERE url = $u";
        cmd.Parameters.AddWithValue("$u", url);
        cmd.ExecuteNonQuery();
    }

    public int RemoveHistorySite(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return 0;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            DELETE FROM history
            WHERE lower(url) LIKE 'http://' || lower($h) || '/%'
               OR lower(url) LIKE 'https://' || lower($h) || '/%'
               OR lower(url) = 'http://' || lower($h)
               OR lower(url) = 'https://' || lower($h);
            """;
        cmd.Parameters.AddWithValue("$h", host.Trim());
        return cmd.ExecuteNonQuery();
    }

    // ---------- разрешения сайтов ----------

    public bool? GetPermission(string origin, string kind)
    {
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(kind)) return null;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT allowed FROM site_permissions WHERE origin = $o AND kind = $k LIMIT 1";
        cmd.Parameters.AddWithValue("$o", origin.ToLowerInvariant());
        cmd.Parameters.AddWithValue("$k", kind);
        var value = cmd.ExecuteScalar();
        return value is null ? null : Convert.ToInt64(value) != 0;
    }

    public void SetPermission(string origin, string kind, bool allowed)
    {
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(kind)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO site_permissions(origin, kind, allowed, updated_at) VALUES($o, $k, $a, $ts)
            ON CONFLICT(origin, kind) DO UPDATE SET allowed = excluded.allowed, updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$o", origin.ToLowerInvariant());
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$a", allowed ? 1 : 0);
        cmd.Parameters.AddWithValue("$ts", Now());
        cmd.ExecuteNonQuery();
    }

    public void ClearPermissions()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM site_permissions";
        cmd.ExecuteNonQuery();
    }

    public int PermissionCount()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM site_permissions";
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
    }

    public IReadOnlyList<SitePermissionEntry> Permissions()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT origin, kind, allowed, updated_at FROM site_permissions ORDER BY origin, kind";
        var result = new List<SitePermissionEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new SitePermissionEntry(reader.GetString(0), reader.GetString(1),
                reader.GetInt64(2) != 0, reader.GetInt64(3)));
        return result;
    }

    public void RemovePermission(string origin, string kind)
    {
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(kind)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM site_permissions WHERE origin = $o AND kind = $k";
        cmd.Parameters.AddWithValue("$o", origin.ToLowerInvariant());
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.ExecuteNonQuery();
    }

    // ---------- рабочие пространства ----------

    public IReadOnlyList<WorkspaceEntry> Workspaces()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, name, tabs_json, tab_count, created_at FROM workspaces ORDER BY created_at DESC, id DESC";
        var result = new List<WorkspaceEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new WorkspaceEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                (int)reader.GetInt64(3), reader.GetInt64(4)));
        return result;
    }

    public WorkspaceEntry? Workspace(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, name, tabs_json, tab_count, created_at FROM workspaces WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new WorkspaceEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
            (int)reader.GetInt64(3), reader.GetInt64(4));
    }

    public long SaveWorkspace(string name, string tabsJson, int tabCount)
    {
        var cleanName = (name ?? "").Trim();
        if (cleanName.Length == 0) throw new ArgumentException("Пустое имя пространства.", nameof(name));
        if (cleanName.Length > 60) cleanName = cleanName[..60];
        if (string.IsNullOrEmpty(tabsJson)) throw new ArgumentException("Пустой список вкладок.", nameof(tabsJson));
        var count = Math.Clamp(tabCount, 0, 10_000);

        using var db = Open();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO workspaces(name, tabs_json, tab_count, created_at) VALUES($n, $j, $c, $ts)
                ON CONFLICT(name) DO UPDATE SET
                    tabs_json = excluded.tabs_json,
                    tab_count = excluded.tab_count,
                    created_at = excluded.created_at;
                """;
            cmd.Parameters.AddWithValue("$n", cleanName);
            cmd.Parameters.AddWithValue("$j", tabsJson);
            cmd.Parameters.AddWithValue("$c", count);
            cmd.Parameters.AddWithValue("$ts", Now());
            cmd.ExecuteNonQuery();
        }

        using var find = db.CreateCommand();
        find.CommandText = "SELECT id FROM workspaces WHERE name = $n LIMIT 1";
        find.Parameters.AddWithValue("$n", cleanName);
        return Convert.ToInt64(find.ExecuteScalar() ?? 0L);
    }

    public void RemoveWorkspace(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM workspaces WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    // ---------- библиотека чтения ----------

    public IReadOnlyList<ReadingItemEntry> ReadingItems()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, url, title, excerpt, created_at FROM reading_items ORDER BY created_at DESC, id DESC LIMIT 500";
        var result = new List<ReadingItemEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new ReadingItemEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetInt64(4)));
        return result;
    }

    public ReadingItemContent? ReadingItem(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, url, title, html, excerpt, created_at FROM reading_items WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new ReadingItemContent(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetInt64(5));
    }

    public long SaveReadingItem(string url, string title, string html, string excerpt)
    {
        var cleanUrl = (url ?? "").Trim();
        if (cleanUrl.Length == 0 || cleanUrl.Length > 4000 || !IsSafeBackupUrl(cleanUrl))
            throw new ArgumentException("Недопустимый адрес статьи.", nameof(url));
        if (string.IsNullOrWhiteSpace(html))
            throw new ArgumentException("Пустой текст статьи.", nameof(html));

        var cleanTitle = Truncate(string.IsNullOrWhiteSpace(title) ? cleanUrl : title.Trim(), 500);
        var cleanHtml = Truncate(html, 800_000);
        var cleanExcerpt = Truncate((excerpt ?? "").Trim(), 500);

        using var db = Open();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO reading_items(url, title, html, excerpt, created_at) VALUES($u, $t, $h, $e, $ts)
                ON CONFLICT(url) DO UPDATE SET
                    title = excluded.title,
                    html = excluded.html,
                    excerpt = excluded.excerpt,
                    created_at = excluded.created_at;
                """;
            cmd.Parameters.AddWithValue("$u", cleanUrl);
            cmd.Parameters.AddWithValue("$t", cleanTitle);
            cmd.Parameters.AddWithValue("$h", cleanHtml);
            cmd.Parameters.AddWithValue("$e", cleanExcerpt);
            cmd.Parameters.AddWithValue("$ts", Now());
            cmd.ExecuteNonQuery();
        }

        using var find = db.CreateCommand();
        find.CommandText = "SELECT id FROM reading_items WHERE url = $u LIMIT 1";
        find.Parameters.AddWithValue("$u", cleanUrl);
        return Convert.ToInt64(find.ExecuteScalar() ?? 0L);
    }

    public void RemoveReadingItem(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM reading_items WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void ClearReadingItems()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM reading_items";
        cmd.ExecuteNonQuery();
    }

    // ---------- заметки / коллекции ----------

    public IReadOnlyList<NoteEntry> Notes()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, url, title, body, created_at FROM notes ORDER BY created_at DESC, id DESC";
        var result = new List<NoteEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new NoteEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetInt64(4)));
        return result;
    }

    public long AddNote(string url, string title, string body)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO notes(url, title, body, created_at) VALUES($u, $t, $b, $ts); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$u", url ?? "");
        cmd.Parameters.AddWithValue("$t", title ?? "");
        cmd.Parameters.AddWithValue("$b", body ?? "");
        cmd.Parameters.AddWithValue("$ts", Now());
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    public void UpdateNote(long id, string title, string body)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE notes SET title = $t, body = $b WHERE id = $id";
        cmd.Parameters.AddWithValue("$t", title ?? "");
        cmd.Parameters.AddWithValue("$b", body ?? "");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void RemoveNote(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM notes WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    // ---------- загрузки ----------

    public long AddDownload(string url, string path)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO downloads(url, path, started_at) VALUES($u, $p, $ts); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$u", url ?? "");
        cmd.Parameters.AddWithValue("$p", path ?? "");
        cmd.Parameters.AddWithValue("$ts", Now());
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    public void UpdateDownload(long id, long received, long total, string state)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE downloads SET received = $r, total = $t, state = $s WHERE id = $id";
        cmd.Parameters.AddWithValue("$r", received);
        cmd.Parameters.AddWithValue("$t", total);
        cmd.Parameters.AddWithValue("$s", state);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetDownloadChecksum(long id, string sha256)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE downloads SET sha256 = $s WHERE id = $id";
        cmd.Parameters.AddWithValue("$s", (sha256 ?? "").Trim().ToLowerInvariant());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<DownloadEntry> Downloads()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, url, path, total, received, state, started_at, sha256 FROM downloads ORDER BY started_at DESC LIMIT 100";
        var result = new List<DownloadEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new DownloadEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.GetString(5), reader.GetInt64(6), reader.GetString(7)));
        return result;
    }

    public void RemoveDownload(long id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM downloads WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void ClearDownloads()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM downloads";
        cmd.ExecuteNonQuery();
    }

    // ---------- настройки ----------

    private string SettingsCacheKey(string key) => _cacheRoot + "\0" + key;

    public string Get(string key, string fallback = "")
    {
        var cacheKey = SettingsCacheKey(key);
        if (SettingsCache.TryGetValue(cacheKey, out var cached)) return cached;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        var result = cmd.ExecuteScalar() as string;
        if (result is null) return fallback;
        SettingsCache[cacheKey] = result;
        return result;
    }

    public void Set(string key, string value)
    {
        var clean = value ?? "";
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", clean);
        cmd.ExecuteNonQuery();
        SettingsCache[SettingsCacheKey(key)] = clean;
    }

    // ---------- зум по сайту ----------

    public double GetZoom(string origin)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT zoom FROM site_settings WHERE origin = $o";
        cmd.Parameters.AddWithValue("$o", origin);
        var value = cmd.ExecuteScalar();
        return value is double d ? d : 1.0;
    }

    public void SetZoom(string origin, double zoom)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO site_settings(origin, zoom) VALUES($o, $z)
            ON CONFLICT(origin) DO UPDATE SET zoom = excluded.zoom
            """;
        cmd.Parameters.AddWithValue("$o", origin);
        cmd.Parameters.AddWithValue("$z", zoom);
        cmd.ExecuteNonQuery();
    }

    // ---------- блокировщик ----------

    public bool IsAllowedHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM blocker_allow WHERE host = $h LIMIT 1";
        cmd.Parameters.AddWithValue("$h", host.ToLowerInvariant());
        return cmd.ExecuteScalar() is not null;
    }

    public void SetAllowedHost(string host, bool allowed)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        if (allowed)
        {
            cmd.CommandText = "INSERT INTO blocker_allow(host, added_at) VALUES($h, $ts) ON CONFLICT(host) DO NOTHING";
            cmd.Parameters.AddWithValue("$ts", Now());
        }
        else
        {
            cmd.CommandText = "DELETE FROM blocker_allow WHERE host = $h";
        }
        cmd.Parameters.AddWithValue("$h", host.ToLowerInvariant());
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<string> AllowedHosts()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT host FROM blocker_allow ORDER BY host";
        var result = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    // ---------- резервная копия пользовательских данных ----------

    private static readonly JsonSerializerOptions BackupJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>История, закладки и заметки в одном JSON (без cookie, паролей и настроек).</summary>
    public string ExportJson()
    {
        var payload = new BackupFile(
            "soyka-backup", 1, Now(),
            History("", 100_000).Select(h => new BackupHistory(h.Url, h.Title, h.VisitedAt, h.Visits)).ToList(),
            Bookmarks().Select(b => new BackupBookmark(b.Url, b.Title, b.CreatedAt)).ToList(),
            Notes().Select(n => new BackupNote(n.Url, n.Title, n.Body, n.CreatedAt)).ToList());
        return JsonSerializer.Serialize(payload, BackupJson);
    }

    /// <summary>Импорт резервной копии: только http/https-ссылки, с ограничениями размеров и дедупликацией заметок.</summary>
    public BackupImportResult ImportJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Пустой файл резервной копии.");
        if (json.Length > 25_000_000) throw new InvalidDataException("Файл резервной копии слишком большой (больше 25 МБ).");

        BackupFile? data;
        try
        {
            data = JsonSerializer.Deserialize<BackupFile>(json, BackupJson);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Повреждённый JSON: " + ex.Message);
        }

        if (data is null
            || !string.Equals(data.Format, "soyka-backup", StringComparison.OrdinalIgnoreCase)
            || data.Version != 1)
            throw new InvalidDataException("Это не резервная копия Сойки или неподдерживаемая версия.");

        var history = data.History ?? new List<BackupHistory>();
        var bookmarks = data.Bookmarks ?? new List<BackupBookmark>();
        var notes = data.Notes ?? new List<BackupNote>();
        if (history.Count + bookmarks.Count + notes.Count > 200_000)
            throw new InvalidDataException("Слишком много записей в резервной копии.");

        int historyCount = 0, bookmarkCount = 0, noteCount = 0, skipped = 0;
        var now = Now();
        using var db = Open();
        using var tx = db.BeginTransaction();

        using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO history(url, title, visited_at, visits) VALUES($u, $t, $v, $n)
                ON CONFLICT(url) DO UPDATE SET
                    title = CASE WHEN excluded.title <> '' THEN excluded.title ELSE history.title END,
                    visited_at = MAX(history.visited_at, excluded.visited_at),
                    visits = MAX(history.visits, excluded.visits);
                """;
            var pu = cmd.Parameters.Add("$u", SqliteType.Text);
            var pt = cmd.Parameters.Add("$t", SqliteType.Text);
            var pv = cmd.Parameters.Add("$v", SqliteType.Integer);
            var pn = cmd.Parameters.Add("$n", SqliteType.Integer);
            foreach (var item in history)
            {
                if (item is null || !IsSafeBackupUrl(item.Url) || item.Url.Length > 4000) { skipped++; continue; }
                pu.Value = item.Url.Trim();
                pt.Value = Truncate(item.Title, 500);
                pv.Value = item.VisitedAt > 0 ? item.VisitedAt : now;
                pn.Value = Math.Clamp(item.Visits <= 0 ? 1 : item.Visits, 1, 1_000_000);
                cmd.ExecuteNonQuery();
                historyCount++;
            }
        }

        using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO bookmarks(url, title, created_at) VALUES($u, $t, $ts)
                ON CONFLICT(url) DO UPDATE SET
                    title = CASE WHEN excluded.title <> '' THEN excluded.title ELSE bookmarks.title END;
                """;
            var pu = cmd.Parameters.Add("$u", SqliteType.Text);
            var pt = cmd.Parameters.Add("$t", SqliteType.Text);
            var pts = cmd.Parameters.Add("$ts", SqliteType.Integer);
            foreach (var item in bookmarks)
            {
                if (item is null || !IsSafeBackupUrl(item.Url) || item.Url.Length > 4000) { skipped++; continue; }
                pu.Value = item.Url.Trim();
                pt.Value = Truncate(item.Title, 500);
                pts.Value = item.CreatedAt > 0 ? item.CreatedAt : now;
                cmd.ExecuteNonQuery();
                bookmarkCount++;
            }
        }

        using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO notes(url, title, body, created_at)
                SELECT $u, $t, $b, $ts
                WHERE NOT EXISTS (SELECT 1 FROM notes WHERE url = $u AND title = $t AND body = $b);
                """;
            var pu = cmd.Parameters.Add("$u", SqliteType.Text);
            var pt = cmd.Parameters.Add("$t", SqliteType.Text);
            var pb = cmd.Parameters.Add("$b", SqliteType.Text);
            var pts = cmd.Parameters.Add("$ts", SqliteType.Integer);
            foreach (var item in notes)
            {
                if (item is null) { skipped++; continue; }
                var url = item.Url ?? "";
                if (url.Length > 0 && (!IsSafeBackupUrl(url) || url.Length > 4000)) { skipped++; continue; }
                pu.Value = url.Trim();
                pt.Value = Truncate(item.Title, 300);
                pb.Value = Truncate(item.Body, 100_000);
                pts.Value = item.CreatedAt > 0 ? item.CreatedAt : now;
                var inserted = cmd.ExecuteNonQuery();
                if (inserted > 0) noteCount++;
                else skipped++;
            }
        }

        tx.Commit();
        return new BackupImportResult(historyCount, bookmarkCount, noteCount, skipped);
    }

    private static bool IsSafeBackupUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https";

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= max ? value : value[..max];
    }

    public static string FormatTime(long unixSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
}
