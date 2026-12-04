using GameLauncher.App.Services;
using GameLauncher.Core;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Manual;

namespace GameLauncher.Tests;

/// <summary>Frische Datenbank in einem Ordner, der nach dem Test verschwindet.</summary>
public abstract class DatabaseTest : IDisposable
{
    protected static readonly DateTimeOffset Start = new(2026, 12, 4, 18, 0, 0, TimeSpan.Zero);

    private readonly TempFolder _folder = new();

    protected DatabaseTest() => Database = Reopen();

    protected string Folder => _folder.Path;

    protected string DatabaseFile => Path.Combine(Folder, "library.db");

    protected LauncherDatabase Database { get; private set; }

    protected LauncherDatabase Reopen()
    {
        Database?.Dispose();
        return Database = LauncherDatabase.Open(DatabaseFile, out _);
    }

    protected static Game GameOf(string title) =>
        new() { ProviderId = "test", StoreId = title, Title = title, InstallDirectory = "" };

    public void Dispose()
    {
        Database.Dispose();
        _folder.Dispose();
        GC.SuppressFinalize(this);
    }
}

public sealed class LauncherDatabaseTests : DatabaseTest
{
    [Fact]
    public void BehaeltAlleAngabenNachNeustart()
    {
        Database.SaveGameState("steam:1", new GameState(IsFavorite: true, IsHidden: false, CustomCover: "a.img"));
        Database.SaveGameState("steam:1", new GameState(IsFavorite: false, IsHidden: null, CustomCover: "b.img"));
        Database.SaveManualGame(new ManualGame("x", "Alt", @"C:\a.exe", ""));
        Database.SaveManualGame(new ManualGame("x", "Neu", @"C:\b.exe", "-fenster"));
        Database.SetSetting("a", "1");
        Database.SetSetting("b", "2");
        Database.SetSetting("b", null);

        var reopened = Reopen();

        Assert.Equal(new GameState(false, null, "b.img"), reopened.LoadGameStates()["steam:1"]);
        Assert.Equal(new ManualGame("x", "Neu", @"C:\b.exe", "-fenster"), Assert.Single(reopened.LoadManualGames()));
        Assert.Equal("1", reopened.GetSetting("a"));
        Assert.Null(reopened.GetSetting("b"));
    }

    [Fact]
    public void LegtBeschaedigteDateiBeiseiteUndStartetNeu()
    {
        Database.Dispose();
        File.WriteAllText(DatabaseFile, new string('x', 5000));

        using var database = LauncherDatabase.Open(DatabaseFile, out var wasReset);

        Assert.True(wasReset);
        Assert.Empty(database.LoadGameStates());
        Assert.Single(Directory.EnumerateFiles(Folder, "library.db.defekt-*"));
    }

    [Fact]
    public void ApiKeyLiegtVerschluesseltInDerDatenbank()
    {
        new LauncherSettings(Database).SteamGridDbKey = " geheim123 ";

        Assert.Equal("geheim123", new LauncherSettings(Reopen()).SteamGridDbKey);
        Assert.DoesNotContain("geheim123", Database.GetSetting("steamgriddb_key"));

        Database.SetSetting("steamgriddb_key", "kaputt");
        Assert.Null(new LauncherSettings(Database).SteamGridDbKey);
    }

    [Fact]
    public void MerktSichFenstergroesse()
    {
        new LauncherSettings(Database).WindowLayout = (new System.Windows.Size(1400.4, 900), true);
        Assert.Equal((new System.Windows.Size(1400, 900), true), new LauncherSettings(Reopen()).WindowLayout);

        Database.SetSetting("window_layout", "NaN;5;1");
        Assert.Null(new LauncherSettings(Database).WindowLayout);
    }
}

public sealed class PlaytimeTrackerTests : DatabaseTest
{
    private static readonly Game Valheim = GameOf("Valheim");

    [Fact]
    public void ZaehltSitzungenUeberNeustartsZusammen()
    {
        Play(new PlaytimeTracker(Database), from: 0, to: 600);
        var tracker = new PlaytimeTracker(Reopen());
        Assert.Equal(TimeSpan.FromMinutes(10), tracker.TotalOf(Valheim.Key)!.Total);

        Play(tracker, from: 3600, to: 3660);

        var total = tracker.TotalOf(Valheim.Key)!;
        Assert.Equal(TimeSpan.FromMinutes(11), total.Total);
        Assert.Equal(Start.AddSeconds(3660), total.LastPlayed);
        Assert.Equal(total, Reopen().LoadPlaytimes()[Valheim.Key]);
    }

    [Fact]
    public void ZaehltAbgebrocheneStartsNicht()
    {
        var tracker = new PlaytimeTracker(Database);
        Play(tracker, from: 0, to: 15);

        Assert.Null(tracker.TotalOf(Valheim.Key));
        Assert.Empty(Database.LoadPlaytimes());
    }

    [Fact]
    public void ZaehltRuhezustandNichtMit()
    {
        var tracker = new PlaytimeTracker(Database);
        Run(tracker, from: 0, to: 60);
        Run(tracker, from: 8 * 3600, to: (8 * 3600) + 60);
        tracker.Stop();

        Assert.Equal(TimeSpan.FromMinutes(2), tracker.TotalOf(Valheim.Key)!.Total);
    }

    [Fact]
    public void SichertLaufendeSitzungFuerDenFallEinesAbsturzes()
    {
        Run(new PlaytimeTracker(Database), from: 0, to: 300); // kein Stop()

        Assert.InRange(Reopen().LoadPlaytimes()[Valheim.Key].Total, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
    }

    private static void Play(PlaytimeTracker tracker, int from, int to)
    {
        Run(tracker, from, to);
        tracker.Update([], Start.AddSeconds(to + 5));
    }

    private static void Run(PlaytimeTracker tracker, int from, int to)
    {
        for (var second = from; second <= to; second += 5)
        {
            tracker.Update([Valheim], Start.AddSeconds(second));
        }
    }
}

public sealed class ClientShutdownPolicyTests : DatabaseTest
{
    private readonly ClientShutdownPolicy _policy = new();
    private readonly FakeProvider _steam = new("steam") { ClientStartedByLauncher = true };

    [Fact]
    public void SchliesstErstNachDemSpielUndDerWartezeit()
    {
        Assert.Empty(Update(0, busy: false)); // Client läuft, aber noch kein Spiel
        Assert.Empty(Update(100, busy: true));
        Assert.Empty(Update(200, busy: false));
        Assert.Empty(Update(250, busy: false));
        Assert.Equal([_steam], Update(261, busy: false));
        Assert.Empty(Update(400, busy: false)); // nur einmal
    }

    [Fact]
    public void NeuerSpielstartSetztWartezeitZurueck()
    {
        Update(0, busy: true);
        Update(5, busy: false);
        Update(50, busy: true);
        Update(55, busy: false);
        Assert.Empty(Update(70, busy: false));
    }

    [Fact]
    public void LaesstVomNutzerGestarteteClientsInRuhe()
    {
        _steam.ClientStartedByLauncher = false;
        Update(0, busy: true);
        Update(5, busy: false);
        Assert.Empty(Update(500, busy: false));
    }

    private IReadOnlyList<IStoreProvider> Update(int second, bool busy) =>
        _policy.Update([_steam], busy ? new HashSet<string> { "steam" } : [], Start.AddSeconds(second));
}

public sealed class ManualProviderTests : DatabaseTest
{
    [Fact]
    public async Task ZeigtNurSpieleDerenDateiDaIst()
    {
        var file = Path.Combine(Folder, "Spiel.exe");
        File.WriteAllText(file, "");
        Database.SaveManualGame(new ManualGame("1", "Mein Spiel", file, ""));
        Database.SaveManualGame(new ManualGame("2", "Weg", Path.Combine(Folder, "weg.exe"), ""));
        var provider = new ManualProvider(Database);

        var game = Assert.Single(provider.DetectGames());

        Assert.Equal("manual:1", game.Key);
        Assert.Equal(Folder, game.InstallDirectory);
        Assert.Equal(["Spiel.exe"], game.InstalledExecutables);
        Assert.False(((IStoreProvider)provider).CanOpenInClient);

        File.Delete(file);
        var error = await Assert.ThrowsAsync<LaunchException>(() => provider.LaunchAsync(game));
        Assert.Contains("nicht gefunden", error.Message);
    }
}
