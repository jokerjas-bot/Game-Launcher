namespace GameLauncher.App.Services;

/// <summary>Wo das Fenster der Startanimation gerade liegen soll.</summary>
public enum SplashPlacement
{
    /// <summary>Ganz oben über allem, auch über "Spiel wird gestartet" von Steam oder dem Anti-Cheat-Fenster.</summary>
    Cover,

    /// <summary>Direkt hinter dem Spielfenster, damit nur das Spiel zu sehen ist.</summary>
    BehindGame,

    /// <summary>Ganz unten; jedes andere Fenster liegt darüber.</summary>
    Bottom,

    /// <summary>Unsichtbar, solange der Nutzer etwas anderes macht.</summary>
    Hidden,

    /// <summary>
    /// Über dem Konsolenmodus, aber nicht "immer oben": Wer während des Spiels zum Launcher wechselt, landet auf dem
    /// Startbildschirm und kann kein zweites Spiel starten.
    /// </summary>
    Front,
}

/// <summary>Das vordere Fenster, wie es die Startanimation sieht.</summary>
/// <param name="Window">Fensterkennung, null ohne vorderes Fenster.</param>
/// <param name="ProcessId">Prozess des Fensters.</param>
/// <param name="ProcessName">Programm ohne ".exe"; leer, wenn Windows es nicht verrät.</param>
/// <param name="ScreenShare">Anteil des Bildschirms, den das Fenster bedeckt, von 0 bis 1.</param>
/// <param name="IsOwnProcess">Ein Fenster des Launchers.</param>
/// <param name="IsSplash">Das Fenster der Startanimation selbst.</param>
/// <param name="IsGameProcess">
/// Das Programm liegt im Ordner des Spiels oder verrät seinen Pfad nicht. Discord oder ein Browser sind nie das Spiel,
/// auch wenn sie sich während des Starts groß nach vorn schieben.
/// </param>
public readonly record struct SplashObservation(
    IntPtr Window,
    int ProcessId,
    string? ProcessName,
    double ScreenShare,
    bool IsOwnProcess = false,
    bool IsSplash = false,
    bool IsGameProcess = true);

/// <summary>
/// Entscheidet, wo die Startanimation liegt. Während des Starts deckt sie alles ab, was Store-Clients und
/// Anti-Cheat dazwischenschieben. Sobald das echte Spielfenster vorn ist, legt sie sich dahinter und bleibt dort,
/// bis das Spiel beendet ist. Die Zeit kommt von außen, damit sich das prüfen lässt.
/// </summary>
public sealed class SplashPolicy
{
    /// <summary>So lange muss ein großes Fenster vorn bleiben, bevor es als Spiel gilt; kurze Ladefenster zählen nicht.</summary>
    public static readonly TimeSpan ConfirmTime = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// Ohne erkanntes Spielfenster gibt die Animation nach dieser Zeit den Platz ganz oben frei, damit z. B. eine
    /// Frage von Steam oder ein Shader-Fenster nicht dauerhaft verdeckt bleibt.
    /// </summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(40);

    /// <summary>Ab diesem Bildschirmanteil ist ein Fenster groß genug für ein Spiel, z. B. 1280×720 auf Full HD.</summary>
    public const double GameShare = 0.4;

    /// <summary>Store-Clients, Anti-Cheat und Absturzmelder. Deren Fenster sind nie das Spiel selbst.</summary>
    private static readonly HashSet<string> HelperProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "steamservice", "steamerrorreporter", "GameOverlayUI",
        "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_Setup", "EasyAntiCheat_EOS_Setup", "start_protected_game",
        "EACLauncher", "BEService", "BEService_x64", "BattlEye", "vgtray",
        "EpicGamesLauncher", "EpicWebHelper", "EOSOverlayRenderer-Win64-Shipping",
        "RiotClientServices", "RiotClientUx", "RiotClientUxRender", "Riot Client",
        "Battle.net", "Agent", "EADesktop", "EABackgroundService", "Origin", "OriginWebHelperService",
        "EASteamLauncher", "EALaunchHelper", "EAConnect_microsoft", "Link2EA", "EALink", "EACefSubProcess",
        "EAAntiCheat.GameServiceLauncher", "EAAntiCheat.GameService", "EAAntiCheat.Installer",
        "upc", "UbisoftConnect", "UplayWebCore", "GalaxyClient", "GalaxyClient Helper", "SocialClubHelper",
        "CrashReportClient", "UnityCrashHandler64", "UnityCrashHandler32",
        "explorer", "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost", "ShellHost",
        "GameBar", "GameBarFTServer", "XboxGameBarWidgets", "Taskmgr", "LockApp", "TextInputHost",
    };

    /// <summary>
    /// Store-Clients, in denen der Nutzer womöglich etwas tun muss: anmelden, ein Update bestätigen, "Spielen" drücken.
    /// Die verdeckt die Animation nicht, sonst startet z. B. ein Spiel über die EA-App nie.
    /// </summary>
    private static readonly HashSet<string> ClientProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "EADesktop", "Origin", "EpicGamesLauncher", "RiotClientUx", "RiotClientUxRender", "Riot Client",
        "Battle.net", "upc", "UbisoftConnect", "GalaxyClient", "SocialClubHelper",
    };

    private TimeSpan? _shownAt;
    private IntPtr _candidate;
    private TimeSpan _candidateSince;

    /// <summary>Prozess des erkannten Spielfensters, null solange keins gefunden ist.</summary>
    public int? GameProcessId { get; private set; }

    /// <summary>Das erkannte Spielfenster; das Spiel kann es z. B. beim Wechsel in den Vollbildmodus neu anlegen.</summary>
    public IntPtr GameWindow { get; private set; }

    /// <summary>Ob ein Fenster dieses Programms das Spiel sein kann.</summary>
    public static bool IsHelper(string name) =>
        HelperProcesses.Contains(name) || name.EndsWith("_BE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Wird regelmäßig gefragt, solange die Animation zu sehen ist.</summary>
    /// <param name="gameRunning">Der Launcher hat den Spielprozess gefunden.</param>
    public SplashPlacement Decide(TimeSpan now, SplashObservation foreground, bool gameRunning)
    {
        _shownAt ??= now;
        if (GameProcessId is { } game)
        {
            if (foreground.ProcessId == game && foreground.Window != IntPtr.Zero)
            {
                GameWindow = foreground.Window;
                return SplashPlacement.BehindGame;
            }

            // Ohne vorderes Fenster wechselt das Spiel gerade z. B. in den Vollbildmodus.
            if (foreground.IsSplash || foreground.Window == IntPtr.Zero)
            {
                return SplashPlacement.BehindGame;
            }

            return foreground.IsOwnProcess ? SplashPlacement.Front : SplashPlacement.Hidden;
        }

        // Nur große Fenster: Das Anti-Cheat-Fenster gehört oft schon zum Spielprozess, ist aber klein.
        if (gameRunning && IsCandidate(foreground) && foreground.ScreenShare >= GameShare)
        {
            if (foreground.Window != _candidate)
            {
                _candidate = foreground.Window;
                _candidateSince = now;
            }

            if (now - _candidateSince >= ConfirmTime)
            {
                GameProcessId = foreground.ProcessId;
                GameWindow = foreground.Window;
                return SplashPlacement.BehindGame;
            }
        }
        else
        {
            _candidate = IntPtr.Zero;
        }

        if (foreground.ProcessName is { Length: > 0 } client && ClientProcesses.Contains(client))
        {
            return SplashPlacement.Bottom;
        }

        return now - _shownAt >= GiveUp ? SplashPlacement.Bottom : SplashPlacement.Cover;
    }

    private static bool IsCandidate(SplashObservation window) =>
        window.Window != IntPtr.Zero && !window.IsOwnProcess && !window.IsSplash && window.IsGameProcess
        && window.ProcessName is { } name && (name.Length == 0 || !IsHelper(name));
}
