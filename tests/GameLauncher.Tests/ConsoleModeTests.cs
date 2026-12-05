using System.Net;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using Microsoft.Data.Sqlite;

namespace GameLauncher.Tests;

public sealed class PadReaderTests
{
    private const ushort A = 0x1000;
    private const ushort DpadRight = 0x0008;

    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);

    [Fact]
    public void MeldetEinenDruckNurEinmal()
    {
        var reader = new PadReader();
        Assert.Equal([PadButton.A], reader.Read(A, 0, 0, TimeSpan.Zero));
        Assert.Empty(reader.Read(A, 0, 0, Frame));
        Assert.Empty(reader.Read(0, 0, 0, Frame * 2));
        Assert.Equal([PadButton.A], reader.Read(A, 0, 0, Frame * 3));
    }

    [Fact]
    public void RichtungWiederholtSichBeimFesthalten()
    {
        var reader = new PadReader();
        var pressed = new List<PadButton>();
        for (var time = TimeSpan.Zero; time <= TimeSpan.FromMilliseconds(800); time += Frame)
        {
            pressed.AddRange(reader.Read(DpadRight, 0, 0, time));
        }

        // Erster Druck, nach 400 ms die erste Wiederholung, danach alle 110 ms.
        Assert.Equal(5, pressed.Count);
        Assert.All(pressed, b => Assert.Equal(PadButton.Right, b));
    }

    [Fact]
    public void StickZaehltErstAbDeutlicherAuslenkung()
    {
        var reader = new PadReader();
        Assert.Empty(reader.Read(0, 9000, -9000, TimeSpan.Zero)); // Ruhelage alter Sticks
        Assert.Equal([PadButton.Left], reader.Read(0, -30000, 0, Frame));
        Assert.Equal([PadButton.Down], reader.Read(0, 0, -30000, Frame * 2));
    }

    [Fact]
    public void TasteGiltNachResetWiederAlsNeu()
    {
        var reader = new PadReader();
        reader.Read(A, 0, 0, TimeSpan.Zero);
        reader.Reset();
        Assert.Equal([PadButton.A], reader.Read(A, 0, 0, Frame));
    }
}

public sealed class UiSoundsTests
{
    public static IEnumerable<object[]> AllSounds => Enum.GetValues<UiSound>().Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(AllSounds))]
    public void ErzeugtWeicheLeiseWaveDatei(UiSound sound)
    {
        var wave = UiSounds.CreateWave(sound);
        Assert.Equal("RIFF"u8.ToArray(), wave[..4]);
        Assert.Equal("WAVE"u8.ToArray(), wave[8..12]);

        var samples = Enumerable.Range(0, (wave.Length - 44) / 2).Select(i => BitConverter.ToInt16(wave, 44 + (i * 2))).ToList();
        Assert.InRange(samples.Count / (double)UiSounds.SampleRate, 0.1, 3); // mit Ausklang und etwas Hall
        Assert.InRange(samples.Max(s => Math.Abs((int)s)), 1000, short.MaxValue / 3); // hörbar, aber leise
        Assert.InRange(Math.Abs((int)samples[^1]), 0, 50); // kein Knacken am Ende
        Assert.InRange(Math.Abs((int)samples[0]), 0, 200); // und keins am Anfang
    }
}

public sealed class UiSoundPitchTests
{
    [Theory]
    [InlineData(UiSound.MoveLeft, UiSound.MoveRight)]
    [InlineData(UiSound.ButtonLeft, UiSound.ButtonRight)]
    [InlineData(UiSound.MenuDown, UiSound.MenuUp)]
    public void RechtsUndObenKlingenEtwasHoeher(UiSound lower, UiSound higher)
    {
        var ratio = Pitch(higher) / Pitch(lower);
        Assert.InRange(ratio, 1.08, 1.16); // ein Ganzton, also nur ein kleiner Unterschied
    }

    [Fact]
    public void KeinTonIstSchrill()
    {
        foreach (var sound in Enum.GetValues<UiSound>())
        {
            Assert.InRange(Pitch(sound), 60, 700);
        }
    }

    /// <summary>Tonhöhe über die Nulldurchgänge in den ersten 60 ms, wo der Grundton am lautesten ist.</summary>
    private static double Pitch(UiSound sound)
    {
        var samples = UiSounds.Render(sound)[..(UiSounds.SampleRate * 60 / 1000)];
        var crossings = samples.Zip(samples.Skip(1)).Count(p => p.First < 0 && p.Second >= 0);
        return crossings / 0.06;
    }
}

public sealed class ConsoleModeTests : IDisposable
{
    private readonly TempFolder _cache = new();
    private readonly LauncherDatabase _database;

    private readonly FakeProvider _steam = new("Steam", "Valheim", "Descenders", "Bloons TD 6", "Blender")
    {
        Customize = g => g with
        {
            Kind = g.Title == "Blender" ? EntryKind.Software : EntryKind.Game,
            LastPlayed = g.Title switch
            {
                "Descenders" => new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero),
                "Valheim" => new DateTimeOffset(2026, 11, 13, 0, 0, 0, TimeSpan.Zero),
                _ => null,
            },
            Info = new GameInfo
            {
                ControllerSupport = g.Title switch
                {
                    "Valheim" or "Blender" => ControllerSupport.Full,
                    "Descenders" => ControllerSupport.Partial,
                    _ => null,
                },
            },
        },
    };

    // Epic nennt keine Controller-Unterstützung.
    private readonly FakeProvider _epic = new("Epic Games", "Rocket League");

    public ConsoleModeTests() => _database = LauncherDatabase.Open(Path.Combine(_cache.Path, "library.db"), out _);

    [Fact]
    public void ZeigtNurSpieleMitControllerZuletztGespieltZuerst() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["Descenders", "Valheim"], Titles(model));
        Assert.Equal("2 Spiele", model.ConsoleCountText);
        Assert.Equal("Voll unterstützt", Tile(model, "Valheim").ControllerText);
        Assert.Null(Tile(model, "Rocket League").ControllerText);
    });

    [Fact]
    public void EigeneFreigabeGiltVorDemStoreUndBleibtGespeichert()
    {
        OnUiThread(async model =>
        {
            await model.RefreshCommand.ExecuteAsync(null);
            model.ToggleControllerCommand.Execute(Tile(model, "Rocket League"));
            model.ToggleControllerCommand.Execute(Tile(model, "Valheim"));
            Assert.Equal(["Descenders", "Rocket League"], Titles(model));
            Assert.Equal("Von dir freigegeben", Tile(model, "Rocket League").ControllerText);
            Assert.Equal("Im Konsolenmodus zeigen", Tile(model, "Valheim").ControllerLabel);
        });

        OnUiThread(async model =>
        {
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.Equal(["Descenders", "Rocket League"], Titles(model));

            // Zurück zur Angabe des Stores: dann wird nichts Eigenes mehr gespeichert.
            model.ToggleControllerCommand.Execute(Tile(model, "Valheim"));
            Assert.Null(Tile(model, "Valheim").UserState.UsesController);
        });
    }

    [Fact]
    public void ReiterFavoritenUndBlaetternAmRand() => OnUiThread(async model =>
    {
        model.IsConsoleMode = true;
        await model.SetWindowVisibleAsync(true);
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Descenders", model.ConsoleSelection?.Title);

        model.MoveConsoleSelection(-1);
        Assert.Equal(0, model.ConsoleSelectionIndex);
        model.MoveConsoleSelection(1);
        model.MoveConsoleSelection(1);
        Assert.Equal("Valheim", model.ConsoleSelection?.Title);

        model.ConsoleFavoritesOnly = true;
        Assert.Empty(Titles(model));
        Assert.Equal("Du hast noch keine Favoriten.", model.ConsoleEmptyText);
        Assert.Null(model.ConsoleSelection);

        model.ConsoleFavoritesOnly = false;
        model.ToggleFavoriteCommand.Execute(Tile(model, "Valheim"));
        model.ConsoleFavoritesOnly = true;
        Assert.Equal(["Valheim"], Titles(model));
        Assert.Equal("Valheim", model.ConsoleSelection?.Title);
    });

    [Fact]
    public void ABlaettertNichtSondernOeffnetErstDieKnoepfe() => OnUiThread(async model =>
    {
        model.IsConsoleMode = true;
        await model.SetWindowVisibleAsync(true);
        await model.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(UiSound.Bump, model.PressInConsole(PadButton.Left));
        Assert.Equal(UiSound.MoveRight, model.PressInConsole(PadButton.Right));
        Assert.Equal(UiSound.MoveLeft, model.PressInConsole(PadButton.Left));
        model.PressInConsole(PadButton.Right);
        Assert.Equal(UiSound.Open, model.PressInConsole(PadButton.A));
        Assert.True(model.ConsoleShowsDetails);
        Assert.Empty(_steam.Launched);

        // In der Detailansicht wechseln links und rechts den Knopf, nicht das Spiel.
        Assert.Equal(UiSound.ButtonRight, model.PressInConsole(PadButton.Right));
        Assert.Equal(MainViewModel.ConsoleFavoriteButton, model.ConsoleFocusedButton);
        Assert.Equal(UiSound.Bump, model.PressInConsole(PadButton.Right));
        Assert.Equal("Valheim", model.ConsoleSelection?.Title);
        Assert.Equal(UiSound.FavoriteOn, model.PressInConsole(PadButton.A));
        Assert.True(Tile(model, "Valheim").IsFavorite);

        Assert.Equal(UiSound.Close, model.PressInConsole(PadButton.Down));
        Assert.False(model.ConsoleShowsDetails);

        // Nach oben geht es ebenso hinein, der Fokus steht dann auf Spielen.
        model.PressInConsole(PadButton.Up);
        Assert.Equal(MainViewModel.ConsolePlayButton, model.ConsoleFocusedButton);
        Assert.Equal(UiSound.Launch, model.PressInConsole(PadButton.A));
        Assert.Equal(["Valheim"], _steam.Launched);
    });

    [Fact]
    public void DetailansichtSchliesstWennDasSpielAusDerReiheVerschwindet() => OnUiThread(async model =>
    {
        model.IsConsoleMode = true;
        await model.SetWindowVisibleAsync(true);
        await model.RefreshCommand.ExecuteAsync(null);
        model.ToggleFavoriteCommand.Execute(Tile(model, "Valheim"));
        model.PressInConsole(PadButton.RightShoulder);
        model.PressInConsole(PadButton.A);
        Assert.True(model.ConsoleShowsDetails);

        model.PressInConsole(PadButton.Y); // Favorit entfernt, die Reihe ist leer
        Assert.False(model.ConsoleShowsDetails);
        Assert.Equal("Du hast noch keine Favoriten.", model.ConsoleEmptyText);
        Assert.Equal(UiSound.Bump, model.PressInConsole(PadButton.A));
    });

    [Fact]
    public void ModusBleibtNachNeustartErhalten()
    {
        OnUiThread(model =>
        {
            Assert.False(model.IsConsoleMode);
            model.ToggleConsoleModeCommand.Execute(null);
            return Task.CompletedTask;
        });

        OnUiThread(model =>
        {
            Assert.True(model.IsConsoleMode);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void MeldetBeendeteSpiele() => OnUiThread(async model =>
    {
        var ended = 0;
        model.GameEnded += (_, _) => ended++;
        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(0, ended);

        _steam.Running.Clear();
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, ended);
    });

    private static GameTileViewModel Tile(MainViewModel model, string title) =>
        model.Games.Cast<GameTileViewModel>().Concat(model.ConsoleGames.Cast<GameTileViewModel>()).First(t => t.Title == title);

    private static List<string> Titles(MainViewModel model) => model.ConsoleGames.Cast<GameTileViewModel>().Select(t => t.Title).ToList();

    private void OnUiThread(Func<MainViewModel, Task> test) => UiThread.Run(() =>
    {
        var http = new HttpClient(new FakeHandler(_ => (HttpStatusCode.Unauthorized, [])));
        var settings = new LauncherSettings(_database);
        return test(new MainViewModel(new LauncherServices(
            new LibraryService([_steam, _epic]),
            new CoverService(http, _cache.Path),
            new SteamGridDbClient(http, () => settings.SteamGridDbKey),
            _database,
            new PlaytimeTracker(_database),
            settings,
            new FakeDesktop(),
            TestUpdates.Create(http, _cache.Path))));
    });

    public void Dispose()
    {
        _database.Dispose();
        _cache.Dispose();
    }
}

public sealed class ControllerStateDatabaseTests : DatabaseTest
{
    [Fact]
    public void SpeichertEigeneControllerFreigabe()
    {
        Database.SaveGameState("epic:rl", new GameState(UsesController: true));
        Assert.True(Reopen().LoadGameStates()["epic:rl"].UsesController);
    }

    [Fact]
    public void UebernimmtDatenbankDerVersion1()
    {
        Database.Dispose();
        File.Delete(DatabaseFile);
        using (var connection = new SqliteConnection($"Data Source={DatabaseFile};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE game_state (game_key TEXT PRIMARY KEY, is_favorite INTEGER NOT NULL DEFAULT 0, is_hidden INTEGER, custom_cover TEXT);
                CREATE TABLE sessions (id INTEGER PRIMARY KEY, game_key TEXT NOT NULL, title TEXT NOT NULL, started_at INTEGER NOT NULL, ended_at INTEGER NOT NULL);
                CREATE TABLE manual_games (id TEXT PRIMARY KEY, title TEXT NOT NULL, executable TEXT NOT NULL, arguments TEXT NOT NULL);
                CREATE TABLE settings (name TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO game_state VALUES ('steam:1', 1, NULL, 'a.img');
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        var state = Reopen().LoadGameStates()["steam:1"];
        Assert.Equal(new GameState(IsFavorite: true, CustomCover: "a.img"), state);
    }
}
