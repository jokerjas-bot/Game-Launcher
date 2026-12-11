using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.App.Services;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Einstellungen. Jede Änderung gilt sofort.</summary>
public sealed partial class SettingsViewModel(LauncherServices services, Func<Task> reloadCovers, Func<Task<string>> checkForUpdates) : ObservableObject
{
    private const string KeyPage = "https://www.steamgriddb.com/profile/preferences/api";

    private bool _isCheckingKey;

    [ObservableProperty]
    private string _keyStatus = services.SteamGridDb.HasKey ? "Ein API-Key ist gespeichert." : "Noch kein API-Key gespeichert.";

    [ObservableProperty]
    private bool _hasKey = services.SteamGridDb.HasKey;

    [ObservableProperty]
    private string? _coverStatus;

    [ObservableProperty]
    private string? _updateStatus;

    public string Version { get; } = $"Game Launcher {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";

    public bool StartWithWindows
    {
        get => services.Desktop.StartsWithWindows;
        set => services.Desktop.StartsWithWindows = value;
    }

    public bool KeepRunningInTray
    {
        get => services.Settings.KeepRunningInTray;
        set => services.Settings.KeepRunningInTray = value;
    }

    public bool CloseClientsAfterPlaying
    {
        get => services.Settings.CloseClientsAfterPlaying;
        set => services.Settings.CloseClientsAfterPlaying = value;
    }

    public bool CheckForUpdates
    {
        get => services.Settings.CheckForUpdates;
        set => services.Settings.CheckForUpdates = value;
    }

    public bool LaunchAnimation
    {
        get => services.Settings.LaunchAnimation;
        set => services.Settings.LaunchAnimation = value;
    }

    public LaunchBehavior AfterLaunch
    {
        get => services.Settings.AfterLaunch;
        set => services.Settings.AfterLaunch = value;
    }

    public bool ReturnAfterPlaying
    {
        get => services.Settings.ReturnAfterPlaying;
        set => services.Settings.ReturnAfterPlaying = value;
    }

    public bool SessionSummary
    {
        get => services.Settings.SessionSummary;
        set => services.Settings.SessionSummary = value;
    }

    public bool CancelFirewallPrompts
    {
        get => services.Settings.CancelFirewallPrompts;
        set => services.Settings.CancelFirewallPrompts = value;
    }

    public bool AutostartConsole
    {
        get => services.Settings.AutostartConsole;
        set => services.Settings.AutostartConsole = value;
    }

    public bool ConsoleKeepInFront
    {
        get => services.Settings.ConsoleKeepInFront;
        set => services.Settings.ConsoleKeepInFront = value;
    }

    public bool ConsoleSounds
    {
        get => services.Settings.ConsoleSounds;
        set => services.Settings.ConsoleSounds = value;
    }

    public int SoundVolume
    {
        get => services.Settings.SoundVolume;
        set => services.Settings.SoundVolume = value;
    }

    public bool ConsoleRumble
    {
        get => services.Settings.ConsoleRumble;
        set => services.Settings.ConsoleRumble = value;
    }

    public bool ConsolePerformance
    {
        get => services.Settings.ConsolePerformance;
        set => services.Settings.ConsolePerformance = value;
    }

    public int ConsoleIdleMinutes
    {
        get => services.Settings.ConsoleIdleMinutes;
        set => services.Settings.ConsoleIdleMinutes = value;
    }

    public bool GameModePowerPlan
    {
        get => services.Settings.GameModePowerPlan;
        set => services.Settings.GameModePowerPlan = value;
    }

    public bool GameModePriority
    {
        get => services.Settings.GameModePriority;
        set => services.Settings.GameModePriority = value;
    }

    /// <summary>Kommagetrennte Programmnamen, z. B. "OneDrive, Teams, Spotify".</summary>
    public string GameModeCloseApps
    {
        get => string.Join(", ", services.Settings.GameModeCloseApps);
        set
        {
            services.Settings.GameModeCloseApps = value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            OnPropertyChanged();
        }
    }

    public bool FindMissingCovers
    {
        get => services.Settings.FindMissingCovers;
        set => services.Settings.FindMissingCovers = value;
    }

    /// <summary>Speichert den Key nur, wenn SteamGridDB ihn annimmt; sonst gilt der bisherige weiter.</summary>
    public async Task<bool> SaveKeyAsync(string key)
    {
        if (_isCheckingKey)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            KeyStatus = "Füge zuerst deinen API-Key ein.";
            return false;
        }

        var previous = services.Settings.SteamGridDbKey;
        services.Settings.SteamGridDbKey = key;
        KeyStatus = "Key wird geprüft …";
        _isCheckingKey = true;
        try
        {
            await services.SteamGridDb.CheckKeyAsync();
            KeyStatus = "Der API-Key funktioniert und ist gespeichert.";
            HasKey = true;
        }
        catch (SteamGridDbException e)
        {
            services.Settings.SteamGridDbKey = previous;
            KeyStatus = e.Message;
            return false;
        }
        finally
        {
            _isCheckingKey = false;
        }

        _ = reloadCovers();
        return true;
    }

    [RelayCommand]
    private void RemoveKey()
    {
        services.Settings.SteamGridDbKey = null;
        HasKey = false;
        KeyStatus = "Der API-Key wurde gelöscht.";
    }

    [RelayCommand]
    private void OpenKeyPage() => services.Desktop.OpenWebsite(KeyPage);

    [RelayCommand]
    private async Task ReloadCoversAsync()
    {
        CoverStatus = "Cover werden neu geladen …";
        services.Covers.ClearDownloads();
        await reloadCovers();
        CoverStatus = "Die Cover sind neu geladen. Eigene Cover sind unverändert.";
    }

    [RelayCommand]
    private async Task SearchUpdateAsync()
    {
        UpdateStatus = "Suche läuft …";
        UpdateStatus = await checkForUpdates();
    }

    [RelayCommand]
    private void OpenDataFolder() => services.Desktop.OpenFolder(AppPaths.Root);

    [ObservableProperty]
    private string? _backupStatus;

    /// <summary>Kopiert die Datenbank in eine Datei nach Wahl; zum Wiederherstellen ersetzt man library.db im Datenordner.</summary>
    [RelayCommand]
    private void Backup()
    {
        var name = $"GameLauncher-Sicherung-{DateTime.Now:yyyy-MM-dd}.db";
        if (services.Desktop.PickSaveFile("Sicherung speichern", name, "Sicherung (*.db)|*.db") is not { } path)
        {
            return;
        }

        try
        {
            services.Database.BackupTo(path);
            BackupStatus = $"Gesichert in {System.IO.Path.GetFileName(path)}.";
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            BackupStatus = $"Sicherung fehlgeschlagen: {e.Message}";
        }
    }
}
