namespace GameLauncher.Core.Models;

/// <summary>Art des Eintrags. Nur <see cref="Game"/> wird standardmäßig in der Bibliothek gezeigt.</summary>
public enum EntryKind
{
    Game,

    /// <summary>Programme und Werkzeuge, z. B. Blender oder Dedicated Server.</summary>
    Software,
}

/// <summary>Ein installiertes Spiel, unabhängig davon, aus welchem Store es stammt.</summary>
public sealed record Game
{
    /// <summary>Kennung des zuständigen Providers, z. B. "steam".</summary>
    public required string ProviderId { get; init; }

    /// <summary>Kennung des Spiels innerhalb des Stores, z. B. die Steam-AppID.</summary>
    public required string StoreId { get; init; }

    public required string Title { get; init; }

    public required string InstallDirectory { get; init; }

    public EntryKind Kind { get; init; } = EntryKind.Game;

    public DateTimeOffset? LastPlayed { get; init; }

    /// <summary>Der Store-Client hat ein ausstehendes Update gemeldet.</summary>
    public bool UpdatePending { get; init; }

    /// <summary>Programmdatei, deren Symbol als Ersatz für ein fehlendes Cover dient.</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>Eindeutige Prozessnamen laut Store, z. B. "VALORANT-Win64-Shipping.exe".</summary>
    public IReadOnlyList<string> ProcessNames { get; init; } = [];

    /// <summary>Im Spielordner gefundene Programmdateien. Ihre Namen können auch anderswo vorkommen.</summary>
    public IReadOnlyList<string> InstalledExecutables { get; init; } = [];

    /// <summary>Bereits auf dem PC vorhandene Cover, bestes zuerst.</summary>
    public IReadOnlyList<string> LocalCovers { get; init; } = [];

    /// <summary>Öffentliche Bildadressen für ein besseres oder fehlendes Cover, beste zuerst.</summary>
    public IReadOnlyList<Uri> RemoteCovers { get; init; } = [];

    public GameInfo Info { get; init; } = GameInfo.Empty;

    /// <summary>
    /// Schlüssel des eigentlichen Spiels, falls dieser Eintrag nur ein Starter dafür ist.
    /// Beispiel: VALORANT bei Epic startet lediglich den Riot Client.
    /// </summary>
    public string? StarterForKey { get; init; }

    /// <summary>Eindeutiger, dauerhaft stabiler Schlüssel über alle Stores hinweg.</summary>
    public string Key => $"{ProviderId}:{StoreId}";
}
