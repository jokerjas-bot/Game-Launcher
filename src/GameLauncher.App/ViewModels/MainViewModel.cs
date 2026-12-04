using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.Core;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan InfoDuration = TimeSpan.FromSeconds(5);

    /// <summary>Danach gilt ein Start als abgebrochen, z. B. weil im Store-Client eine Rückfrage geschlossen wurde.</summary>
    private static readonly TimeSpan LaunchGracePeriod = TimeSpan.FromSeconds(90);

    private readonly LibraryService _library;
    private readonly CoverService _covers;
    private readonly ObservableCollection<GameTileViewModel> _tiles = [];
    private readonly ListCollectionView _view;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _messageTimer;
    private bool _isCheckingStatus;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private bool _sortByRecent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltered))]
    private bool _showSoftware;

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

    public MainViewModel(LibraryService library, CoverService covers)
    {
        _library = library;
        _covers = covers;
        StoreFilters = [new(null, "Alle Spiele"), .. library.Providers.Select(p => new StoreFilterOption(p.Id, p.DisplayName))];
        _storeFilter = StoreFilters[0];
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_tiles);
        _view.Filter = item => IsVisible((GameTileViewModel)item);
        ApplySorting();

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = StatusInterval };
        _statusTimer.Tick += async (_, _) => await UpdatePlayStatesAsync();
        _messageTimer = new DispatcherTimer { Interval = InfoDuration };
        _messageTimer.Tick += (_, _) => CloseMessage();
    }

    public ICollectionView Games => _view;

    public IReadOnlyList<StoreFilterOption> StoreFilters { get; }

    /// <summary>Ob die Anzeige vom Normalfall abweicht; hebt den Filterknopf hervor.</summary>
    public bool IsFiltered => ShowSoftware || StoreFilter.ProviderId is not null;

    /// <summary>Im Hintergrund wird nichts abgefragt, damit der Launcher neben einem Spiel keine Leistung kostet.</summary>
    public bool IsWindowVisible
    {
        set
        {
            _statusTimer.IsEnabled = value;
            if (value)
            {
                _ = UpdatePlayStatesAsync();
            }
        }
    }

    private bool CanRefresh => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsScanning = true;
        UpdateSummary();
        try
        {
            var result = await _library.ScanAsync();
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
        }

        await UpdatePlayStatesAsync();
        await Task.WhenAll(_tiles.Select(t => t.LoadCoverAsync(_covers)).ToList());
    }

    [RelayCommand]
    private async Task PlayAsync(GameTileViewModel? tile)
    {
        if (tile is not { CanPlay: true })
        {
            return;
        }

        tile.State = PlayState.Launching;
        tile.LaunchedAt = DateTime.UtcNow;
        try
        {
            await _library.ProviderFor(tile.Game).LaunchAsync(tile.Game, new Progress<string>(ShowInfo));
            tile.LaunchedAt = DateTime.UtcNow;
        }
        catch (LaunchException e)
        {
            Log.Error($"Start von {tile.Title} fehlgeschlagen", e);
            tile.State = PlayState.Idle;
            ShowError(e.Message);
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void CloseMessage()
    {
        _messageTimer.Stop();
        Message = null;
    }

    partial void OnSearchTextChanged(string value) => RefreshView();

    partial void OnShowSoftwareChanged(bool value) => RefreshView();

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

    partial void OnSortByRecentChanged(bool value) => ApplySorting();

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
                _tiles.Add(new GameTileViewModel(game));
            }
        }

        _view.Refresh();
    }

    private async Task UpdatePlayStatesAsync()
    {
        if (_isCheckingStatus)
        {
            return;
        }

        _isCheckingStatus = true;
        try
        {
            var tiles = _tiles.ToList();
            var running = await Task.Run(() =>
            {
                var processes = ProcessSnapshot.Capture();
                return tiles
                    .Select(t => t.Game)
                    .Where(g => _library.ProviderFor(g).IsRunning(g, processes))
                    .Select(g => g.Key)
                    .ToHashSet();
            });

            foreach (var tile in tiles)
            {
                if (running.Contains(tile.Game.Key))
                {
                    tile.State = PlayState.Running;
                }
                else if (tile.State == PlayState.Running || HasLaunchExpired(tile))
                {
                    tile.State = PlayState.Idle;
                }
            }
        }
        finally
        {
            _isCheckingStatus = false;
        }
    }

    private static bool HasLaunchExpired(GameTileViewModel tile) =>
        tile.State == PlayState.Launching && DateTime.UtcNow - tile.LaunchedAt > LaunchGracePeriod;

    private bool IsVisible(GameTileViewModel tile) => PassesFilter(tile) && MatchesSearch(tile.Title, SearchText);

    private bool PassesFilter(GameTileViewModel tile) =>
        (ShowSoftware || tile.Game.Kind == EntryKind.Game)
        && (StoreFilter.ProviderId is null || StoreFilter.ProviderId == tile.Game.ProviderId);

    /// <summary>Jedes eingegebene Wort muss vorkommen; Groß-/Kleinschreibung und Akzente sind egal.</summary>
    private static bool MatchesSearch(string title, string search) =>
        search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            CultureInfo.CurrentCulture.CompareInfo.IndexOf(
                title, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    private void ApplySorting()
    {
        _view.CustomSort = Comparer<object>.Create((a, b) =>
        {
            var (left, right) = (((GameTileViewModel)a).Game, ((GameTileViewModel)b).Game);
            var byDate = SortByRecent
                ? Nullable.Compare(right.LastPlayed, left.LastPlayed)
                : 0;
            return byDate != 0 ? byDate : string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase);
        });
    }

    private void RefreshView()
    {
        _view.Refresh();
        UpdateSummary();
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
            (_, 0, _) => StoreFilter.ProviderId is null ? "Keine installierten Spiele gefunden." : $"Keine installierten Spiele von {StoreFilter.Name}.",
            _ => $"Kein Spiel passt zu „{SearchText.Trim()}“.",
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
    private void ShowError(string text)
    {
        _messageTimer.Stop();
        MessageIsError = true;
        Message = text;
    }
}
