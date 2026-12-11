using System.IO;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.App.Imaging;
using GameLauncher.Core;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Befehle der Kacheln und der Kopfzeile.</summary>
public sealed partial class MainViewModel
{
    public string StoreNameOf(Game game) => _services.Library.ProviderFor(game).DisplayName;

    /// <summary>Öffnet die große Ansicht mit allen Angaben zum Spiel.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ShowDetailsAsync(GameTileViewModel tile)
    {
        var details = new GameDetailsViewModel(tile, _services);
        OpenDialog(details);
        await details.LoadAsync();
    }

    public string? LaunchHintFor(Game game) => _services.Library.ProviderFor(game).LaunchHint;

    public bool CanOpenInClient(Game game) => _services.Library.ProviderFor(game).CanOpenInClient;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PlayAsync(GameTileViewModel? tile)
    {
        if (tile is not { CanPlay: true })
        {
            return;
        }

        // Wie auf einer Konsole läuft immer nur ein Spiel.
        if (IsConsoleMode && tile.Game.Kind == EntryKind.Game && IsOtherGameActive(tile))
        {
            ShowInfo("Es läuft schon ein Spiel. Beende es zuerst.");
            return;
        }

        tile.State = PlayState.Launching;
        tile.LaunchedAt = DateTime.UtcNow;
        UpdatePollInterval();
        UpdateNowPlaying();
        ShowLaunchSplash(tile);
        try
        {
            await _services.Library.ProviderFor(tile.Game).LaunchAsync(tile.Game, new Progress<string>(ShowInfo));
            tile.LaunchedAt = DateTime.UtcNow;
        }
        catch (LaunchException e)
        {
            Log.Error($"Start von {tile.Title} fehlgeschlagen", e);
            tile.State = PlayState.Idle;
            UpdateNowPlaying();
            CancelLaunchSplash(tile);
            ShowError(e.Message);
        }
    }

    [RelayCommand]
    private void ToggleFavorite(GameTileViewModel tile)
    {
        SaveState(tile, tile.UserState with { IsFavorite = !tile.IsFavorite });
        if (OnlyFavorites || ConsoleFavoritesOnly)
        {
            RefreshView();
        }
    }

    /// <summary>Gibt ein Spiel für den Konsolenmodus frei oder nimmt es heraus. Gilt vor der Angabe des Stores.</summary>
    [RelayCommand]
    private void ToggleController(GameTileViewModel tile)
    {
        var show = !tile.UsesController;
        var storeSays = tile.Game.Info.ControllerSupport is not null;
        SaveState(tile, tile.UserState with { UsesController = show == storeSays ? null : show });
        RefreshView();
        ShowInfo(show
            ? $"{tile.Title} erscheint jetzt im Konsolenmodus."
            : $"{tile.Title} erscheint nicht mehr im Konsolenmodus.");
    }

    [RelayCommand]
    private void ToggleHidden(GameTileViewModel tile)
    {
        var hide = !tile.IsHidden;
        SaveState(tile, tile.UserState with { IsHidden = hide });
        RefreshView();
        ShowInfo(hide
            ? $"{tile.Title} ist ausgeblendet. Über das Filtersymbol kannst du es wieder einblenden."
            : $"{tile.Title} ist wieder in der Bibliothek.");
    }

    public bool CanManage(Game game) => _services.Library.ProviderFor(game).CanManage;

    [RelayCommand]
    private void ShowStorePage(GameTileViewModel tile) => Manage(tile, ManageAction.StorePage);

    [RelayCommand]
    private void VerifyGame(GameTileViewModel tile) => Manage(tile, ManageAction.Verify);

    [RelayCommand]
    private void UninstallGame(GameTileViewModel tile) => Manage(tile, ManageAction.Uninstall);

    private void Manage(GameTileViewModel tile, ManageAction action)
    {
        try
        {
            _services.Library.ProviderFor(tile.Game).Manage(tile.Game, action);
        }
        catch (LaunchException e)
        {
            ShowError(e.Message);
        }
    }

    [RelayCommand]
    private void OpenInClient(GameTileViewModel tile)
    {
        try
        {
            _services.Library.ProviderFor(tile.Game).OpenInClient(tile.Game);
        }
        catch (LaunchException e)
        {
            Log.Error($"Store-Client für {tile.Title} nicht zu öffnen", e);
            ShowError(e.Message);
        }
    }

    [RelayCommand]
    private void OpenFolder(GameTileViewModel tile) => _services.Desktop.OpenFolder(tile.Game.InstallDirectory);

    [RelayCommand]
    private async Task ChooseCoverAsync(GameTileViewModel tile)
    {
        if (_services.Desktop.PickImage() is not { } file)
        {
            return;
        }

        if (await CoverLoader.LoadAsync(file) is null)
        {
            ShowError("Diese Datei ist kein lesbares Bild.");
            return;
        }

        try
        {
            await UseCustomCoverAsync(tile, _services.Covers.ImportCustom(tile.Game, file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Eigenes Cover nicht speicherbar", e);
            ShowError($"Das Cover konnte nicht gespeichert werden: {e.Message}");
        }
    }

    [RelayCommand]
    private async Task SearchCoverAsync(GameTileViewModel tile)
    {
        if (!_services.SteamGridDb.HasKey)
        {
            OpenSettings();
            ShowInfo("Für die Online-Suche brauchst du einen kostenlosen API-Key von SteamGridDB.");
            return;
        }

        var picker = new CoverPickerViewModel(tile, _services.SteamGridDb, _services.Covers, async fileName =>
        {
            CloseDialog();
            await UseCustomCoverAsync(tile, fileName);
        });
        OpenDialog(picker);
        await picker.LoadAsync();
    }

    [RelayCommand]
    private Task ResetCoverAsync(GameTileViewModel tile) => UseCustomCoverAsync(tile, null);

    [RelayCommand]
    private void AddGame()
    {
        if (_services.Desktop.PickExecutable() is not { } file)
        {
            return;
        }

        var known = _tiles.FirstOrDefault(t => string.Equals(t.Game.ExecutablePath, file, StringComparison.OrdinalIgnoreCase));
        if (known is not null)
        {
            ShowInfo($"{known.Title} ist schon in der Bibliothek.");
            return;
        }

        EditManualGame(new ManualGame(Guid.NewGuid().ToString("N"), ManualGameViewModel.GuessTitle(file), file, ""), isNew: true);
    }

    [RelayCommand]
    private void EditGame(GameTileViewModel tile)
    {
        if (_services.Database.LoadManualGames().FirstOrDefault(g => g.Id == tile.Game.StoreId) is { } game)
        {
            EditManualGame(game, isNew: false);
        }
    }

    [RelayCommand]
    private void RemoveGame(GameTileViewModel tile) => OpenDialog(new ConfirmViewModel(
        $"{tile.Title} entfernen?",
        "Nur der Eintrag verschwindet aus dem Launcher. Das Spiel selbst bleibt auf dem PC.",
        "Entfernen",
        async () =>
        {
            _openDetails = null;
            CloseDialog();
            _services.Database.DeleteManualGame(tile.Game.StoreId);
            await RefreshAsync();
        }));

    [RelayCommand]
    private void OpenSettings() => OpenDialog(new SettingsViewModel(_services, ReloadCoversAsync, CheckForUpdatesNowAsync));

    private void EditManualGame(ManualGame game, bool isNew) => OpenDialog(new ManualGameViewModel(game, isNew, _services.Desktop, async saved =>
    {
        CloseDialog();
        _services.Database.SaveManualGame(saved);
        await RefreshAsync();
        ShowInfo(isNew ? $"{saved.Title} wurde hinzugefügt." : $"{saved.Title} wurde gespeichert.");
    }));

    private async Task UseCustomCoverAsync(GameTileViewModel tile, string? fileName)
    {
        var previous = tile.UserState.CustomCover;
        SaveState(tile, tile.UserState with { CustomCover = fileName });
        tile.ReleaseCover();
        await LoadVisibleCoversAsync();
        _services.Covers.DeleteCustom(previous);
    }

    private async Task ReloadCoversAsync()
    {
        foreach (var tile in _tiles)
        {
            tile.ReleaseCover();
        }

        await LoadVisibleCoversAsync();
    }

    private void SaveState(GameTileViewModel tile, GameState state)
    {
        tile.UserState = state;
        _services.Database.SaveGameState(tile.Game.Key, state);
        _savedStates[tile.Game.Key] = state;
    }
}
