using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data.Common;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.App.Services;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Dienste, die das Hauptfenster braucht.</summary>
public sealed record LauncherServices(
    LibraryService Library,
    CoverService Covers,
    SteamGridDbClient SteamGridDb,
    LauncherDatabase Database,
    PlaytimeTracker Playtime,
    LauncherSettings Settings,
    IDesktop Desktop,
    UpdateService Updates);

/// <summary>Bibliothek mit Suche, Filtern und Spielstatus. Die Befehle der Kacheln stehen in MainViewModel.Actions.cs.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    /// <summary>Kürzerer Abstand, solange auf den Start oder das Ende eines Spiels gewartet wird.</summary>
    private static readonly TimeSpan ShortPollInterval = TimeSpan.FromSeconds(2);

    /// <summary>Gleich nach dem Schließen des Spielfensters, damit die Rückkehr zur Bibliothek nicht wartet.</summary>
    private static readonly TimeSpan ExitPollInterval = TimeSpan.FromSeconds(0.5);

    private DateTime _pollSoonUntil;

    private static readonly TimeSpan InfoDuration = TimeSpan.FromSeconds(5);

    /// <summary>Danach gilt ein Start als abgebrochen, z. B. weil im Store-Client eine Rückfrage geschlossen wurde.</summary>
    private static readonly TimeSpan LaunchGracePeriod = TimeSpan.FromSeconds(90);

    private readonly LauncherServices _services;
    private readonly Dictionary<string, GameState> _savedStates;
    private readonly ClientShutdownPolicy _clientShutdown = new();
    private readonly ObservableCollection<GameTileViewModel> _tiles = [];
    private readonly ListCollectionView _view;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _messageTimer;
    private bool _isPolling;
    private bool _isWindowVisible;
    private GameDetailsViewModel? _openDetails;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortByTitle))]
    private bool _sortByRecent;

    [ObservableProperty]
    private bool _onlyFavorites;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltered))]
    private bool _showHidden;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltered))]
    private StoreFilterOption _storeFilter;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isScanning;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _messageIsError;

    [ObservableProperty]
    private string _countText = "";

    /// <summary>Hinweis anstelle der Kacheln, wenn nichts anzuzeigen ist.</summary>
    [ObservableProperty]
    private string? _emptyText;

    /// <summary>Geöffneter Dialog über der Bibliothek, z. B. die Einstellungen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog), nameof(ConfirmDialog))]
    private object? _dialog;

    public MainViewModel(LauncherServices services)
    {
        _services = services;
        _savedStates = new Dictionary<string, GameState>(services.Database.LoadGameStates());
        _sortByRecent = services.Settings.SortByRecent;
        _showAsList = services.Settings.ShowAsList;
        _isConsoleMode = services.Settings.ConsoleMode;
        _consoleSort = services.Settings.ConsoleSort;
        StoreFilters = [new(null, "Alle Spiele"), .. services.Library.Providers.Select(p => new StoreFilterOption(p.Id, p.DisplayName))];
        _storeFilter = StoreFilters[0];

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_tiles);
        _view.Filter = item => IsVisible((GameTileViewModel)item);
        _view.CustomSort = Comparer<object>.Create((a, b) => Compare((GameTileViewModel)a, (GameTileViewModel)b));
        _consoleView = CreateConsoleView();

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PollInterval };
        _pollTimer.Tick += async (_, _) => await PollAsync();
        _messageTimer = new DispatcherTimer { Interval = InfoDuration };
        _messageTimer.Tick += (_, _) => CloseMessage();
    }

    public ICollectionView Games => _view;

    public IReadOnlyList<StoreFilterOption> StoreFilters { get; }

    /// <summary>Ob die Anzeige vom Normalfall abweicht; hebt den Filterknopf hervor.</summary>
    public bool IsFiltered => ShowHidden || StoreFilter?.ProviderId is not null;

    public bool HasDialog => Dialog is not null;

    /// <summary>Rückfrage wie "Spiel beenden?"; der Konsolenmodus zeigt nur diese Art von Dialog.</summary>
    public ConfirmViewModel? ConfirmDialog => Dialog as ConfirmViewModel;

    public bool SortByTitle
    {
        get => !SortByRecent;
        set => SortByRecent = !value;
    }

    /// <summary>Zuletzt gespielte sichtbare Spiele für das Menü im Infobereich.</summary>
    public IReadOnlyList<GameTileViewModel> RecentGames =>
        _tiles.Where(t => !t.IsHidden && t.LastPlayed is not null).OrderByDescending(t => t.LastPlayed).Take(5).ToList();

    private bool CanRefresh => !IsScanning;

    /// <summary>Beginnt mit der Überwachung. Sie läuft auch ohne Fenster weiter, um Spielzeit zu erfassen.</summary>
    public void StartMonitoring()
    {
        RestorePowerScheme();
        _pollTimer.Start();
        StartUpdateChecks();
    }

    /// <summary>Hält die Überwachung an und speichert laufende Sitzungen.</summary>
    public void StopMonitoring()
    {
        if (IsGameModeActive)
        {
            ExitGameMode();
        }

        _pollTimer.Stop();
        _updateTimer.Stop();
        _services.Playtime.Stop();
    }

    /// <summary>Cover belegen den meisten Speicher und werden nur für ein geöffnetes Fenster gehalten.</summary>
    public async Task SetWindowVisibleAsync(bool isVisible)
    {
        _isWindowVisible = isVisible;
        if (isVisible)
        {
            UpdateStage();
            await LoadVisibleCoversAsync();
            return;
        }

        _openDetails = null;
        Dialog = null;
        ClearStage();
        foreach (var tile in _tiles)
        {
            tile.ReleaseCover();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsScanning = true;
        UpdateSummary();
        try
        {
            var result = await _services.Library.ScanAsync();
            MergeGames(result.Games);
            if (result.FailedStores.Count > 0)
            {
                ShowError($"Nicht lesbar: {string.Join(", ", result.FailedStores)}. Die übrigen Spiele sind da.");
            }
        }
        finally
        {
            IsScanning = false;
            UpdateSummary();
            RefreshConsoleView();
            UpdateStage();
        }

        await PollAsync();
        await LoadVisibleCoversAsync();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void CloseMessage()
    {
        _messageTimer.Stop();
        Message = null;
    }

    /// <summary>Ein aus der Spielansicht geöffneter Dialog führt beim Schließen dorthin zurück.</summary>
    [RelayCommand]
    private void CloseDialog()
    {
        if (Dialog is GameDetailsViewModel)
        {
            _openDetails = null;
        }

        Dialog = _openDetails;
    }

    private void OpenDialog(object dialog)
    {
        _openDetails = dialog as GameDetailsViewModel ?? _openDetails;
        Dialog = dialog;
    }

    partial void OnSearchTextChanged(string value) => RefreshView();

    partial void OnShowHiddenChanged(bool value) => RefreshView();

    partial void OnOnlyFavoritesChanged(bool value) => RefreshView();

    partial void OnSortByRecentChanged(bool value)
    {
        _services.Settings.SortByRecent = value;
        RefreshView();
    }

    /// <summary>Strg+Klick hebt in WPF die Auswahl auf; dann wieder alle Spiele zeigen.</summary>
    partial void OnStoreFilterChanged(StoreFilterOption value)
    {
        if (value is null)
        {
            StoreFilter = StoreFilters[0];
            return;
        }

        RefreshView();
    }

    /// <summary>Vorhandene Kacheln bleiben erhalten, damit Cover und Auswahl beim Einlesen nicht flackern.</summary>
    private void MergeGames(IReadOnlyList<Game> games)
    {
        var existing = _tiles.ToDictionary(t => t.Game.Key);
        var found = games.Select(g => g.Key).ToHashSet();
        foreach (var tile in existing.Values.Where(t => !found.Contains(t.Game.Key)))
        {
            _tiles.Remove(tile);
        }

        foreach (var game in games)
        {
            if (existing.TryGetValue(game.Key, out var tile))
            {
                tile.Game = game;
            }
            else
            {
                _tiles.Add(new GameTileViewModel(game, this)
                {
                    UserState = _savedStates.GetValueOrDefault(game.Key) ?? new GameState(),
                    Playtime = _services.Playtime.TotalOf(game.Key),
                });
            }
        }

        _view.Refresh();
        RefreshConsoleView();
    }

    private async Task PollAsync()
    {
        if (_isPolling)
        {
            return;
        }

        _isPolling = true;
        try
        {
            var tiles = _tiles.ToList();
            var launching = tiles.Where(t => t.State == PlayState.Launching).Select(t => t.Game.ProviderId).ToList();

            // Dauerhaft laufende, ausgeblendete Programme wie Wallpaper Engine sollen keine Spielzeit sammeln.
            var tracked = tiles.Where(t => t.Game.Kind == EntryKind.Game || !t.IsHidden).Select(t => t.Game.Key).ToHashSet();

            var running = await Task.Run(() =>
            {
                var processes = ProcessSnapshot.Capture();
                var games = tiles.Select(t => t.Game).Where(g => _services.Library.ProviderFor(g).IsRunning(g, processes)).ToList();
                var now = DateTimeOffset.UtcNow;
                _services.Playtime.Update(games.Where(g => tracked.Contains(g.Key)).ToList(), now);
                CloseIdleClients(games.Select(g => g.ProviderId).Concat(launching).ToHashSet(), now);
                return games.Select(g => g.Key).ToHashSet();
            });

            ShowPlayStates(tiles, running);
        }
        catch (Exception e) when (e is Win32Exception or DbException)
        {
            Log.Error("Laufende Spiele nicht prüfbar", e);
        }
        finally
        {
            _isPolling = false;
        }
    }

    private void ShowPlayStates(IReadOnlyList<GameTileViewModel> tiles, IReadOnlySet<string> running)
    {
        var anyEnded = false;
        var started = new List<GameTileViewModel>();
        foreach (var tile in tiles)
        {
            if (running.Contains(tile.Game.Key))
            {
                tile.Playtime = _services.Playtime.TotalOf(tile.Game.Key);
                if (tile.State is PlayState.Idle or PlayState.Launching)
                {
                    tile.RunningSince = DateTime.UtcNow;
                    started.Add(tile);
                }

                if (tile.State != PlayState.Stopping)
                {
                    tile.State = PlayState.Running;
                }
                else if (DateTime.UtcNow - tile.StoppingSince > StopGracePeriod)
                {
                    OfferForcedStop(tile, "Vielleicht wartet es noch auf eine Antwort von dir.");
                }
            }
            else if (tile.State is PlayState.Running or PlayState.Stopping)
            {
                tile.State = PlayState.Idle;
                tile.Playtime = _services.Playtime.TotalOf(tile.Game.Key);
                anyEnded = true;
                _ = CloseLaunchSplashAsync(tile);
                ShowSessionSummary(tile);
            }
            else if (tile.State == PlayState.Launching && DateTime.UtcNow - tile.LaunchedAt > LaunchGracePeriod)
            {
                tile.State = PlayState.Idle;
                CancelLaunchSplash(tile);
            }
        }

        if (anyEnded && SortByRecent)
        {
            _view.Refresh();
        }

        if (anyEnded)
        {
            RefreshConsoleView();
        }

        UpdateStage();
        UpdateNowPlaying();
        _ = UpdateGameModeAsync(started);
        foreach (var tile in started)
        {
            OnGameStarted(tile);
        }
        if (anyEnded)
        {
            GameEnded?.Invoke(this, EventArgs.Empty);
        }

        UpdatePollInterval();
    }

    /// <summary>Nach dem Spielen eine kurze Bilanz, z. B. "Valheim beendet · 1 Std. 20 Min. gespielt".</summary>
    private void ShowSessionSummary(GameTileViewModel tile)
    {
        if (_services.Settings.SessionSummary && tile.RunningSince is { } since && DateTime.UtcNow - since >= TimeSpan.FromMinutes(1))
        {
            ShowInfo($"{tile.Title} beendet · {PlayedText.Duration(DateTime.UtcNow - since)} gespielt");
        }

        tile.RunningSince = null;
    }

    private void UpdatePollInterval()
    {
        var interval = DateTime.UtcNow < _pollSoonUntil ? ExitPollInterval
            : _tiles.Any(t => t.State is PlayState.Launching or PlayState.Stopping) ? ShortPollInterval
            : PollInterval;
        if (_pollTimer.Interval != interval)
        {
            _pollTimer.Interval = interval;
        }
    }

    private void CloseIdleClients(IReadOnlySet<string> busyProviders, DateTimeOffset now)
    {
        foreach (var provider in _clientShutdown.Update(_services.Library.Providers, busyProviders, now))
        {
            if (!_services.Settings.CloseClientsAfterPlaying)
            {
                continue;
            }

            Log.Info($"{provider.DisplayName} wird nach dem Spielen geschlossen");
            try
            {
                provider.CloseClient();
            }
            catch (Win32Exception e)
            {
                Log.Error($"{provider.DisplayName} ließ sich nicht schließen", e);
            }
        }
    }

    private async Task LoadVisibleCoversAsync()
    {
        if (_isWindowVisible)
        {
            Func<Game, Task<string?>>? search =
                _services.Settings.FindMissingCovers && _services.SteamGridDb.HasKey ? FindCoverOnlineAsync : null;
            var tiles = IsConsoleMode ? ConsoleTiles : _view.Cast<GameTileViewModel>();
            await Task.WhenAll(tiles.Select(t => t.LoadCoverAsync(_services.Covers, search)).ToList());
        }
    }

    private async Task<string?> FindCoverOnlineAsync(Game game)
    {
        try
        {
            return (await _services.SteamGridDb.FindCoversAsync(game)).FirstOrDefault() is { } cover
                ? await _services.Covers.DownloadAutomaticAsync(game, cover)
                : null;
        }
        catch (SteamGridDbException e)
        {
            Log.Info($"Kein Cover für {game.Title}: {e.Message}");
            return null;
        }
    }

    private bool IsVisible(GameTileViewModel tile) => PassesFilter(tile) && MatchesSearch(tile.Title, SearchText);

    private bool PassesFilter(GameTileViewModel tile) =>
        (ShowHidden || !tile.IsHidden)
        && (!OnlyFavorites || tile.IsFavorite)
        && (StoreFilter.ProviderId is null || StoreFilter.ProviderId == tile.Game.ProviderId);

    /// <summary>Jedes eingegebene Wort muss vorkommen; Groß-/Kleinschreibung und Akzente sind egal.</summary>
    private static bool MatchesSearch(string title, string search) =>
        search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            CultureInfo.CurrentCulture.CompareInfo.IndexOf(
                title, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    private int Compare(GameTileViewModel left, GameTileViewModel right)
    {
        var byDate = SortByRecent ? Nullable.Compare(right.LastPlayed, left.LastPlayed) : 0;
        return byDate != 0 ? byDate : string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase);
    }

    private void RefreshView()
    {
        _view.Refresh();
        RefreshConsoleView();
        UpdateSummary();
        UpdateStage();
        _ = LoadVisibleCoversAsync();
    }

    private void UpdateSummary()
    {
        var total = _tiles.Count(PassesFilter);
        var shown = _view.Count;
        CountText = shown == total ? $"{total}" : $"{shown} von {total}";
        EmptyText = (shown, total, IsScanning) switch
        {
            ( > 0, _, _) => null,
            (_, _, true) => "Spiele werden gesucht …",
            (_, > 0, _) => $"Kein Spiel passt zu „{SearchText.Trim()}“.",
            _ when OnlyFavorites => "Noch keine Favoriten. Markiere Spiele mit dem Stern auf der Kachel.",
            _ when StoreFilter.ProviderId is not null => $"Keine Spiele in „{StoreFilter.Name}“.",
            _ => "Keine installierten Spiele gefunden.",
        };
    }

    private void ShowInfo(string text)
    {
        MessageIsError = false;
        Message = text;
        _messageTimer.Stop();
        _messageTimer.Start();
    }

    /// <summary>Fehler bleiben stehen, bis sie geschlossen oder abgelöst werden.</summary>
    public void ShowError(string text)
    {
        _messageTimer.Stop();
        MessageIsError = true;
        Message = text;
    }
}
