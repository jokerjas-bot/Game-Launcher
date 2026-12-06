using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using GameLauncher.App.Imaging;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Manual;

namespace GameLauncher.App.ViewModels;

public enum PlayState
{
    Idle,
    Launching,
    Running,
    Stopping,
}

/// <summary>Eine Kachel der Bibliothek.</summary>
public sealed partial class GameTileViewModel(Game game, MainViewModel owner) : ObservableObject
{
    /// <summary>Darunter wirkt ein Cover auf der Kachel unscharf und wird durch eine größere Fassung ersetzt.</summary>
    private const int SharpCoverWidth = 600;

    /// <summary>Steigt mit jedem Neuladen oder Freigeben, damit ein älterer Ladevorgang nichts mehr überschreibt.</summary>
    private int _coverVersion;

    private bool _coverRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle), nameof(ShowUpdateBadge), nameof(IsHidden))]
    [NotifyPropertyChangedFor(nameof(UsesController), nameof(ControllerLabel), nameof(ControllerText))]
    private Game _game = game;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFavorite), nameof(IsHidden), nameof(HasCustomCover), nameof(FavoriteLabel), nameof(HiddenLabel))]
    [NotifyPropertyChangedFor(nameof(UsesController), nameof(ControllerLabel), nameof(ControllerText))]
    private GameState _userState = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private PlaytimeTotal? _playtime;

    [ObservableProperty]
    private ImageSource? _cover;

    /// <summary>Symbol der Spiel-EXE, falls es nirgends ein Cover gibt.</summary>
    [ObservableProperty]
    private ImageSource? _icon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(PlayLabel), nameof(MenuLabel), nameof(ShowUpdateBadge))]
    [NotifyPropertyChangedFor(nameof(CanPlay), nameof(CanStop), nameof(CanPlayOrStop), nameof(LaunchHint))]
    private PlayState _state;

    /// <summary>Zugriff des Kachelmenüs auf die Befehle.</summary>
    public MainViewModel Owner { get; } = owner;

    /// <summary>Zeitpunkt des letzten Startbefehls, um einen erfolglosen Start zu erkennen.</summary>
    public DateTime LaunchedAt { get; set; }

    /// <summary>Seit wann das Spiel läuft (UTC), für die Anzeige der laufenden Sitzung.</summary>
    public DateTime? RunningSince { get; set; }

    /// <summary>Zeitpunkt der Aufforderung zum Beenden.</summary>
    public DateTime StoppingSince { get; set; }

    public string Title => Game.Title;

    public string StoreName => Owner.StoreNameOf(Game);

    /// <summary>Was nach dem Startbefehl noch zu tun ist, z. B. ein Klick im Riot Client.</summary>
    public string? LaunchHint => State == PlayState.Launching ? Owner.LaunchHintFor(Game) : null;

    public bool CanPlay => State == PlayState.Idle;

    public bool CanStop => State == PlayState.Running && Owner.CanStopGame(Game);

    public bool CanPlayOrStop => CanPlay || CanStop;

    public bool ShowUpdateBadge => Game.UpdatePending && State == PlayState.Idle;

    public bool IsFavorite => UserState.IsFavorite;

    /// <summary>Programme und Server sind ausgeblendet, solange der Nutzer nichts anderes festlegt.</summary>
    public bool IsHidden => UserState.IsHidden ?? (Game.Kind == EntryKind.Software);

    public bool HasCustomCover => UserState.CustomCover is not null;

    public bool IsManual => Game.ProviderId == ManualProvider.ProviderId;

    public bool CanOpenInClient => Owner.CanOpenInClient(Game);

    /// <summary>Store-Seite, Dateien prüfen und Deinstallieren, bisher nur bei Steam.</summary>
    public bool CanManage => Owner.CanManage(Game);

    /// <summary>Ob das Spiel im Konsolenmodus erscheint: laut Store mit Controller spielbar oder vom Nutzer freigegeben.</summary>
    public bool UsesController => UserState.UsesController ?? Game.Info.ControllerSupport is not null;

    public string ControllerLabel => UsesController ? "Im Konsolenmodus ausblenden" : "Im Konsolenmodus zeigen";

    /// <summary>Angabe für die Spielseite; null, wenn weder Store noch Nutzer etwas festgelegt haben.</summary>
    public string? ControllerText => (UserState.UsesController, Game.Info.ControllerSupport) switch
    {
        (false, _) => "Im Konsolenmodus ausgeblendet",
        (_, ControllerSupport.Full) => "Voll unterstützt",
        (_, ControllerSupport.Partial) => "Teilweise unterstützt",
        (true, null) => "Von dir freigegeben",
        _ => null,
    };

    public string FavoriteLabel => IsFavorite ? "Aus Favoriten entfernen" : "Zu Favoriten hinzufügen";

    public string HiddenLabel => IsHidden ? "Wieder einblenden" : "Aus Bibliothek ausblenden";

    /// <summary>Der neuere Zeitpunkt aus Store-Angabe und eigener Erfassung.</summary>
    public DateTimeOffset? LastPlayed =>
        Nullable.Compare(Game.LastPlayed, Playtime?.LastPlayed) >= 0 ? Game.LastPlayed : Playtime?.LastPlayed;

    /// <summary>
    /// Der höhere Wert aus Store-Angabe und eigener Erfassung. Der Store kennt auch die Zeit vor dem Launcher
    /// und zählt dieselben Sitzungen mit, deshalb wird nicht addiert.
    /// </summary>
    public TimeSpan? TotalPlaytime =>
        Nullable.Compare(Game.Info.StorePlaytime, Playtime?.Total) >= 0 ? Game.Info.StorePlaytime : Playtime?.Total;

    public string PlayLabel => State switch
    {
        PlayState.Launching => "STARTET …",
        PlayState.Running => CanStop ? "BEENDEN" : "LÄUFT",
        PlayState.Stopping => "ENDET …",
        _ => "SPIELEN",
    };

    public string MenuLabel => State switch
    {
        PlayState.Launching => "Wird gestartet …",
        PlayState.Running => CanStop ? "Spiel beenden …" : "Läuft gerade",
        PlayState.Stopping => "Wird beendet …",
        _ => "Spielen",
    };

    public string Subtitle => State switch
    {
        PlayState.Launching => LaunchHint ?? "Wird gestartet …",
        PlayState.Stopping => "Wird beendet …",
        PlayState.Running when TotalPlaytime is { } playtime => $"Läuft gerade · {PlayedText.Duration(playtime)}",
        PlayState.Running => "Läuft gerade",
        _ => PlayedText.Summary(LastPlayed, TotalPlaytime, DateTime.Now),
    };

    /// <summary>Zeigt sofort das vorhandene Cover und ersetzt es bei Bedarf durch eine schärfere Fassung.</summary>
    /// <param name="searchOnline">Sucht ein Cover bei SteamGridDB; null, wenn das nicht gewünscht ist.</param>
    public async Task LoadCoverAsync(CoverService covers, Func<Game, Task<string?>>? searchOnline)
    {
        if (_coverRequested)
        {
            return;
        }

        _coverRequested = true;
        var version = ++_coverVersion;
        if (await TryShowAsync(covers.FindCustom(UserState.CustomCover), version) is not null
            || await TryShowAsync(covers.FindDownloaded(Game), version) is not null)
        {
            return;
        }

        var local = await TryShowAsync(covers.FindLocal(Game), version);
        if (local is null || local.OriginalWidth < SharpCoverWidth)
        {
            local = await TryShowAsync(await covers.DownloadAsync(Game), version) ?? local;
        }

        if (local is null && searchOnline is not null)
        {
            local = await TryShowAsync(await searchOnline(Game), version);
        }

        if (local is null && Game.ExecutablePath is { } executable)
        {
            var icon = await ExecutableIcon.LoadAsync(executable);
            if (version == _coverVersion)
            {
                Icon = icon;
            }
        }
    }

    /// <summary>Gibt die Bilder frei, z. B. während nur das Symbol im Infobereich sichtbar ist.</summary>
    public void ReleaseCover()
    {
        _coverVersion++;
        _coverRequested = false;
        Cover = null;
        Icon = null;
    }

    private async Task<LoadedCover?> TryShowAsync(string? path, int version)
    {
        if (path is null || await CoverLoader.LoadAsync(path) is not { } loaded)
        {
            return null;
        }

        if (version == _coverVersion)
        {
            Cover = loaded.Image;
        }

        return loaded;
    }
}
