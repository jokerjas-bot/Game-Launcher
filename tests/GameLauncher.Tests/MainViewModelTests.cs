using System.Net;
using System.Windows.Threading;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Manual;

namespace GameLauncher.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly TempFolder _cache = new();
    private readonly FakeDesktop _desktop = new();
    private readonly LauncherDatabase _database;

    private readonly FakeProvider _steam = new("Steam", "Valheim", "Blender", "Pokémon")
    {
        Customize = g => g with
        {
            Kind = g.Title == "Blender" ? EntryKind.Software : EntryKind.Game,
            LastPlayed = g.Title == "Valheim" ? new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero) : null,
        },
    };

    private readonly FakeProvider _epic = new("Epic Games", "Rocket League")
    {
        Customize = g => g with { LastPlayed = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero) },
    };

    public MainViewModelTests() => _database = LauncherDatabase.Open(Path.Combine(_cache.Path, "library.db"), out _);

    [Fact]
    public void ZeigtAlleStoresGemeinsamUndFiltertNurAufWunsch() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["Pokémon", "Rocket League", "Valheim"], Titles(model));
        Assert.False(model.IsFiltered);

        model.StoreFilter = model.StoreFilters.Single(f => f.Name == "Epic Games");
        Assert.Equal(["Rocket League"], Titles(model));
        Assert.Equal("1", model.CountText);
        Assert.True(model.IsFiltered);

        model.StoreFilter = null!; // Strg+Klick auf die gewählte Zeile
        Assert.Equal(3, Titles(model).Count);

        model.ShowHidden = true;
        Assert.Contains("Blender", Titles(model));
    });

    [Fact]
    public void SortiertNachDatumUeberStoresHinweg() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        model.SortByRecent = true;
        Assert.Equal(["Rocket League", "Valheim", "Pokémon"], Titles(model));
    });

    [Fact]
    public void SucheIgnoriertAkzenteUndErklaertLeereTreffer() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        model.SearchText = "pokemon";
        Assert.Equal(["Pokémon"], Titles(model));
        Assert.Equal("1 von 3", model.CountText);

        model.SearchText = "xyz";
        Assert.Equal("Kein Spiel passt zu „xyz“.", model.EmptyText);
    });

    [Fact]
    public void KachelZeigtStartenUndLaufen() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        var tile = model.Games.Cast<GameTileViewModel>().Single(t => t.Title == "Rocket League");

        await model.PlayCommand.ExecuteAsync(tile);
        await model.PlayCommand.ExecuteAsync(tile); // zweiter Klick darf nicht erneut starten
        Assert.Equal(["Rocket League"], _epic.Launched);
        Assert.Equal(PlayState.Launching, tile.State);

        _epic.Running.Add("Rocket League");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(PlayState.Running, tile.State);

        _epic.Running.Clear();
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(PlayState.Idle, tile.State);
    });

    [Fact]
    public void FavoritenUndAusgeblendeteBleibenNachNeustart()
    {
        OnUiThread(async model =>
        {
            await model.RefreshCommand.ExecuteAsync(null);
            model.ToggleFavoriteCommand.Execute(Tile(model, "Valheim"));
            model.ToggleHiddenCommand.Execute(Tile(model, "Rocket League"));
            Assert.Equal(["Pokémon", "Valheim"], Titles(model));

            model.ShowHidden = true;
            model.ToggleHiddenCommand.Execute(Tile(model, "Blender"));
        });

        OnUiThread(async model =>
        {
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.Equal(["Blender", "Pokémon", "Valheim"], Titles(model));

            model.OnlyFavorites = true;
            Assert.Equal(["Valheim"], Titles(model));

            model.ToggleFavoriteCommand.Execute(Tile(model, "Valheim"));
            Assert.Contains("Noch keine Favoriten", model.EmptyText);
        });
    }

    [Fact]
    public void SpielVonHandHinzufuegenBearbeitenUndEntfernen() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        _desktop.Executable = _cache.Write("Mein Spiel.exe", "");

        model.AddGameCommand.Execute(null);
        var dialog = Assert.IsType<ManualGameViewModel>(model.Dialog);
        Assert.Equal("Mein Spiel", dialog.Title);
        dialog.Title = " ";
        Assert.False(dialog.SaveCommand.CanExecute(null));
        dialog.Title = "Abenteuer";
        await dialog.SaveCommand.ExecuteAsync(null);
        Assert.Null(model.Dialog);
        Assert.Equal("Abenteuer", Titles(model)[0]);

        model.AddGameCommand.Execute(null); // dieselbe Datei noch einmal
        Assert.Null(model.Dialog);
        Assert.Contains("schon in der Bibliothek", model.Message);

        model.EditGameCommand.Execute(Tile(model, "Abenteuer"));
        dialog = Assert.IsType<ManualGameViewModel>(model.Dialog);
        dialog.Title = "Zeitreise";
        await dialog.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Zeitreise", Titles(model)[^1]);

        model.RemoveGameCommand.Execute(Tile(model, "Zeitreise"));
        await Assert.IsType<ConfirmViewModel>(model.Dialog).ConfirmCommand.ExecuteAsync(null);
        Assert.DoesNotContain("Zeitreise", Titles(model));
        Assert.True(File.Exists(_desktop.Executable));
    });

    [Fact]
    public void EigenesCoverWirdGesetztUndZurueckgesetzt() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        await model.SetWindowVisibleAsync(true);
        var tile = Tile(model, "Valheim");

        _desktop.Image = _cache.Write("kein-bild.png", "Text");
        await model.ChooseCoverCommand.ExecuteAsync(tile);
        Assert.True(model.MessageIsError);
        Assert.False(tile.HasCustomCover);

        _desktop.Image = Path.Combine(_cache.Path, "bild.png");
        await File.WriteAllBytesAsync(_desktop.Image, TestImage);
        await model.ChooseCoverCommand.ExecuteAsync(tile);
        Assert.True(tile.HasCustomCover);
        Assert.NotNull(tile.Cover);

        await model.SetWindowVisibleAsync(false);
        Assert.Null(tile.Cover);
        await model.SetWindowVisibleAsync(true);
        Assert.NotNull(tile.Cover);

        await model.ResetCoverCommand.ExecuteAsync(tile);
        Assert.False(tile.HasCustomCover);
        Assert.Null(tile.Cover);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_cache.Path, "Eigene")));
    });

    [Fact]
    public void OhneApiKeyFuehrtDieCoverSucheZuDenEinstellungen() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        await model.SearchCoverCommand.ExecuteAsync(Tile(model, "Valheim"));

        var settings = Assert.IsType<SettingsViewModel>(model.Dialog);
        Assert.False(await settings.SaveKeyAsync("falsch")); // Attrappe lehnt jeden Key ab
        Assert.Contains("abgelehnt", settings.KeyStatus);
        Assert.False(settings.HasKey);
    });

    [Fact]
    public void OeffnetStoreClientUndOrdner() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        model.OpenInClientCommand.Execute(Tile(model, "Valheim"));
        model.OpenFolderCommand.Execute(Tile(model, "Valheim"));

        Assert.Equal(["Valheim"], _steam.Opened);
        Assert.Single(_desktop.OpenedFolders);
        Assert.Equal(["Rocket League", "Valheim"], model.RecentGames.Select(t => t.Title));
    });

    /// <summary>PNG mit einem einzigen Pixel.</summary>
    private static readonly byte[] TestImage = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static GameTileViewModel Tile(MainViewModel model, string title) =>
        model.Games.Cast<GameTileViewModel>().Single(t => t.Title == title);

    private static List<string> Titles(MainViewModel model) => model.Games.Cast<GameTileViewModel>().Select(t => t.Title).ToList();

    private void OnUiThread(Func<MainViewModel, Task> test) => UiThread.Run(() =>
    {
        var http = new HttpClient(new FakeHandler(_ => (HttpStatusCode.Unauthorized, [])));
        var settings = new LauncherSettings(_database);
        return test(new MainViewModel(new LauncherServices(
            new LibraryService([_steam, _epic, new ManualProvider(_database)]),
            new CoverService(http, _cache.Path),
            new SteamGridDbClient(http, () => settings.SteamGridDbKey),
            _database,
            new PlaytimeTracker(_database),
            settings,
            _desktop,
            TestUpdates.Create(http, _cache.Path))));
    });

    public void Dispose()
    {
        _database.Dispose();
        _cache.Dispose();
    }
}

/// <summary>Führt einen Test wie in der App auf einem STA-Thread mit Nachrichtenschleife aus.</summary>
internal static class UiThread
{
    public static void Run(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception e)
                {
                    failure = e;
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}