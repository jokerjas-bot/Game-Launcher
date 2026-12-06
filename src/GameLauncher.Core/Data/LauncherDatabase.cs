using GameLauncher.Core.Services;
using Microsoft.Data.Sqlite;

namespace GameLauncher.Core.Data;

/// <summary>Was der Nutzer zu einem Spiel festgelegt hat.</summary>
/// <param name="IsHidden">Null bedeutet: nie festgelegt, es gilt der Normalfall für die Art des Eintrags.</param>
/// <param name="CustomCover">Dateiname des eigenen Covers.</param>
/// <param name="UsesController">Eigene Festlegung für den Konsolenmodus; null folgt der Angabe des Stores.</param>
public sealed record GameState(bool IsFavorite = false, bool? IsHidden = null, string? CustomCover = null, bool? UsesController = null);

/// <summary>Ein von Hand hinzugefügtes Spiel.</summary>
public sealed record ManualGame(string Id, string Title, string ExecutablePath, string Arguments);

/// <summary>Gesamte erfasste Spielzeit eines Spiels.</summary>
public sealed record PlaytimeTotal(TimeSpan Total, DateTimeOffset LastPlayed);

/// <summary>Eine erfasste Sitzung.</summary>
public sealed record PlaySession(DateTimeOffset StartedAt, DateTimeOffset EndedAt)
{
    public TimeSpan Duration => EndedAt - StartedAt;
}

/// <summary>
/// Lokale SQLite-Datenbank. Alle Zugriffe sind kurz und laufen nacheinander über eine Verbindung,
/// sie dürfen also von jedem Thread kommen.
/// </summary>
public sealed class LauncherDatabase : IDisposable
{
    private const int SchemaVersion = 2;

    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    private LauncherDatabase(SqliteConnection connection) => _connection = connection;

    /// <summary>
    /// Öffnet die Datenbank oder legt sie an. Eine beschädigte Datei wird beiseitegelegt, damit der Launcher
    /// trotzdem startet; <paramref name="wasReset"/> meldet diesen Fall.
    /// </summary>
    public static LauncherDatabase Open(string file, out bool wasReset)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        wasReset = false;
        try
        {
            return OpenCore(file);
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26) // SQLITE_CORRUPT, SQLITE_NOTADB
        {
            Log.Error("Datenbank beschädigt, es wird eine neue angelegt", e);
            foreach (var suffix in new[] { "-wal", "-shm" })
            {
                File.Delete(file + suffix);
            }

            File.Move(file, $"{file}.defekt-{DateTime.Now:yyyyMMdd-HHmmss}");
            wasReset = true;
            return OpenCore(file);
        }
    }

    private static LauncherDatabase OpenCore(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        try
        {
            connection.Open();
            var database = new LauncherDatabase(connection);
            database.Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
            database.Migrate();
            return database;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void Migrate()
    {
        var version = Query("PRAGMA user_version", r => r.GetInt32(0)).Single();
        if (version >= SchemaVersion)
        {
            return;
        }

        if (version < 1)
        {
            CreateTables();
        }

        if (version < 2)
        {
            Execute($"""
                BEGIN;
                ALTER TABLE game_state ADD COLUMN uses_controller INTEGER;
                PRAGMA user_version = {SchemaVersion};
                COMMIT;
                """);
        }
    }

    private void CreateTables()
    {
        Execute("""
            BEGIN;
            CREATE TABLE game_state (
                game_key     TEXT PRIMARY KEY,
                is_favorite  INTEGER NOT NULL DEFAULT 0,
                is_hidden    INTEGER,
                custom_cover TEXT
            );
            CREATE TABLE sessions (
                id         INTEGER PRIMARY KEY,
                game_key   TEXT NOT NULL,
                title      TEXT NOT NULL,
                started_at INTEGER NOT NULL,
                ended_at   INTEGER NOT NULL
            );
            CREATE INDEX sessions_by_game ON sessions (game_key);
            CREATE TABLE manual_games (
                id         TEXT PRIMARY KEY,
                title      TEXT NOT NULL,
                executable TEXT NOT NULL,
                arguments  TEXT NOT NULL
            );
            CREATE TABLE settings (
                name  TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            PRAGMA user_version = 1;
            COMMIT;
            """);
    }

    public IReadOnlyDictionary<string, GameState> LoadGameStates() => Query(
        "SELECT game_key, is_favorite, is_hidden, custom_cover, uses_controller FROM game_state",
        r => (Key: r.GetString(0), State: new GameState(
            r.GetBoolean(1), r.IsDBNull(2) ? null : r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetBoolean(4))))
        .ToDictionary(row => row.Key, row => row.State);

    public void SaveGameState(string gameKey, GameState state) => Execute(
        """
        INSERT INTO game_state (game_key, is_favorite, is_hidden, custom_cover, uses_controller)
        VALUES ($key, $favorite, $hidden, $cover, $controller)
        ON CONFLICT (game_key) DO UPDATE SET
            is_favorite = excluded.is_favorite, is_hidden = excluded.is_hidden, custom_cover = excluded.custom_cover,
            uses_controller = excluded.uses_controller
        """,
        ("$key", gameKey), ("$favorite", state.IsFavorite), ("$hidden", state.IsHidden), ("$cover", state.CustomCover),
        ("$controller", state.UsesController));

    /// <returns>Nummer der Sitzung für <see cref="ExtendSession"/>.</returns>
    public long AddSession(string gameKey, string title, DateTimeOffset startedAt, DateTimeOffset endedAt) => Query(
        "INSERT INTO sessions (game_key, title, started_at, ended_at) VALUES ($key, $title, $start, $end) RETURNING id",
        r => r.GetInt64(0),
        ("$key", gameKey), ("$title", title), ("$start", startedAt.ToUnixTimeSeconds()), ("$end", endedAt.ToUnixTimeSeconds()))
        .Single();

    public void ExtendSession(long id, DateTimeOffset endedAt) => Execute(
        "UPDATE sessions SET ended_at = $end WHERE id = $id", ("$end", endedAt.ToUnixTimeSeconds()), ("$id", id));

    public IReadOnlyDictionary<string, PlaytimeTotal> LoadPlaytimes() => Query(
        "SELECT game_key, SUM(ended_at - started_at), MAX(ended_at) FROM sessions GROUP BY game_key",
        r => (Key: r.GetString(0), Total: new PlaytimeTotal(
            TimeSpan.FromSeconds(r.GetInt64(1)), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2)))))
        .ToDictionary(row => row.Key, row => row.Total);

    /// <summary>Alle Sitzungen eines Spiels, neueste zuerst.</summary>
    public IReadOnlyList<PlaySession> LoadSessions(string gameKey) => Query(
        "SELECT started_at, ended_at FROM sessions WHERE game_key = $key ORDER BY started_at DESC",
        r => new PlaySession(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1))),
        ("$key", gameKey));

    public IReadOnlyList<ManualGame> LoadManualGames() => Query(
        "SELECT id, title, executable, arguments FROM manual_games",
        r => new ManualGame(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));

    public void SaveManualGame(ManualGame game) => Execute(
        """
        INSERT INTO manual_games (id, title, executable, arguments) VALUES ($id, $title, $exe, $args)
        ON CONFLICT (id) DO UPDATE SET title = excluded.title, executable = excluded.executable, arguments = excluded.arguments
        """,
        ("$id", game.Id), ("$title", game.Title), ("$exe", game.ExecutablePath), ("$args", game.Arguments));

    public void DeleteManualGame(string id) => Execute("DELETE FROM manual_games WHERE id = $id", ("$id", id));

    public string? GetSetting(string name) =>
        Query("SELECT value FROM settings WHERE name = $name", r => r.GetString(0), ("$name", name)).FirstOrDefault();

    /// <summary>Null löscht die Einstellung, es gilt dann wieder der Standardwert.</summary>
    public void SetSetting(string name, string? value)
    {
        if (value is null)
        {
            Execute("DELETE FROM settings WHERE name = $name", ("$name", name));
        }
        else
        {
            Execute(
                "INSERT INTO settings (name, value) VALUES ($name, $value) ON CONFLICT (name) DO UPDATE SET value = excluded.value",
                ("$name", name), ("$value", value));
        }
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        lock (_gate)
        {
            using var command = CreateCommand(sql, parameters);
            command.ExecuteNonQuery();
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object? Value)[] parameters)
    {
        lock (_gate)
        {
            using var command = CreateCommand(sql, parameters);
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read())
            {
                rows.Add(read(reader));
            }

            return rows;
        }
    }

    private SqliteCommand CreateCommand(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    /// <summary>Kopiert die ganze Datenbank in eine Datei, auch während der Launcher sie benutzt.</summary>
    public void BackupTo(string file)
    {
        lock (_gate)
        {
            using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
            target.Open();
            _connection.BackupDatabase(target);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Dispose();
        }
    }
}
