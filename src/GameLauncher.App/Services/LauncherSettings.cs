using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using GameLauncher.Core.Data;
using GameLauncher.Core.Services;

namespace GameLauncher.App.Services;

/// <summary>Einstellungen des Launchers, gespeichert in der lokalen Datenbank.</summary>
public sealed class LauncherSettings(LauncherDatabase database)
{
    private string? _steamGridDbKey;
    private bool _keyLoaded;

    public bool SortByRecent
    {
        get => GetFlag("sort_by_recent", false);
        set => SetFlag("sort_by_recent", value);
    }

    /// <summary>Liste mit Spielseite daneben statt Kacheln.</summary>
    public bool ShowAsList
    {
        get => GetFlag("show_as_list", false);
        set => SetFlag("show_as_list", value);
    }

    /// <summary>Vollbild mit Controller-Bedienung. Bleibt beim nächsten Start erhalten.</summary>
    public bool ConsoleMode
    {
        get => GetFlag("console_mode", false);
        set => SetFlag("console_mode", value);
    }

    /// <summary>Töne beim Blättern und Bestätigen im Konsolenmodus.</summary>
    public bool ConsoleSounds
    {
        get => GetFlag("console_sounds", true);
        set => SetFlag("console_sounds", value);
    }

    /// <summary>Vibration beim Starten eines Spiels und bei Favoriten.</summary>
    public bool ConsoleRumble
    {
        get => GetFlag("console_rumble", true);
        set => SetFlag("console_rumble", value);
    }

    /// <summary>Leistungsanzeige mit CPU, GPU und RAM in der Kopfzeile des Konsolenmodus.</summary>
    public bool ConsolePerformance
    {
        get => GetFlag("console_performance", true);
        set => SetFlag("console_performance", value);
    }

    /// <summary>Spielmodus: Energieplan "Höchstleistung", solange ein Spiel läuft.</summary>
    public bool GameModePowerPlan
    {
        get => GetFlag("game_mode_power", true);
        set => SetFlag("game_mode_power", value);
    }

    /// <summary>Spielmodus: Das Spiel bekommt Vorrang vor anderen Programmen.</summary>
    public bool GameModePriority
    {
        get => GetFlag("game_mode_priority", true);
        set => SetFlag("game_mode_priority", value);
    }

    /// <summary>Spielmodus: Programme, die beim Spielen geschlossen und danach wieder gestartet werden, z. B. "OneDrive, Teams".</summary>
    public IReadOnlyList<string> GameModeCloseApps
    {
        get => (database.GetSetting("game_mode_close") ?? "")
            .Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        set => database.SetSetting("game_mode_close", string.Join(", ", value));
    }

    /// <summary>
    /// Energieplan von vor dem Spiel. Steht er beim Start noch da, ist der Launcher während eines Spiels abgestürzt
    /// oder der PC ging aus; dann wird er nachträglich wiederhergestellt.
    /// </summary>
    public string? SavedPowerScheme
    {
        get => database.GetSetting("saved_power_scheme");
        set => database.SetSetting("saved_power_scheme", value);
    }

    /// <summary>Vollbild-Animation mit Cover und Titel, während ein Spiel startet.</summary>
    public bool LaunchAnimation
    {
        get => GetFlag("launch_animation", true);
        set => SetFlag("launch_animation", value);
    }

    /// <summary>Was das Bibliotheksfenster tut, sobald ein Spiel läuft.</summary>
    public LaunchBehavior AfterLaunch
    {
        get => Enum.TryParse<LaunchBehavior>(database.GetSetting("after_launch"), out var value) && Enum.IsDefined(value) ? value : LaunchBehavior.Stay;
        set => database.SetSetting("after_launch", value.ToString());
    }

    /// <summary>Nach dem Spielen kommt der Launcher wieder nach vorn.</summary>
    public bool ReturnAfterPlaying
    {
        get => GetFlag("return_after_playing", true);
        set => SetFlag("return_after_playing", value);
    }

    /// <summary>Nach dem Spielen kurz anzeigen, wie lange gespielt wurde.</summary>
    public bool SessionSummary
    {
        get => GetFlag("session_summary", true);
        set => SetFlag("session_summary", value);
    }

    /// <summary>
    /// Fragt die Windows-Firewall beim Spielstart nach eingehenden Verbindungen, bricht der Launcher ab. Windows sperrt
    /// dann nur eingehende Verbindungen in öffentlichen Netzen; online spielen geht weiter.
    /// </summary>
    public bool CancelFirewallPrompts
    {
        get => GetFlag("cancel_firewall_prompts", true);
        set => SetFlag("cancel_firewall_prompts", value);
    }

    /// <summary>Lautstärke der Töne im Konsolenmodus, 0 bis 100.</summary>
    public int SoundVolume
    {
        get => int.TryParse(database.GetSetting("sound_volume"), out var value) ? Math.Clamp(value, 0, 100) : 60;
        set => database.SetSetting("sound_volume", Math.Clamp(value, 0, 100).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Minuten bis zum Ruhebildschirm im Konsolenmodus, 0 schaltet ihn ab.</summary>
    public int ConsoleIdleMinutes
    {
        get => int.TryParse(database.GetSetting("console_idle"), out var value) ? Math.Max(0, value) : 5;
        set => database.SetSetting("console_idle", Math.Max(0, value).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Der Konsolenmodus holt sich den Vordergrund zurück, wenn sich ein Programm davorschiebt.</summary>
    public bool ConsoleKeepInFront
    {
        get => GetFlag("console_front", true);
        set => SetFlag("console_front", value);
    }

    /// <summary>Beim Windows-Start gleich im Vollbild-Konsolenmodus öffnen statt nur im Infobereich.</summary>
    public bool AutostartConsole
    {
        get => GetFlag("autostart_console", false);
        set => SetFlag("autostart_console", value);
    }

    /// <summary>Reihenfolge der Spiele im Konsolenmodus.</summary>
    public ConsoleSort ConsoleSort
    {
        get => Enum.TryParse<ConsoleSort>(database.GetSetting("console_sort"), out var sort) && Enum.IsDefined(sort) ? sort : ConsoleSort.Recent;
        set => database.SetSetting("console_sort", value.ToString());
    }

    /// <summary>Steam und Epic nach dem Spielen schließen, sofern der Launcher sie gestartet hat.</summary>
    public bool CloseClientsAfterPlaying
    {
        get => GetFlag("close_clients", false);
        set => SetFlag("close_clients", value);
    }

    /// <summary>Beim Schließen des Fensters im Infobereich weiterlaufen. Nötig, um Spielzeit zu erfassen.</summary>
    public bool KeepRunningInTray
    {
        get => GetFlag("keep_running", true);
        set => SetFlag("keep_running", value);
    }

    public bool TrayHintShown
    {
        get => GetFlag("tray_hint_shown", false);
        set => SetFlag("tray_hint_shown", value);
    }

    public bool FindMissingCovers
    {
        get => GetFlag("find_missing_covers", true);
        set => SetFlag("find_missing_covers", value);
    }

    /// <summary>Regelmäßig bei GitHub nach einer neuen Version des Launchers fragen.</summary>
    public bool CheckForUpdates
    {
        get => GetFlag("check_updates", true);
        set => SetFlag("check_updates", value);
    }

    /// <summary>API-Key für SteamGridDB. Windows verschlüsselt ihn für das angemeldete Benutzerkonto.</summary>
    public string? SteamGridDbKey
    {
        get
        {
            if (!_keyLoaded)
            {
                _steamGridDbKey = Decrypt(database.GetSetting("steamgriddb_key"));
                _keyLoaded = true;
            }

            return _steamGridDbKey;
        }

        set
        {
            _steamGridDbKey = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            _keyLoaded = true;
            database.SetSetting("steamgriddb_key", _steamGridDbKey is null ? null : Encrypt(_steamGridDbKey));
        }
    }

    /// <summary>Größe und Zustand des Fensters beim letzten Schließen.</summary>
    public (Size Size, bool Maximized)? WindowLayout
    {
        get => database.GetSetting("window_layout")?.Split(';') is [var width, var height, var maximized]
               && double.TryParse(width, CultureInfo.InvariantCulture, out var w)
               && double.TryParse(height, CultureInfo.InvariantCulture, out var h)
               && w > 0 && h > 0 && double.IsFinite(w) && double.IsFinite(h)
            ? (new Size(w, h), maximized == "1")
            : null;
        set => database.SetSetting("window_layout", value is { } layout
            ? string.Create(CultureInfo.InvariantCulture, $"{layout.Size.Width:0};{layout.Size.Height:0};{(layout.Maximized ? 1 : 0)}")
            : null);
    }

    private bool GetFlag(string name, bool fallback) => database.GetSetting(name) is { } value ? value == "1" : fallback;

    private void SetFlag(string name, bool value) => database.SetSetting(name, value ? "1" : "0");

    private static string Encrypt(string text) => Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    private static string? Decrypt(string? stored)
    {
        if (stored is null)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            // Zum Beispiel nach dem Kopieren der Datenbank auf einen anderen PC.
            Log.Error("SteamGridDB-Key nicht entschlüsselbar, er muss neu eingetragen werden", e);
            return null;
        }
    }
}

/// <summary>Reihenfolge der Spiele im Konsolenmodus, mit X durchzuschalten.</summary>
public enum ConsoleSort
{
    Recent,
    Title,
    Playtime,
}

/// <summary>Was die Bibliothek tut, sobald ein Spiel läuft.</summary>
public enum LaunchBehavior
{
    /// <summary>Offen lassen.</summary>
    Stay,

    Minimize,

    /// <summary>Fenster schließen, der Launcher bleibt im Infobereich.</summary>
    Tray,
}
