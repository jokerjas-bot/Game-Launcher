using GameLauncher.Core.Data;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Services;

/// <summary>
/// Erfasst Spielzeit aus regelmäßigen Meldungen, welche Spiele gerade laufen. Laufende Sitzungen werden
/// zwischengespeichert, damit nach einem Absturz höchstens eine Minute fehlt.
/// </summary>
public sealed class PlaytimeTracker
{
    /// <summary>Kürzere Läufe sind meist nur abgebrochene Starts.</summary>
    public static readonly TimeSpan MinimumSession = TimeSpan.FromSeconds(20);

    /// <summary>Eine größere Lücke bedeutet: Der PC war im Ruhezustand. Diese Zeit zählt nicht.</summary>
    public static readonly TimeSpan MaximumGap = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);

    private readonly LauncherDatabase _database;
    private readonly Dictionary<string, PlaytimeTotal> _totals;
    private readonly Dictionary<string, Session> _active = [];
    private readonly object _gate = new();
    private DateTimeOffset? _lastUpdate;

    public PlaytimeTracker(LauncherDatabase database)
    {
        _database = database;
        _totals = new Dictionary<string, PlaytimeTotal>(database.LoadPlaytimes());
    }

    private sealed class Session(string title, DateTimeOffset startedAt)
    {
        public string Title { get; } = title;

        public DateTimeOffset StartedAt { get; } = startedAt;

        public DateTimeOffset LastSeen { get; set; } = startedAt;

        public DateTimeOffset SavedAt { get; set; }

        public long? Id { get; set; }

        public TimeSpan Duration => LastSeen - StartedAt;

        public bool Counts => Duration >= MinimumSession;
    }

    /// <summary>Meldet den aktuellen Stand. Nicht mehr aufgeführte Spiele gelten als beendet.</summary>
    public void Update(IReadOnlyCollection<Game> running, DateTimeOffset now)
    {
        lock (_gate)
        {
            var gap = now - (_lastUpdate ?? now);
            if (gap > MaximumGap || gap < TimeSpan.Zero)
            {
                FinishAll();
            }

            _lastUpdate = now;
            foreach (var key in _active.Keys.Except(running.Select(g => g.Key)).ToList())
            {
                Finish(key);
            }

            foreach (var game in running)
            {
                if (!_active.TryGetValue(game.Key, out var session))
                {
                    _active[game.Key] = new Session(game.Title, now);
                    continue;
                }

                session.LastSeen = now;
                if (session.Counts && now - session.SavedAt >= SaveInterval)
                {
                    Save(game.Key, session);
                }
            }
        }
    }

    /// <summary>Schließt alle laufenden Sitzungen ab, z. B. beim Beenden des Launchers.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            FinishAll();
        }
    }

    /// <summary>Gesamte Spielzeit einschließlich der laufenden Sitzung oder null, wenn noch nichts erfasst ist.</summary>
    public PlaytimeTotal? TotalOf(string gameKey)
    {
        lock (_gate)
        {
            var total = _totals.GetValueOrDefault(gameKey);
            return _active.TryGetValue(gameKey, out var session) && session.Counts ? Add(total, session) : total;
        }
    }

    private void FinishAll()
    {
        foreach (var key in _active.Keys.ToList())
        {
            Finish(key);
        }
    }

    private void Finish(string key)
    {
        _active.Remove(key, out var session);
        if (session is { Counts: true })
        {
            Save(key, session);
            _totals[key] = Add(_totals.GetValueOrDefault(key), session);
        }
    }

    private void Save(string key, Session session)
    {
        if (session.Id is { } id)
        {
            _database.ExtendSession(id, session.LastSeen);
        }
        else
        {
            session.Id = _database.AddSession(key, session.Title, session.StartedAt, session.LastSeen);
        }

        session.SavedAt = session.LastSeen;
    }

    private static PlaytimeTotal Add(PlaytimeTotal? total, Session session) =>
        new((total?.Total ?? TimeSpan.Zero) + session.Duration, session.LastSeen);
}
