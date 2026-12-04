using System.Windows.Threading;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly TempFolder _cache = new();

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

        model.ShowSoftware = true;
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

    private static List<string> Titles(MainViewModel model) => model.Games.Cast<GameTileViewModel>().Select(t => t.Title).ToList();

    private void OnUiThread(Func<MainViewModel, Task> test) => UiThread.Run(() =>
    {
        var covers = new CoverService(new HttpClient(), _cache.Path);
        return test(new MainViewModel(new LibraryService([_steam, _epic]), covers));
    });

    public void Dispose() => _cache.Dispose();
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