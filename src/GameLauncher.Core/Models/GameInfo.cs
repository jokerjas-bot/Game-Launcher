namespace GameLauncher.Core.Models;

/// <summary>Wie gut sich ein Spiel laut Store mit einem Controller spielen lässt.</summary>
public enum ControllerSupport
{
    /// <summary>Für manches, etwa Menüs oder Chat, braucht es noch Maus oder Tastatur.</summary>
    Partial,

    Full,
}

/// <summary>Zusatzangaben für die große Spielansicht. Jeder Store liefert nur, was er lokal bereithält.</summary>
public sealed record GameInfo
{
    public static readonly GameInfo Empty = new();

    public string? Developer { get; init; }

    public string? Publisher { get; init; }

    public DateTimeOffset? ReleaseDate { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>Zum Beispiel "Einzelspieler" oder "Koop".</summary>
    public IReadOnlyList<string> Modes { get; init; } = [];

    /// <summary>Null, wenn der Store nichts dazu sagt.</summary>
    public ControllerSupport? ControllerSupport { get; init; }

    /// <summary>Anteil positiver Bewertungen im Store in Prozent.</summary>
    public int? ReviewPercent { get; init; }

    public int? Metascore { get; init; }

    public string? Description { get; init; }

    /// <summary>Belegter Speicherplatz in Bytes laut Store.</summary>
    public long? InstallSize { get; init; }

    /// <summary>Gesamte Spielzeit laut Store, auch aus der Zeit vor diesem Launcher.</summary>
    public TimeSpan? StorePlaytime { get; init; }

    /// <summary>Bereits auf dem PC vorhandene Hintergrundbilder im Querformat, bestes zuerst.</summary>
    public IReadOnlyList<string> LocalBackgrounds { get; init; } = [];

    public IReadOnlyList<Uri> RemoteBackgrounds { get; init; } = [];

    /// <summary>Ergänzt fehlende Angaben. Größe und Spielzeit gelten nur für den eigenen Eintrag und bleiben unverändert.</summary>
    public GameInfo CompletedBy(GameInfo other) => this with
    {
        Developer = Developer ?? other.Developer,
        Publisher = Publisher ?? other.Publisher,
        ReleaseDate = ReleaseDate ?? other.ReleaseDate,
        Genres = Genres.Count > 0 ? Genres : other.Genres,
        Modes = Modes.Count > 0 ? Modes : other.Modes,
        ControllerSupport = ControllerSupport ?? other.ControllerSupport,
        ReviewPercent = ReviewPercent ?? other.ReviewPercent,
        Metascore = Metascore ?? other.Metascore,
        Description = Description ?? other.Description,
        LocalBackgrounds = [.. LocalBackgrounds, .. other.LocalBackgrounds],
        RemoteBackgrounds = [.. RemoteBackgrounds, .. other.RemoteBackgrounds],
    };
}
