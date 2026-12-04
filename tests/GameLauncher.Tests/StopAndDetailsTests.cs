using System.Diagnostics;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

/// <summary>Beenden und große Ansicht, geprüft mit einem harmlosen Windows-Programm anstelle eines Spiels.</summary>
public sealed class StopAndDetailsTests : DatabaseTest
{
    private readonly FakeDesktop _desktop = new();
    private readonly FakeProvider _store;
    private Process? _game;

    public StopAndDetailsTests() => _store = new FakeProvider("Store", "Testspiel")
    {
        Customize = g => g with
        {
            InstallDirectory = Path.Combine(Folder, "Spiel"),
            Info = new GameInfo
            {
                Developer = "Studio",
                Publisher = "Studio",
                ReleaseDate = new DateTimeOffset(2021, 2, 2, 12, 0, 0, TimeSpan.Zero),
                Genres = ["Action", "Indie"],
                ReviewPercent = 93,
                StorePlaytime = TimeSpan.FromHours(10),
            },
        },
    };

    [Fact]
    public void BeendetErstNachRueckfrageUndNurProzesseDesSpiels() => OnUiThread(async model =>
    {
        var tile = await RunGameAsync(model);
        Assert.Equal("BEENDEN", tile.PlayLabel);

        model.PlayOrStopCommand.Execute(tile);
        Assert.Empty(_desktop.ClosedProcesses);
        await Confirm(model);

        Assert.Equal([_game!.Id], _desktop.ClosedProcesses);
        Assert.Equal(PlayState.Stopping, tile.State);
        Assert.Null(model.Dialog);

        _store.Running.Clear();
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(PlayState.Idle, tile.State);
        Assert.Empty(_desktop.TerminatedProcesses);
    });

    [Fact]
    public void ErzwingtNurNachZweiterRueckfrage() => OnUiThread(async model =>
    {
        var tile = await RunGameAsync(model);
        model.PlayOrStopCommand.Execute(tile);
        await Confirm(model);

        tile.StoppingSince = DateTime.UtcNow.AddMinutes(-1);
        await model.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Testspiel läuft noch", Assert.IsType<ConfirmViewModel>(model.Dialog).Title);
        Assert.Equal(PlayState.Running, tile.State);
        Assert.Empty(_desktop.TerminatedProcesses);
        await Confirm(model);
        Assert.Equal([_game!.Id], _desktop.TerminatedProcesses);
    });

    [Fact]
    public void RiotSpieleWerdenNieVonAussenBeendet()
    {
        Assert.False(new Providers.Riot.RiotProvider().CanStop);
        _store.CanStop = false;
        OnUiThread(async model =>
        {
            var tile = await RunGameAsync(model);
            Assert.Equal("LÄUFT", tile.PlayLabel);
            Assert.False(tile.CanPlayOrStop);

            model.PlayOrStopCommand.Execute(tile);
            Assert.Null(model.Dialog);
            Assert.Empty(_desktop.ClosedProcesses);
        });
    }

    [Fact]
    public void ZeigtWennImClientNochEinKlickNoetigIst() => UiThread.Run(async () =>
    {
        var store = new FakeProvider("Store", "Testspiel") { LaunchHint = "Im Client klicken" };
        var http = new HttpClient(new FakeHandler(_ => (System.Net.HttpStatusCode.NotFound, [])));
        var model = new MainViewModel(new LauncherServices(
            new LibraryService([store]), new CoverService(http, Path.Combine(Folder, "Cover")), new SteamGridDbClient(http, () => null),
            Database, new PlaytimeTracker(Database), new LauncherSettings(Database), _desktop, TestUpdates.Create(http, Folder)));
        await model.RefreshCommand.ExecuteAsync(null);
        var tile = model.Games.Cast<GameTileViewModel>().Single();

        await model.PlayCommand.ExecuteAsync(tile);

        Assert.Equal("Im Client klicken", tile.Subtitle);
    });

    [Fact]
    public void ErzwungenesBeendenBeendetDenProzess()
    {
        StartGame();
        Assert.True(new Desktop().Terminate([_game!.Id]));
        Assert.True(_game.WaitForExit(5000));
    }

    [Fact]
    public void BeendenSchliesstDasFensterWieMitDemX() => UiThread.Run(async () =>
    {
        var closing = false;
        var window = new System.Windows.Window { Left = -20000, Top = -20000, Width = 100, Height = 100, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
        window.Closing += (_, _) => closing = true;
        window.Show();

        Assert.Equal(1, new Desktop().CloseWindows([Environment.ProcessId]));
        for (var i = 0; i < 50 && !closing; i++)
        {
            await Task.Delay(50);
        }

        Assert.True(closing);
    });

    [Fact]
    public void GrosseAnsichtZeigtAngabenUndSitzungen() => OnUiThread(async model =>
    {
        Directory.CreateDirectory(Path.Combine(Folder, "Spiel"));
        File.WriteAllBytes(Path.Combine(Folder, "Spiel", "daten.bin"), new byte[3 << 20]);
        var now = DateTimeOffset.Now;
        Database.AddSession("Store:Testspiel", "Testspiel", now.AddDays(-40), now.AddDays(-40).AddHours(1));
        Database.AddSession("Store:Testspiel", "Testspiel", now.AddHours(-2), now.AddMinutes(-30));
        await model.RefreshCommand.ExecuteAsync(null);
        var tile = model.Games.Cast<GameTileViewModel>().Single();

        await model.ShowDetailsCommand.ExecuteAsync(tile);

        var details = Assert.IsType<GameDetailsViewModel>(model.Dialog);
        Assert.Equal("Studio · 2021", details.Subtitle);
        Assert.Equal("10 Std.", Value(details.Statistics, "Spielzeit")); // Steam kennt mehr als der Launcher
        Assert.Equal("1,5 Std.", Value(details.Statistics, "Letzte 14 Tage"));
        Assert.Equal("Action, Indie", Value(details.Facts, "Genre"));
        Assert.Equal("93 % positiv", Value(details.Facts, "Bewertung"));
        Assert.Equal("3 MB", Value(details.Facts, "Größe"));
        Assert.DoesNotContain(details.Facts, f => f.Label is "Publisher" or "Modus");
        Assert.Equal(["1,5 Std.", "1 Std."], details.Sessions.Select(s => s.Value));
    });

    [Fact]
    public void DialogeAusDerGrossenAnsichtFuehrenDorthinZurueck() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        await model.ShowDetailsCommand.ExecuteAsync(model.Games.Cast<GameTileViewModel>().Single());
        var details = model.Dialog;

        model.OpenSettingsCommand.Execute(null);
        model.CloseDialogCommand.Execute(null);
        Assert.Same(details, model.Dialog);

        model.CloseDialogCommand.Execute(null);
        Assert.Null(model.Dialog);
    });

    private static string Value(IEnumerable<Fact> facts, string label) => facts.Single(f => f.Label == label).Value;

    private static Task Confirm(MainViewModel model) =>
        Assert.IsType<ConfirmViewModel>(model.Dialog).ConfirmCommand.ExecuteAsync(null);

    private async Task<GameTileViewModel> RunGameAsync(MainViewModel model)
    {
        StartGame();
        _store.Running.Add("Testspiel");
        await model.SetWindowVisibleAsync(true);
        await model.RefreshCommand.ExecuteAsync(null);
        return model.Games.Cast<GameTileViewModel>().Single();
    }

    private void StartGame()
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(Folder, "Spiel")).FullName, "Testspiel.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), file);
        _game = Process.Start(new ProcessStartInfo(file, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false });
    }

    private void OnUiThread(Func<MainViewModel, Task> test)
    {
        try
        {
            UiThread.Run(() =>
            {
                var http = new HttpClient(new FakeHandler(_ => (System.Net.HttpStatusCode.NotFound, [])));
                return test(new MainViewModel(new LauncherServices(
                    new LibraryService([_store]), new CoverService(http, Path.Combine(Folder, "Cover")), new SteamGridDbClient(http, () => null),
                    Database, new PlaytimeTracker(Database), new LauncherSettings(Database), _desktop, TestUpdates.Create(http, Folder))));
            });
        }
        finally
        {
            if (_game is { HasExited: false })
            {
                _game.Kill();
                _game.WaitForExit();
            }
        }
    }
}
