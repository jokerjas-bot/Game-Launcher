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
