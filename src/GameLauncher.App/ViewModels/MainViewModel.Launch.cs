using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.Core.Models;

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

    /// <summary>Zweites B innerhalb dieser Zeit bestätigt Abbrechen oder Beenden.</summary>
    public static readonly TimeSpan SplashConfirmWindow = TimeSpan.FromSeconds(3);

    /// <summary>Kommt derselbe Druck über zwei Wege an, zählt er nur einmal.</summary>
    private static readonly TimeSpan SplashDoublePress = TimeSpan.FromMilliseconds(250);

    /// <summary>Einmal B gedrückt; ein zweites B bricht ab oder beendet das Spiel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchSplashText))]
    private bool _splashStopArmed;

    private DateTime _splashArmedAt;

    /// <summary>Das Spiel reagiert nicht aufs Schließen; ein bestätigtes B beendet es dann erzwungen.</summary>
    private bool _splashForceStop;

    public bool HasLaunchSplash => LaunchSplash is not null;

    public string LaunchSplashText =>
        LaunchSplashClosing ? ClosingText()
        : SplashStopArmed ? $"Nochmal B: {SplashBackLabel}"
        : _splashForceStop ? $"{LaunchSplash?.Title} reagiert nicht · B beendet es erzwungen"
        : LaunchSplash?.State == PlayState.Stopping ? "Wird beendet …"
        : LaunchSplashReady ? "Viel Spaß!"
        : LaunchSplash?.LaunchHint ?? "Wird gestartet …";

    /// <summary>Was B auf dem Startbildschirm tut, für den Hinweis unten rechts.</summary>
    public string SplashBackLabel =>
        LaunchSplash?.State is PlayState.Running or PlayState.Stopping
            ? _splashForceStop ? "Beenden erzwingen" : "Spiel beenden"
            : "Start abbrechen";

    /// <summary>
    /// B auf dem Startbildschirm. Solange ein Spiel läuft, kommt man im Konsolenmodus nicht zurück in die Bibliothek;
    /// so startet niemand versehentlich ein zweites Spiel. B fragt einmal nach und bricht dann den Start ab oder
    /// beendet das Spiel.
    /// </summary>
    [RelayCommand]
    private async Task SplashBackAsync()
    {
        if (LaunchSplash is not { } tile || LaunchSplashClosing)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (SplashStopArmed && now - _splashArmedAt < SplashDoublePress)
        {
            return;
        }

        if (!SplashStopArmed || now - _splashArmedAt > SplashConfirmWindow)
        {
            _splashArmedAt = now;
            SplashStopArmed = true;
            _ = DisarmSplashLaterAsync(now);
            return;
        }

        SplashStopArmed = false;
        switch (tile.State)
        {
            case PlayState.Launching or PlayState.Idle:
                tile.State = PlayState.Idle;
                UpdatePollInterval();
                UpdateNowPlaying();
                DismissLaunchSplash();
                break;
            case PlayState.Running when _splashForceStop:
            case PlayState.Stopping when _splashForceStop:
                _splashForceStop = false;
                if (!_services.Desktop.Terminate(await FindProcessesAsync(tile.Game)))
                {
                    ShowError($"{tile.Title} lässt sich nicht beenden. Schließe es bitte im Spiel selbst.");
                }

                break;
            case PlayState.Running:
                await CloseGameAsync(tile);
                break;
        }

        OnPropertyChanged(nameof(LaunchSplashText));
        OnPropertyChanged(nameof(SplashBackLabel));
    }

    private async Task DisarmSplashLaterAsync(DateTime armedAt)
    {
        await Task.Delay(SplashConfirmWindow);
        if (_splashArmedAt == armedAt)
        {
            SplashStopArmed = false;
        }
    }

    /// <summary>Das Spiel hat sich nicht schließen lassen; auf dem Startbildschirm statt in einem verdeckten Dialog.</summary>
    private bool OfferForcedStopOnSplash(GameTileViewModel tile)
    {
        if (LaunchSplash != tile)
        {
            return false;
        }

        _splashForceStop = true;
        OnPropertyChanged(nameof(LaunchSplashText));
        OnPropertyChanged(nameof(SplashBackLabel));
        return true;
    }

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
        SplashStopArmed = false;
        _splashForceStop = false;
        _launchSplashSummary = null;
    }

    private void ShowLaunchSplash(GameTileViewModel tile)
    {
        // Nur im Konsolenmodus; am Desktop soll der Launcher beim Spielstart nicht den Bildschirm übernehmen.
        if (!IsConsoleMode || !_services.Settings.LaunchAnimation || !_isWindowVisible)
        {
            return;
        }

        LaunchSplashReady = false;
        LaunchSplashClosing = false;
        SplashStopArmed = false;
        _splashForceStop = false;
        _launchSplashSummary = null;
        LaunchSplash = tile;
        OnPropertyChanged(nameof(SplashBackLabel));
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

        // Im Konsolenmodus gibt es während des Spielens nur den Startbildschirm, auch für Spiele, die schon liefen.
        if (LaunchSplash is null && tile.Game.Kind == EntryKind.Game)
        {
            ShowLaunchSplash(tile);
        }

        if (LaunchSplash == tile)
        {
            LaunchSplashReady = true;
            OnPropertyChanged(nameof(SplashBackLabel));
        }
    }

    /// <summary>Ein anderes Spiel startet oder läuft schon; im Konsolenmodus darf dann kein zweites starten.</summary>
    private bool IsOtherGameActive(GameTileViewModel tile) =>
        _tiles.Any(t => t != tile && t.Game.Kind == EntryKind.Game && t.State != PlayState.Idle);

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
