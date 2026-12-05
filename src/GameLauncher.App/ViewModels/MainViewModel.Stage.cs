using CommunityToolkit.Mvvm.ComponentModel;

namespace GameLauncher.App.ViewModels;

/// <summary>
/// Was groß im Bild steht: in der Listenansicht die Seite des gewählten Spiels,
/// in der Kachelansicht das laufende oder zuletzt gespielte Spiel.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Beim schnellen Blättern durch die Liste wird erst geladen, wenn die Auswahl kurz stehen bleibt.</summary>
    private static readonly TimeSpan PageLoadDelay = TimeSpan.FromMilliseconds(90);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAsGrid), nameof(Stage))]
    private bool _showAsList;

    /// <summary>Auswahl in der Listenansicht.</summary>
    [ObservableProperty]
    private GameTileViewModel? _selectedTile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Stage))]
    private GameDetailsViewModel? _page;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Stage))]
    private GameDetailsViewModel? _spotlight;

    /// <summary>Wer sucht oder filtert, will Ergebnisse sehen und kein hervorgehobenes Spiel.</summary>
    [ObservableProperty]
    private bool _showSpotlight;

    public bool ShowAsGrid
    {
        get => !ShowAsList;
        set => ShowAsList = !value;
    }

    /// <summary>Das Spiel, dessen Farben das Fenster annimmt.</summary>
    public GameDetailsViewModel? Stage => ShowAsList ? Page : Spotlight;

    partial void OnShowAsListChanged(bool value)
    {
        _services.Settings.ShowAsList = value;
        UpdateStage();
    }

    partial void OnSelectedTileChanged(GameTileViewModel? value)
    {
        if (value is not null && ShowAsList && _isWindowVisible && Page?.Tile != value)
        {
            _ = ShowPageAsync(value);
        }
    }

    private async Task ShowPageAsync(GameTileViewModel tile)
    {
        var page = new GameDetailsViewModel(tile, _services);
        Page = page;
        await Task.Delay(PageLoadDelay);
        if (Page == page)
        {
            await page.LoadAsync();
        }
    }

    /// <summary>Nach jeder Änderung an Bibliothek, Filter oder Spielstatus aufzurufen.</summary>
    private void UpdateStage()
    {
        if (!_isWindowVisible)
        {
            return;
        }

        if (IsConsoleMode)
        {
            UpdateConsoleStage();
        }
        else if (ShowAsList)
        {
            SelectVisibleTile();
        }
        else
        {
            UpdateSpotlight();
            ShowSpotlight = Spotlight is not null && !OnlyFavorites && !IsFiltered && string.IsNullOrWhiteSpace(SearchText);
        }
    }

    /// <summary>Hält die Auswahl in der Liste, solange sie zu sehen ist, sonst rückt ein anderes Spiel nach.</summary>
    private void SelectVisibleTile()
    {
        var tile = new[] { SelectedTile, Page?.Tile, RunningTile }.Concat(RecentGames).FirstOrDefault(t => t is not null && _view.Contains(t))
                   ?? _view.Cast<GameTileViewModel>().FirstOrDefault();
        SelectedTile = tile;
        if (tile is null)
        {
            Page = null;
        }
        else if (Page?.Tile != tile)
        {
            _ = ShowPageAsync(tile);
        }
    }

    private void UpdateSpotlight()
    {
        var tile = RunningTile ?? RecentGames.FirstOrDefault();
        if (tile != Spotlight?.Tile)
        {
            Spotlight = tile is null ? null : new GameDetailsViewModel(tile, _services);
            _ = Spotlight?.LoadArtAsync();
        }
    }

    private GameTileViewModel? RunningTile => _tiles.FirstOrDefault(t => !t.IsHidden && t.State is PlayState.Running or PlayState.Stopping);

    /// <summary>Gibt die großen Bilder frei, sobald das Fenster geschlossen ist.</summary>
    private void ClearStage()
    {
        Page = null;
        Spotlight = null;
        ConsoleStage = null;
    }
}
