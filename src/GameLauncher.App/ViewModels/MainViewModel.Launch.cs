using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace GameLauncher.App.ViewModels;

/// <summary>
/// Startanimation: Während ein Spiel startet, füllt sein Bild den Bildschirm, das Cover wächst heran und ein
/// Lichtband läuft. Sobald das Spiel läuft, heißt es "Viel Spaß!" und die Animation legt sich hinter das Spiel.
/// Endet das Spiel, blendet sie mit einer Schließanimation zur Bibliothek über.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>So lange dauert das Ausblenden am Ende der Schließanimation.</summary>
    public static readonly TimeSpan SplashFinishDuration = TimeSpan.FromSeconds(0.9);

    /// <summary>Lichtring und Aufleuchten nach dem Spielende; derweil kommt die Bibliothek darunter nach vorn.</summary>
    public static readonly TimeSpan SplashHold = TimeSpan.FromMilliseconds(700);

    /// <summary>So lange prüft der Launcher nach dem Schließen des Spielfensters besonders oft, ob der Prozess weg ist.</summary>
    public static readonly TimeSpan SplashExitTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Ein aus dem Launcher gestartetes Spiel ist zu; die Bibliothek soll unter der Schließanimation nach vorn.</summary>
    public event EventHandler? ReturnToLibrary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLaunchSplash), nameof(LaunchSplashText))]
    private GameTileViewModel? _launchSplash;

    /// <summary>Hintergrundbild und Akzentfarbe des startenden Spiels.</summary>
    [ObservableProperty]
    private GameDetailsViewModel? _launchSplashStage;

    /// <summary>Das Spiel läuft; die Animation verabschiedet sich.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchSplashText))]
    private bool _launchSplashReady;

    /// <summary>Das Spielfenster ist zu; die Schließanimation beginnt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchSplashText))]
    private bool _launchSplashClosing;

    /// <summary>Die Bibliothek ist wieder vorn; die Animation blendet aus.</summary>
    [ObservableProperty]
    private bool _launchSplashFinishing;

    /// <summary>Bilanz für die Schließanimation, z. B. "1 Std. 20 Min. gespielt".</summary>
    private string? _launchSplashSummary;

    /// <summary>Ein Spiel läuft jetzt; das Fenster kann sich z. B. minimieren.</summary>
    public event EventHandler<GameTileViewModel>? GameStarted;

    public bool HasLaunchSplash => LaunchSplash is not null;

    public string LaunchSplashText =>
        LaunchSplashClosing ? ClosingText()
        : LaunchSplashReady ? "Viel Spaß!"
        : LaunchSplash?.LaunchHint ?? "Wird gestartet …";

    private string ClosingText()
    {
        var target = _services.Settings.ReturnAfterPlaying ? "Zurück zur Bibliothek" : "Bis zum nächsten Mal";
        return _launchSplashSummary is { } summary ? $"{summary} · {target}" : target;
    }

    /// <summary>Blendet die Animation aus; das Spiel startet trotzdem weiter.</summary>
    [RelayCommand]
    private void DismissLaunchSplash()
    {
        LaunchSplash = null;
        LaunchSplashStage = null;
        LaunchSplashReady = false;
        LaunchSplashClosing = false;
        LaunchSplashFinishing = false;
        _launchSplashSummary = null;
    }

    private void ShowLaunchSplash(GameTileViewModel tile)
    {
        if (!_services.Settings.LaunchAnimation || !_isWindowVisible)
        {
            return;
        }

        LaunchSplashReady = false;
        LaunchSplashClosing = false;
        _launchSplashSummary = null;
        LaunchSplash = tile;
        if (ConsoleStage?.Tile == tile)
        {
            LaunchSplashStage = ConsoleStage;
        }
        else
        {
            LaunchSplashStage = null;
            _ = LoadSplashArtAsync(tile);
        }
    }

    private async Task LoadSplashArtAsync(GameTileViewModel tile)
    {
        var stage = new GameDetailsViewModel(tile, _services);
        await stage.LoadArtAsync();
        if (LaunchSplash == tile)
        {
            LaunchSplashStage = stage;
        }
    }

    /// <summary>Wird aufgerufen, sobald das Spiel läuft. Die Animation bleibt, bis das Spiel beendet ist.</summary>
    private void OnGameStarted(GameTileViewModel tile)
    {
        // Nur für Starts aus dem Launcher, nicht für Spiele, die beim Öffnen des Launchers schon liefen.
        if (DateTime.UtcNow - tile.LaunchedAt <= LaunchGracePeriod)
        {
            GameStarted?.Invoke(this, tile);
        }

        if (LaunchSplash == tile)
        {
            LaunchSplashReady = true;
        }
    }

    /// <summary>
    /// Das Spielfenster hat sich geschlossen. Für den Nutzer ist das Spiel damit vorbei, auch wenn der Prozess noch
    /// eine Weile aufräumt (Rocket League braucht dafür rund 20 Sekunden). Die Schließanimation beginnt sofort;
    /// Spielmodus und Spielzeit folgen, sobald der Launcher das Ende auch selbst sieht.
    /// </summary>
    public void NoteGameWindowClosed()
    {
        if (LaunchSplash is not { } tile || LaunchSplashClosing)
        {
            return;
        }

        _pollSoonUntil = DateTime.UtcNow + SplashExitTimeout;
        UpdatePollInterval();
        _ = PollAsync();
        _ = CloseLaunchSplashAsync(tile);
    }

    /// <summary>Das Spiel ist beendet: Erst kommt die Bibliothek darunter nach vorn, dann blendet die Animation aus.</summary>
    private async Task CloseLaunchSplashAsync(GameTileViewModel tile)
    {
        if (LaunchSplash != tile || LaunchSplashClosing)
        {
            return;
        }

        _launchSplashSummary = tile.RunningSince is { } since && DateTime.UtcNow - since >= TimeSpan.FromMinutes(1)
            ? $"{PlayedText.Duration(DateTime.UtcNow - since)} gespielt"
            : null;
        LaunchSplashClosing = true;
        if (_services.Settings.ReturnAfterPlaying)
        {
            ReturnToLibrary?.Invoke(this, EventArgs.Empty);
        }

        await Task.Delay(SplashHold);
        if (LaunchSplash != tile)
        {
            return;
        }

        LaunchSplashFinishing = true;
        await Task.Delay(SplashFinishDuration);
        if (LaunchSplash == tile && LaunchSplashFinishing)
        {
            DismissLaunchSplash();
        }
    }

    /// <summary>Der Start ist gescheitert oder wurde abgebrochen.</summary>
    private void CancelLaunchSplash(GameTileViewModel tile)
    {
        if (LaunchSplash == tile)
        {
            DismissLaunchSplash();
        }
    }
}
