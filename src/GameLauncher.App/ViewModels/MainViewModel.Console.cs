using System.ComponentModel;
using System.Globalization;
using System.Text;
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
    /// <summary>So viele Spiele überspringen die Trigger, wenn nicht nach Namen sortiert ist.</summary>
    public const int ConsolePageSize = 6;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConsoleSortText))]
    private ConsoleSort _consoleSort;

    /// <summary>Das Spiel, das gerade startet oder läuft, für die Anzeige oben.</summary>
    [ObservableProperty]
    private GameTileViewModel? _consoleNowPlaying;

    /// <summary>Mit LT/RT zu einem neuen Anfangsbuchstaben gesprungen; die Oberfläche zeigt ihn groß an.</summary>
    public event EventHandler<string>? ConsoleJumped;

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

    /// <summary>Ob der Controller beim Starten eines Spiels und bei Favoriten vibriert.</summary>
    public bool ConsoleRumble
    {
        get => _services.Settings.ConsoleRumble;
        set
        {
            _services.Settings.ConsoleRumble = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Lautstärke der Töne, 0 bis 100.</summary>
    public int SoundVolume
    {
        get => _services.Settings.SoundVolume;
        set
        {
            _services.Settings.SoundVolume = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Minuten bis zum Ruhebildschirm, 0 heißt nie.</summary>
    public int ConsoleIdleMinutes
    {
        get => _services.Settings.ConsoleIdleMinutes;
        set
        {
            _services.Settings.ConsoleIdleMinutes = value;
            OnPropertyChanged();
        }
    }

    public bool ConsoleKeepInFront
    {
        get => _services.Settings.ConsoleKeepInFront;
        set
        {
            _services.Settings.ConsoleKeepInFront = value;
            OnPropertyChanged();
        }
    }

    public bool LaunchAnimation
    {
        get => _services.Settings.LaunchAnimation;
        set
        {
            _services.Settings.LaunchAnimation = value;
            OnPropertyChanged();
        }
    }

    public bool ReturnAfterPlaying => _services.Settings.ReturnAfterPlaying;

    /// <summary>Firewall-Abfragen von Spielen abbrechen statt nach dem Admin-PIN zu fragen.</summary>
    public bool CancelFirewallPrompts
    {
        get => _services.Settings.CancelFirewallPrompts;
        set
        {
            _services.Settings.CancelFirewallPrompts = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Ob die Kopfzeile CPU, GPU und RAM zeigt.</summary>
    public bool ConsolePerformance
    {
        get => _services.Settings.ConsolePerformance;
        set
        {
            _services.Settings.ConsolePerformance = value;
            OnPropertyChanged();
        }
    }

    public string ConsoleSortText => ConsoleSort switch
    {
        ConsoleSort.Title => "Name",
        ConsoleSort.Playtime => "Spielzeit",
        _ => "Zuletzt gespielt",
    };

    /// <summary>Ob gerade ein Spiel startet, läuft oder beendet wird. Dann bleibt der Konsolenmodus im Hintergrund.</summary>
    public bool IsAnyGameActive => _tiles.Any(t => t.State != PlayState.Idle);

    /// <summary>Zuletzt gespielte zuerst, wie auf einer Konsole üblich; mit X auch nach Name oder Spielzeit.</summary>
    public ICollectionView ConsoleGames => _consoleView;

    private ListCollectionView CreateConsoleView() => new(_tiles)
    {
        Filter = item => IsConsoleGame((GameTileViewModel)item),
        CustomSort = Comparer<object>.Create((a, b) => CompareConsole((GameTileViewModel)a, (GameTileViewModel)b)),
    };

    private IEnumerable<GameTileViewModel> ConsoleTiles => ConsoleGames.Cast<GameTileViewModel>();

    private bool IsConsoleGame(GameTileViewModel tile) =>
        !tile.IsHidden && tile.UsesController && (!ConsoleFavoritesOnly || tile.IsFavorite);

    private int CompareConsole(GameTileViewModel left, GameTileViewModel right) => ConsoleSort switch
    {
        ConsoleSort.Title => CompareTitle(left, right),
        ConsoleSort.Playtime => left.TotalPlaytime == right.TotalPlaytime
            ? CompareRecent(left, right)
            : Nullable.Compare(right.TotalPlaytime, left.TotalPlaytime),
        _ => CompareRecent(left, right),
    };

    private static int CompareTitle(GameTileViewModel left, GameTileViewModel right) =>
        string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase);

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
            case PadButton.X:
                ConsoleSort = (ConsoleSort)(((int)ConsoleSort + 1) % Enum.GetValues<ConsoleSort>().Length);
                return UiSound.Tab;
            case PadButton.LeftTrigger or PadButton.RightTrigger:
                var back = button == PadButton.LeftTrigger;
                return JumpConsoleSelection(back ? -1 : 1) ? (back ? UiSound.JumpLeft : UiSound.JumpRight) : UiSound.Bump;
            default:
                return null;
        }
    }

    /// <summary>
    /// Großer Sprung mit LT/RT: nach Namen sortiert zum vorigen oder nächsten Anfangsbuchstaben,
    /// sonst um <see cref="ConsolePageSize"/> Spiele.
    /// </summary>
    /// <returns>Ob sich die Auswahl geändert hat.</returns>
    public bool JumpConsoleSelection(int direction)
    {
        var tiles = ConsoleTiles.ToList();
        if (tiles.Count == 0)
        {
            return false;
        }

        var index = Math.Max(0, ConsoleSelection is { } selected ? tiles.IndexOf(selected) : 0);
        int target;
        if (ConsoleSort == ConsoleSort.Title)
        {
            var initials = tiles.Select(t => InitialOf(t.Title)).ToList();
            target = direction > 0 ? NextGroup(initials, index) : PreviousGroup(initials, index);
        }
        else
        {
            target = Math.Clamp(index + (direction * ConsolePageSize), 0, tiles.Count - 1);
        }

        if (target == index && ConsoleSelection is not null)
        {
            return false;
        }

        ConsoleSelection = tiles[target];
        if (ConsoleSort == ConsoleSort.Title)
        {
            ConsoleJumped?.Invoke(this, InitialOf(tiles[target].Title));
        }

        return true;

        static int NextGroup(List<string> initials, int index)
        {
            var next = initials.FindIndex(index, i => i != initials[index]);
            return next < 0 ? index : next;
        }

        static int PreviousGroup(List<string> initials, int index)
        {
            var start = GroupStart(initials, index);
            return start == 0 ? 0 : GroupStart(initials, start - 1);
        }

        static int GroupStart(List<string> initials, int index)
        {
            while (index > 0 && initials[index - 1] == initials[index])
            {
                index--;
            }

            return index;
        }
    }

    /// <summary>Anfangsbuchstabe für die Sprünge: Umlaute zählen zum Grundbuchstaben, Ziffern und Zeichen zu "#".</summary>
    public static string InitialOf(string title)
    {
        var first = title.Normalize(NormalizationForm.FormD).FirstOrDefault(char.IsLetterOrDigit);
        return char.IsLetter(first) ? char.ToUpper(first, CultureInfo.CurrentCulture).ToString() : "#";
    }

    /// <summary>"Überrasch mich": wählt ein anderes Spiel zufällig und öffnet gleich seine Seite.</summary>
    /// <returns>Ob es ein Spiel zur Auswahl gab.</returns>
    public bool PickRandomConsoleGame(Random random)
    {
        var tiles = ConsoleTiles.ToList();
        if (tiles.Count == 0)
        {
            return false;
        }

        var others = tiles.Where(t => t != ConsoleSelection).ToList();
        ConsoleSelection = others.Count == 0 ? tiles[0] : others[random.Next(others.Count)];
        ConsoleFocusedButton = ConsolePlayButton;
        ConsoleShowsDetails = true;
        return true;
    }

    /// <summary>Fragt vor Energiesparmodus, Neustart oder Herunterfahren nach, auch wegen eines laufenden Spiels.</summary>
    public void RequestPower(PowerAction action)
    {
        var running = _tiles.FirstOrDefault(t => t.State != PlayState.Idle)?.Title;
        var (title, text, label) = action switch
        {
            PowerAction.Sleep => ("Energiesparmodus?", "Der PC schläft ein. Eine Taste oder die Maus weckt ihn wieder.", "Schlafen"),
            PowerAction.Restart => ("PC neu starten?", "Alle Programme werden geschlossen und der PC startet neu.", "Neu starten"),
            _ => ("PC herunterfahren?", "Alle Programme werden geschlossen und der PC schaltet sich aus.", "Herunterfahren"),
        };

        if (running is not null)
        {
            text += action == PowerAction.Sleep
                ? $" {running} läuft noch und pausiert so lange."
                : $" {running} läuft noch und wird dabei beendet.";
        }

        OpenDialog(new ConfirmViewModel(title, text, label, () =>
        {
            CloseDialog();
            _services.Desktop.Power(action);
            return Task.CompletedTask;
        }));
    }

    /// <summary>Kurze Meldung oben, z. B. wenn ein Controller verbunden wurde.</summary>
    public void Notify(string text) => ShowInfo(text);

    /// <summary>Text zum laufenden Spiel für die Kopfzeile, z. B. "Valheim · seit 12 Min.".</summary>
    public string? NowPlayingText(DateTime utcNow)
    {
        if (ConsoleNowPlaying is not { } tile)
        {
            return null;
        }

        if (tile.State == PlayState.Launching || tile.RunningSince is not { } since)
        {
            return $"{tile.Title} · wird gestartet";
        }

        var elapsed = utcNow - since;
        return elapsed.TotalMinutes < 1 ? $"{tile.Title} · gerade gestartet"
            : elapsed.TotalHours < 1 ? $"{tile.Title} · seit {(int)elapsed.TotalMinutes} Min."
            : $"{tile.Title} · seit {(int)elapsed.TotalHours}:{elapsed.Minutes:00} Std.";
    }

    private void UpdateNowPlaying() =>
        ConsoleNowPlaying = _tiles.Where(t => t.State != PlayState.Idle).OrderByDescending(t => t.State == PlayState.Running).FirstOrDefault();

    partial void OnConsoleSortChanged(ConsoleSort value)
    {
        _services.Settings.ConsoleSort = value;
        RefreshView();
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
