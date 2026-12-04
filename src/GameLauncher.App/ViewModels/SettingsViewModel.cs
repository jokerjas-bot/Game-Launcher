using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
}
