using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.App.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>
/// Konsolenmodus: Vollbild für die Bedienung mit dem Controller. Er zeigt nur Spiele, die sich laut Store
/// mit Controller spielen lassen oder die der Nutzer dafür freigegeben hat.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Beim schnellen Blättern wird das große Bild erst geladen, wenn die Auswahl kurz stehen bleibt.</summary>
    private static readonly TimeSpan ConsoleArtDelay = TimeSpan.FromMilliseconds(120);

    private readonly ListCollectionView _consoleView;

    [ObservableProperty]
    private bool _isConsoleMode;

    /// <summary>Zweiter Reiter des Konsolenmodus.</summary>
    [ObservableProperty]
    private bool _consoleFavoritesOnly;

    [ObservableProperty]
    private GameTileViewModel? _consoleSelection;

    /// <summary>Bild und Farbe des gewählten Spiels für den Hintergrund.</summary>
    [ObservableProperty]
    private GameDetailsViewModel? _consoleStage;

    /// <summary>
    /// Die Reihe ist nach unten gerückt und die Knöpfe des gewählten Spiels sind bedienbar.
    /// Erst hier startet A ein Spiel, damit beim Blättern nichts aus Versehen losgeht.
    /// </summary>
    [ObservableProperty]
    private bool _consoleShowsDetails;

    /// <summary>Knopf mit dem Fokus in der Detailansicht, siehe <see cref="ConsolePlayButton"/>.</summary>
    [ObservableProperty]
    private int _consoleFocusedButton;

    [ObservableProperty]
    private string _consoleCountText = "";

    [ObservableProperty]
    private string? _consoleEmptyText;

    /// <summary>Ein Spiel wurde beendet. Im Konsolenmodus kehrt der Launcher dann nach vorn zurück.</summary>
    public event EventHandler? GameEnded;

    public const int ConsolePlayButton = 0;

    public const int ConsoleFavoriteButton = 1;

    /// <summary>Ob der Konsolenmodus Töne zum Blättern und Bestätigen spielt.</summary>
    public bool ConsoleSounds
    {
        get => _services.Settings.ConsoleSounds;
        set
        {
            _services.Settings.ConsoleSounds = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Zuletzt gespielte zuerst, wie auf einer Konsole üblich.</summary>
    public ICollectionView ConsoleGames => _consoleView;

    private ListCollectionView CreateConsoleView() => new(_tiles)
    {
        Filter = item => IsConsoleGame((GameTileViewModel)item),
        CustomSort = Comparer<object>.Create((a, b) => CompareRecent((GameTileViewModel)a, (GameTileViewModel)b)),
    };

    private IEnumerable<GameTileViewModel> ConsoleTiles => ConsoleGames.Cast<GameTileViewModel>();

    private bool IsConsoleGame(GameTileViewModel tile) =>
        !tile.IsHidden && tile.UsesController && (!ConsoleFavoritesOnly || tile.IsFavorite);

    private static int CompareRecent(GameTileViewModel left, GameTileViewModel right)
    {
        var byDate = Nullable.Compare(right.LastPlayed, left.LastPlayed);
        return byDate != 0 ? byDate : string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase);
    }

    [RelayCommand]
    private void ToggleConsoleMode() => IsConsoleMode = !IsConsoleMode;

    /// <summary>Wählt das nächste (1) oder vorige (-1) Spiel; am Rand bleibt die Auswahl stehen.</summary>
    /// <returns>Ob sich die Auswahl geändert hat.</returns>
    public bool MoveConsoleSelection(int step)
    {
        var tiles = ConsoleTiles.ToList();
        if (tiles.Count == 0)
        {
            return false;
        }

        var index = ConsoleSelection is { } selected ? tiles.IndexOf(selected) : -1;
        var next = tiles[Math.Clamp(index < 0 ? 0 : index + step, 0, tiles.Count - 1)];
        var changed = next != ConsoleSelection;
        ConsoleSelection = next;
        return changed;
    }

    /// <summary>Taste in der Reihe oder der Detailansicht. Menü und Rückfragen behandelt die Oberfläche selbst.</summary>
    /// <returns>Der passende Ton, oder null, wenn die Taste hier nichts bedeutet.</returns>
    public UiSound? PressInConsole(PadButton button) => ConsoleShowsDetails ? PressInDetails(button) : PressInShelf(button);

    /// <summary>Führt einen Knopf der Detailansicht aus, auch per Mausklick.</summary>
    public UiSound ActivateConsoleButton(int index)
    {
        if (ConsoleSelection is not { } tile)
        {
            return UiSound.Bump;
        }

        if (index == ConsoleFavoriteButton)
        {
            ToggleFavorite(tile);
            return tile.IsFavorite ? UiSound.FavoriteOn : UiSound.FavoriteOff;
        }

        if (!tile.CanPlayOrStop)
        {
            return UiSound.Bump;
        }

        var launches = tile.CanPlay;
        PlayOrStop(tile);
        return launches ? UiSound.Launch : UiSound.Confirm;
    }

    private UiSound? PressInShelf(PadButton button)
    {
        switch (button)
        {
            case PadButton.Left or PadButton.Right:
                var left = button == PadButton.Left;
                return MoveConsoleSelection(left ? -1 : 1) ? (left ? UiSound.MoveLeft : UiSound.MoveRight) : UiSound.Bump;
            case PadButton.Up or PadButton.A:
                if (ConsoleSelection is null)
                {
                    return UiSound.Bump;
                }

                ConsoleFocusedButton = ConsolePlayButton;
                ConsoleShowsDetails = true;
                return UiSound.Open;
            case PadButton.LeftShoulder or PadButton.RightShoulder:
                return ShowConsoleTab(favorites: button == PadButton.RightShoulder);
            case PadButton.Y when ConsoleSelection is not null:
                return ActivateConsoleButton(ConsoleFavoriteButton);
            default:
                return null;
        }
    }

    private UiSound? PressInDetails(PadButton button)
    {
        switch (button)
        {
            case PadButton.Left or PadButton.Right:
                var next = Math.Clamp(ConsoleFocusedButton + (button == PadButton.Left ? -1 : 1), ConsolePlayButton, ConsoleFavoriteButton);
                var moved = next != ConsoleFocusedButton;
                ConsoleFocusedButton = next;
                return !moved ? UiSound.Bump : button == PadButton.Left ? UiSound.ButtonLeft : UiSound.ButtonRight;
            case PadButton.Down or PadButton.B:
                ConsoleShowsDetails = false;
                return UiSound.Close;
            case PadButton.Up:
                return UiSound.Bump;
            case PadButton.A:
                return ActivateConsoleButton(ConsoleFocusedButton);
            case PadButton.Y:
                return ActivateConsoleButton(ConsoleFavoriteButton);
            case PadButton.LeftShoulder or PadButton.RightShoulder:
                ConsoleShowsDetails = false;
                return ShowConsoleTab(favorites: button == PadButton.RightShoulder);
            default:
                return null;
        }
    }

    private UiSound ShowConsoleTab(bool favorites)
    {
        if (ConsoleFavoritesOnly == favorites)
        {
            return UiSound.Bump;
        }

        ConsoleFavoritesOnly = favorites;
        return UiSound.Tab;
    }

    /// <summary>Position der Auswahl in der Reihe, für das Mitlaufen der Cover.</summary>
    public int ConsoleSelectionIndex => ConsoleSelection is { } selected ? ConsoleTiles.ToList().IndexOf(selected) : -1;

    partial void OnIsConsoleModeChanged(bool value)
    {
        _services.Settings.ConsoleMode = value;
        _openDetails = null;
        Dialog = null;
        ConsoleShowsDetails = false;
        if (!value)
        {
            ConsoleStage = null;
        }

        RefreshView();
    }

    partial void OnConsoleFavoritesOnlyChanged(bool value) => RefreshView();

    partial void OnConsoleSelectionChanged(GameTileViewModel? value)
    {
        // Die Detailansicht gehört zu einem Spiel. Verschwindet es aus der Reihe, geht es zurück zur Reihe.
        ConsoleShowsDetails = false;
        OnPropertyChanged(nameof(ConsoleSelectionIndex));
        if (value is not null && IsConsoleMode && _isWindowVisible && ConsoleStage?.Tile != value)
        {
            _ = ShowConsoleStageAsync(value);
        }
    }

    private async Task ShowConsoleStageAsync(GameTileViewModel tile)
    {
        await Task.Delay(ConsoleArtDelay);
        if (ConsoleSelection != tile || ConsoleStage?.Tile == tile)
        {
            return;
        }

        var stage = new GameDetailsViewModel(tile, _services);
        await stage.LoadArtAsync();
        if (ConsoleSelection == tile)
        {
            ConsoleStage = stage;
        }
    }

    private void RefreshConsoleView()
    {
        _consoleView.Refresh();
        var count = _consoleView.Count;
        ConsoleCountText = count == 1 ? "1 Spiel" : $"{count} Spiele";
        ConsoleEmptyText = (count, IsScanning) switch
        {
            ( > 0, _) => null,
            (_, true) => "Spiele werden gesucht …",
            _ when ConsoleFavoritesOnly => "Du hast noch keine Favoriten.",
            _ => "Keine Spiele mit Controller-Unterstützung gefunden. Im Desktop-Modus kannst du Spiele per Rechtsklick "
                 + "für den Konsolenmodus freigeben.",
        };
        OnPropertyChanged(nameof(ConsoleSelectionIndex));
    }

    /// <summary>Hält die Auswahl, solange das Spiel in der Reihe steht, sonst rückt das erste nach.</summary>
    private void UpdateConsoleStage()
    {
        var tiles = ConsoleTiles.ToList();
        if (ConsoleSelection is null || !tiles.Contains(ConsoleSelection))
        {
            ConsoleSelection = tiles.FirstOrDefault();
        }

        if (ConsoleSelection is null)
        {
            ConsoleStage = null;
        }
        else if (ConsoleStage?.Tile != ConsoleSelection)
        {
            _ = ShowConsoleStageAsync(ConsoleSelection);
        }
    }
}
