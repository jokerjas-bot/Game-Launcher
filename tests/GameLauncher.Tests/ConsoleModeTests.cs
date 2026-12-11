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

public sealed class ForegroundPolicyTests
{
    private static readonly ForegroundSituation Popup = new(false, "steamwebhelper");
    private readonly ForegroundPolicy _policy = new();
    private TimeSpan _now = TimeSpan.FromMinutes(1);

    [Fact]
    public void HoltSichZurueckWennSichEinProgrammDavorschiebt()
    {
        _policy.OnActivated(_now);
        _policy.OnDeactivated(_now, byUser: false);
        Assert.False(_policy.ShouldReclaim(_now + TimeSpan.FromSeconds(1), Popup)); // kurz warten
        Assert.True(_policy.ShouldReclaim(Later(2), Popup));
    }

    [Fact]
    public void BleibtHintenWennDerNutzerSelbstGewechseltHat()
    {
        _policy.OnDeactivated(_now, byUser: true);
        Assert.False(_policy.ShouldReclaim(Later(10), Popup));

        // Kommt der Nutzer zurück, gilt wieder alles wie vorher.
        _policy.OnActivated(Later(20));
        _policy.OnDeactivated(Later(30), byUser: false);
        Assert.True(_policy.ShouldReclaim(Later(32), Popup));
    }

    [Fact]
    public void BleibtHintenSolangeEinSpielLaeuft()
    {
        _policy.OnDeactivated(_now, byUser: false);
        Assert.False(_policy.ShouldReclaim(Later(5), Popup with { GameActive = true }));
        Assert.True(_policy.ShouldReclaim(Later(60), Popup));
    }

    [Theory]
    [InlineData("StartMenuExperienceHost", null)]
    [InlineData("explorer", "Shell_TrayWnd")]
    [InlineData("GameBar", null)]
    public void StartmenueTaskleisteUndOverlayGehoerenDemNutzer(string process, string? windowClass)
    {
        _policy.OnDeactivated(_now, byUser: false);
        Assert.False(_policy.ShouldReclaim(Later(5), new ForegroundSituation(false, process, windowClass)));
        Assert.True(_policy.UserLeft);
        Assert.False(_policy.ShouldReclaim(Later(10), Popup)); // auch das danach geöffnete Programm nicht
    }

    [Fact]
    public void LeererDesktopZaehltNichtAlsWahlDesNutzers()
    {
        _policy.OnDeactivated(_now, byUser: false);
        Assert.True(_policy.ShouldReclaim(Later(5), new ForegroundSituation(false, "explorer", "WorkerW", IsFullscreen: true)));
    }

    [Fact]
    public void VollbildUndEigeneFensterBleibenVorn()
    {
        _policy.OnDeactivated(_now, byUser: false);
        Assert.False(_policy.ShouldReclaim(Later(5), Popup with { IsFullscreen = true }));
        Assert.False(_policy.ShouldReclaim(Later(6), Popup with { IsOwnProcess = true }));
        Assert.False(_policy.ShouldReclaim(Later(7), new ForegroundSituation(false, null)));
    }

    [Fact]
    public void GibtNachEinigenVersuchenAufStattUmDenVordergrundZuKaempfen()
    {
        var reclaims = 0;
        for (var second = 2; second < 30; second++)
        {
            if (_policy.ShouldReclaim(Later(second), Popup) || second == 2)
            {
                reclaims++;
                _policy.OnActivated(Later(second));
                _policy.OnDeactivated(Later(second), byUser: false);
            }
        }

        Assert.Equal(ForegroundPolicy.MaxAttempts, reclaims - 1);

        // Nach einer ruhigen halben Minute vorn darf er es wieder versuchen.
        _policy.OnActivated(Later(100));
        _policy.ShouldReclaim(Later(140), Popup);
        _policy.OnDeactivated(Later(141), byUser: false);
        Assert.True(_policy.ShouldReclaim(Later(143), Popup));
    }

    [Fact]
    public void ZumDesktopImMenueGiltAlsBewussterWechsel()
    {
        _policy.LeaveByUser();
        _policy.OnDeactivated(_now, byUser: false);
        Assert.False(_policy.ShouldReclaim(Later(5), Popup));
    }

    private TimeSpan Later(double seconds) => _now + TimeSpan.FromSeconds(seconds);
}

public sealed class ControllerExtrasTests
{
    [Fact]
    public void LeistungsanzeigeKurzUndDeutsch()
    {
        Assert.Equal("CPU 12 % · GPU 40 % · RAM 7,9/16 GB", new PerformanceSample(12.4, 39.6, 7.94, 15.9).Text);
        Assert.Equal("CPU 3 % · RAM 2,0/8 GB", new PerformanceSample(3, null, 2, 8).Text);
    }

    [Fact]
    public void LeistungMessenLiefertPlausibleWerte()
    {
        using var monitor = new SystemMonitor();
        monitor.Sample();
        Thread.Sleep(200);
        var sample = monitor.Sample();
        Assert.InRange(sample.Cpu, 0, 100);
        Assert.True(sample.MemoryTotalGb > 1);
        Assert.InRange(sample.MemoryUsedGb, 0.1, sample.MemoryTotalGb);
    }

    [Fact]
    public void TriggerZaehlenAbHalberTiefeUndWiederholenSich()
    {
        var reader = new PadReader();
        Assert.Empty(reader.Read(0, 0, 0, TimeSpan.Zero, leftTrigger: 100));
        Assert.Equal([PadButton.LeftTrigger], reader.Read(0, 0, 0, TimeSpan.FromMilliseconds(16), leftTrigger: 200));
        Assert.Empty(reader.Read(0, 0, 0, TimeSpan.FromMilliseconds(100), leftTrigger: 200));
        Assert.Equal([PadButton.LeftTrigger], reader.Read(0, 0, 0, TimeSpan.FromMilliseconds(16) + PadReader.FirstRepeat, leftTrigger: 200));
        Assert.Equal([PadButton.RightTrigger], reader.Read(0, 0, 0, TimeSpan.FromSeconds(2), rightTrigger: 255));
    }

    [Theory]
    [InlineData(0x01, 0, PadBattery.Wired)]
    [InlineData(0x02, 0, PadBattery.Empty)]
    [InlineData(0x03, 1, PadBattery.Low)]
    [InlineData(0x02, 2, PadBattery.Medium)]
    [InlineData(0x02, 3, PadBattery.Full)]
    [InlineData(0x00, 3, PadBattery.Unknown)]
    [InlineData(0xFF, 3, PadBattery.Unknown)]
    public void LadestandAusXInput(byte type, byte level, PadBattery expected) => Assert.Equal(expected, Gamepad.ToBattery(type, level));

    [Fact]
    public void VibriertNurBeiGrossenAktionen()
    {
        Assert.NotNull(Haptic.For(UiSound.Launch));
        Assert.NotNull(Haptic.For(UiSound.FavoriteOn));
        Assert.Null(Haptic.For(UiSound.MoveLeft));
        Assert.Null(Haptic.For(UiSound.Bump));
        Assert.True(Haptic.For(UiSound.Launch)!.Value.Duration < TimeSpan.FromSeconds(0.5));
    }
}

public sealed class ConsoleModeTests : IDisposable
{
    private readonly TempFolder _cache = new();
    private readonly LauncherDatabase _database;
    private readonly FakeDesktop _desktop = new();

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

    [Fact]
    public void XSchaltetDieSortierungDurchUndMerktSieSich()
    {
        OnUiThread(async model =>
        {
            await StartConsole(model);
            Assert.Equal("Zuletzt gespielt", model.ConsoleSortText);
            Assert.Equal(UiSound.Tab, model.PressInConsole(PadButton.X));
            Assert.Equal(ConsoleSort.Title, model.ConsoleSort);
            Assert.Equal(["Bloons TD 6", "Descenders", "Rocket League", "Valheim"], Titles(model));
            Assert.Equal("Descenders", model.ConsoleSelection?.Title); // die Auswahl bleibt beim selben Spiel
        });

        OnUiThread(async model =>
        {
            await StartConsole(model);
            Assert.Equal("Name", model.ConsoleSortText);
            model.PressInConsole(PadButton.X);
            Assert.Equal("Spielzeit", model.ConsoleSortText);
            model.PressInConsole(PadButton.X);
            Assert.Equal(ConsoleSort.Recent, model.ConsoleSort);
        });
    }

    [Fact]
    public void TriggerSpringenZumNaechstenBuchstabenOderEineSeiteWeiter() => OnUiThread(async model =>
    {
        await StartConsole(model);
        var letters = new List<string>();
        model.ConsoleJumped += (_, letter) => letters.Add(letter);

        // Zuletzt gespielt: eine Seite weiter, am Ende bleibt es stehen.
        Assert.Equal(UiSound.JumpRight, model.PressInConsole(PadButton.RightTrigger));
        Assert.Equal(Titles(model)[^1], model.ConsoleSelection?.Title);
        Assert.Equal(UiSound.Bump, model.PressInConsole(PadButton.RightTrigger));
        Assert.Equal(UiSound.JumpLeft, model.PressInConsole(PadButton.LeftTrigger));
        Assert.Equal(0, model.ConsoleSelectionIndex);
        Assert.Empty(letters);

        model.ConsoleSort = ConsoleSort.Title;
        model.ConsoleSelection = Tile(model, "Bloons TD 6");
        model.PressInConsole(PadButton.RightTrigger);
        model.PressInConsole(PadButton.RightTrigger);
        Assert.Equal("Rocket League", model.ConsoleSelection?.Title);
        model.PressInConsole(PadButton.LeftTrigger);
        Assert.Equal("Descenders", model.ConsoleSelection?.Title);
        Assert.Equal(["D", "R", "D"], letters);
    });

    [Theory]
    [InlineData("Ärger im Dorf", "A")]
    [InlineData("valheim", "V")]
    [InlineData("7 Days to Die", "#")]
    [InlineData("\"Quoted\"", "Q")]
    public void AnfangsbuchstabeFuerSpruenge(string title, string initial) => Assert.Equal(initial, MainViewModel.InitialOf(title));

    [Fact]
    public void UeberraschMichWaehltEinAnderesSpielUndOeffnetEs() => OnUiThread(async model =>
    {
        await StartConsole(model);
        var before = model.ConsoleSelection;
        Assert.True(model.PickRandomConsoleGame(new Random(7)));
        Assert.NotEqual(before, model.ConsoleSelection);
        Assert.True(model.ConsoleShowsDetails);
        Assert.Equal(MainViewModel.ConsolePlayButton, model.ConsoleFocusedButton);
        Assert.Empty(_steam.Launched);
    });

    [Fact]
    public void AusschaltenNurNachRueckfrageUndMitHinweisAufLaufendesSpiel() => OnUiThread(async model =>
    {
        _steam.Running.Add("Valheim");
        await StartConsole(model);

        model.RequestPower(PowerAction.Shutdown);
        Assert.Equal("PC herunterfahren?", model.ConfirmDialog?.Title);
        Assert.Contains("Valheim läuft noch und wird dabei beendet.", model.ConfirmDialog?.Text);
        Assert.Empty(_desktop.PowerActions);

        model.CloseDialogCommand.Execute(null);
        model.RequestPower(PowerAction.Sleep);
        Assert.Contains("pausiert", model.ConfirmDialog?.Text);
        await model.ConfirmDialog!.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal([PowerAction.Sleep], _desktop.PowerActions);
        Assert.False(model.HasDialog);
    });

    [Fact]
    public void ZeigtDasLaufendeSpielMitDauer() => OnUiThread(async model =>
    {
        await StartConsole(model);
        Assert.False(model.IsAnyGameActive);
        Assert.Null(model.NowPlayingText(DateTime.UtcNow));

        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.IsAnyGameActive);
        var since = Tile(model, "Valheim").RunningSince!.Value;
        Assert.Equal("Valheim · gerade gestartet", model.NowPlayingText(since.AddSeconds(20)));
        Assert.Equal("Valheim · seit 12 Min.", model.NowPlayingText(since.AddMinutes(12)));
        Assert.Equal("Valheim · seit 1:05 Std.", model.NowPlayingText(since.AddMinutes(65)));

        _steam.Running.Clear();
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.False(model.IsAnyGameActive);
        Assert.Null(model.ConsoleNowPlaying);
    });

    [Fact]
    public void SpielmodusSchaltetBeimSpielenAufLeistungUndRaeumtDanachAuf() => OnUiThread(async model =>
    {
        new LauncherSettings(_database).GameModeCloseApps = ["OneDrive.exe", " Teams "];
        _desktop.RunningApps.AddRange([new RunningApp(11, "OneDrive", @"C:\OneDrive\OneDrive.exe"), new RunningApp(12, "Discord", @"C:\Discord.exe")]);

        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.IsGameModeActive);
        Assert.Equal(SystemTuning.HighPerformance, _desktop.PowerScheme);
        Assert.Equal([true], _desktop.LauncherBackground);
        Assert.Equal([11], _desktop.ClosedProcesses); // Discord steht nicht auf der Liste
        Assert.Equal("Spielmodus an: Höchstleistung, 1 Programm beendet", model.Message);

        _desktop.RunningApps.RemoveAll(a => a.Id == 11);
        _steam.Running.Clear();
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.False(model.IsGameModeActive);
        Assert.Equal("ausgewogen", _desktop.PowerScheme);
        Assert.Equal([true, false], _desktop.LauncherBackground);
        Assert.Empty(_desktop.StartedApps); // erst nach der Schließanimation
        await Task.Delay(MainViewModel.AppRestartDelay + TimeSpan.FromMilliseconds(500));
        Assert.Equal([@"C:\OneDrive\OneDrive.exe"], _desktop.StartedApps);
    });

    [Fact]
    public void OhneHoechstleistungsplanBleibtDerEnergieplanUnveraendert() => OnUiThread(async model =>
    {
        _desktop.PowerSchemes.Remove(SystemTuning.HighPerformance);
        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.IsGameModeActive);
        Assert.Equal("ausgewogen", _desktop.PowerScheme);
        Assert.Null(new LauncherSettings(_database).SavedPowerScheme);
    });

    [Fact]
    public void EnergieplanWirdNachAbsturzBeimNaechstenStartWiederhergestellt() => OnUiThread(model =>
    {
        new LauncherSettings(_database).SavedPowerScheme = "sparsam";
        _desktop.PowerSchemes.Add("sparsam");
        _desktop.PowerScheme = SystemTuning.HighPerformance;
        model.StartMonitoring();
        model.StopMonitoring();
        Assert.Equal("sparsam", _desktop.PowerScheme);
        Assert.Null(new LauncherSettings(_database).SavedPowerScheme);
        return Task.CompletedTask;
    });

    [Fact]
    public void StartanimationBleibtBisZumSpielendeUndSchliesstZurBibliothek() => OnUiThread(async model =>
    {
        await StartConsole(model);
        GameTileViewModel? started = null;
        model.GameStarted += (_, tile) => started = tile;
        var valheim = Tile(model, "Valheim");

        await model.PlayCommand.ExecuteAsync(valheim);
        Assert.Equal(valheim, model.LaunchSplash);
        Assert.Equal("Wird gestartet …", model.LaunchSplashText);

        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.LaunchSplashReady);
        Assert.Equal("Viel Spaß!", model.LaunchSplashText);
        Assert.Equal(valheim, started);

        // Die Animation bleibt hinter dem Spiel, bis es beendet ist.
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.HasLaunchSplash);
        Assert.False(model.LaunchSplashClosing);

        var closingWhenEnded = false;
        model.GameEnded += (_, _) => closingWhenEnded = model.LaunchSplashClosing;
        _steam.Running.Remove("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(closingWhenEnded); // schon oben, bevor die Bibliothek nach vorn kommt
        Assert.Equal("Zurück zur Bibliothek", model.LaunchSplashText);
        Assert.False(model.LaunchSplashFinishing);

        await Task.Delay(MainViewModel.SplashHold + TimeSpan.FromMilliseconds(100));
        Assert.True(model.LaunchSplashFinishing);
        await Task.Delay(MainViewModel.SplashFinishDuration + TimeSpan.FromMilliseconds(300));
        Assert.False(model.HasLaunchSplash);
        Assert.False(model.LaunchSplashClosing);
    });

    [Fact]
    public void GeschlossenesSpielfensterStartetDieSchliessanimationSofort() => OnUiThread(async model =>
    {
        await StartConsole(model);
        var valheim = Tile(model, "Valheim");
        await model.PlayCommand.ExecuteAsync(valheim);
        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);

        // Der Prozess räumt noch auf (bei Rocket League rund 20 Sekunden), das Fenster ist aber schon zu.
        var returned = 0;
        model.ReturnToLibrary += (_, _) => returned++;
        model.NoteGameWindowClosed();
        Assert.True(model.LaunchSplashClosing);
        Assert.False(model.LaunchSplashFinishing);
        Assert.Equal(1, returned); // die Bibliothek kommt sofort, nicht erst nach dem Prozessende

        await Task.Delay(MainViewModel.SplashHold + MainViewModel.SplashFinishDuration + TimeSpan.FromMilliseconds(300));
        Assert.False(model.HasLaunchSplash);
        Assert.True(model.IsAnyGameActive); // Spielmodus und Spielzeit warten auf das echte Ende

        _steam.Running.Remove("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.False(model.IsAnyGameActive);
        Assert.Equal(1, returned);
    });

    [Fact]
    public void WaehrendEinSpielLaeuftGibtEsNurDenStartbildschirm() => OnUiThread(async model =>
    {
        await StartConsole(model);
        var valheim = Tile(model, "Valheim");
        await model.PlayCommand.ExecuteAsync(valheim);
        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Spiel beenden", model.SplashBackLabel);

        // Kein zweites Spiel gleichzeitig.
        await model.PlayCommand.ExecuteAsync(Tile(model, "Descenders"));
        Assert.Equal(["Valheim"], _steam.Launched);
        Assert.Equal("Es läuft schon ein Spiel. Beende es zuerst.", model.Message);

        // Einmal B fragt nach, das zweite B beendet das Spiel.
        await model.SplashBackCommand.ExecuteAsync(null);
        Assert.True(model.SplashStopArmed);
        Assert.Equal("Nochmal B: Spiel beenden", model.LaunchSplashText);
        Assert.Equal(PlayState.Running, valheim.State);

        await model.SplashBackCommand.ExecuteAsync(null); // dieselbe Taste über zwei Wege zählt nur einmal
        Assert.Equal(PlayState.Running, valheim.State);

        // Das Test-Spiel hat keinen Prozess; der Versuch zu beenden zeigt sich an der Meldung.
        await Task.Delay(400);
        await model.SplashBackCommand.ExecuteAsync(null);
        Assert.False(model.SplashStopArmed);
        Assert.Contains("lässt sich von hier aus nicht beenden", model.Message);
        Assert.True(model.HasLaunchSplash);
    });

    [Fact]
    public void ZweimalBBrichtDenStartAb() => OnUiThread(async model =>
    {
        await StartConsole(model);
        var valheim = Tile(model, "Valheim");
        await model.PlayCommand.ExecuteAsync(valheim);
        Assert.Equal("Start abbrechen", model.SplashBackLabel);

        await model.SplashBackCommand.ExecuteAsync(null);
        await Task.Delay(400);
        await model.SplashBackCommand.ExecuteAsync(null);
        Assert.False(model.HasLaunchSplash);
        Assert.Equal(PlayState.Idle, valheim.State);

        // Danach lässt sich wieder ein Spiel starten.
        await model.PlayCommand.ExecuteAsync(Tile(model, "Descenders"));
        Assert.Equal(["Valheim", "Descenders"], _steam.Launched);
    });

    [Fact]
    public void StartanimationLaesstSichAusblendenUndAbschalten() => OnUiThread(async model =>
    {
        await StartConsole(model);
        await model.PlayCommand.ExecuteAsync(Tile(model, "Valheim"));
        model.DismissLaunchSplashCommand.Execute(null);
        Assert.False(model.HasLaunchSplash);
        Assert.Equal(["Valheim"], _steam.Launched); // das Spiel startet trotzdem

        model.LaunchAnimation = false;
        await model.PlayCommand.ExecuteAsync(Tile(model, "Descenders"));
        Assert.False(model.HasLaunchSplash);

        // Am Desktop übernimmt der Launcher beim Spielstart nicht den Bildschirm.
        model.LaunchAnimation = true;
        model.IsConsoleMode = false;
        await model.PlayCommand.ExecuteAsync(Tile(model, "Valheim"));
        Assert.False(model.HasLaunchSplash);
    });

    [Fact]
    public void SpieleDieSchonLiefenLoesenKeinGameStartedAus() => OnUiThread(async model =>
    {
        var started = 0;
        model.GameStarted += (_, _) => started++;
        _steam.Running.Add("Valheim");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(0, started);
    });

    [Fact]
    public void SicherungEnthaeltFavoritenUndEinstellungen() => OnUiThread(async model =>
    {
        await model.RefreshCommand.ExecuteAsync(null);
        model.ToggleFavoriteCommand.Execute(Tile(model, "Valheim"));
        var file = Path.Combine(_cache.Path, "sicherung.db");
        _database.BackupTo(file);

        using var copy = LauncherDatabase.Open(file, out var reset);
        Assert.False(reset);
        Assert.Contains(copy.LoadGameStates().Values, s => s.IsFavorite);
    });

    /// <summary>Konsolenmodus mit vier Spielen: zwei laut Store, zwei vom Nutzer freigegeben.</summary>
    private static async Task StartConsole(MainViewModel model)
    {
        model.IsConsoleMode = true;
        await model.SetWindowVisibleAsync(true);
        await model.RefreshCommand.ExecuteAsync(null);
        foreach (var title in new[] { "Bloons TD 6", "Rocket League" })
        {
            if (!Tile(model, title).UsesController)
            {
                model.ToggleControllerCommand.Execute(Tile(model, title));
            }
        }
    }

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
            _desktop,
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
    public void NeueEinstellungenHabenSinnvolleVorgabenUndGrenzen()
    {
        var settings = new LauncherSettings(Database);
        Assert.True(settings.LaunchAnimation);
        Assert.Equal(LaunchBehavior.Stay, settings.AfterLaunch);
        Assert.Equal(60, settings.SoundVolume);
        Assert.Equal(5, settings.ConsoleIdleMinutes);
        Assert.True(settings.ConsoleKeepInFront);
        Assert.False(settings.AutostartConsole);
        Assert.Empty(settings.GameModeCloseApps);

        settings.AfterLaunch = LaunchBehavior.Tray;
        settings.SoundVolume = 250;
        settings.ConsoleIdleMinutes = -3;
        settings.GameModeCloseApps = ["OneDrive.exe", "onedrive", "Teams"];
        Database.SetSetting("console_sort", "Quatsch");
        Assert.Equal(LaunchBehavior.Tray, settings.AfterLaunch);
        Assert.Equal(100, settings.SoundVolume);
        Assert.Equal(0, settings.ConsoleIdleMinutes);
        Assert.Equal(["OneDrive", "Teams"], settings.GameModeCloseApps);
        Assert.Equal(ConsoleSort.Recent, settings.ConsoleSort);
    }

    [Fact]
    public void UmschalterSetztEnumUndZahl()
    {
        var converter = new GameLauncher.App.Views.ChoiceConverter();
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(true, converter.Convert(LaunchBehavior.Minimize, typeof(bool), "Minimize", culture));
        Assert.Equal(false, converter.Convert(15, typeof(bool), "5", culture));
        Assert.Equal(LaunchBehavior.Tray, converter.ConvertBack(true, typeof(LaunchBehavior), "Tray", culture));
        Assert.Equal(30, converter.ConvertBack(true, typeof(int), "30", culture));
        Assert.Equal(System.Windows.Data.Binding.DoNothing, converter.ConvertBack(false, typeof(int), "30", culture));
    }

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

public class FirewallPromptTests
{
    [Fact]
    public void ErkenntNurDieAbfrageDerWindowsFirewall()
    {
        string[] german = ["Die Windows Defender Firewall hat einige Features dieser App blockiert.", "Zugriff zulassen", "Abbrechen"];
        Assert.True(FirewallPromptCloser.IsFirewallPrompt("#32770", "Windows-Sicherheitswarnung", german));
        Assert.True(FirewallPromptCloser.IsFirewallPrompt("#32770", "Windows Security Alert", ["Windows Defender Firewall has blocked some features of this app"]));

        Assert.False(FirewallPromptCloser.IsFirewallPrompt("#32770", "Windows-Sicherheitswarnung", ["Etwas ganz anderes"]));
        Assert.False(FirewallPromptCloser.IsFirewallPrompt("#32770", "Speichern unter", german));
        Assert.False(FirewallPromptCloser.IsFirewallPrompt("Chrome_WidgetWin_1", "Windows-Sicherheitswarnung", german));
    }
}

public class SplashPolicyTests
{
    private static readonly IntPtr SteamDialog = new(10);
    private static readonly IntPtr AntiCheat = new(11);
    private static readonly IntPtr GameWindow = new(12);
    private static readonly IntPtr Browser = new(13);

    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    private static SplashObservation Steam => new(SteamDialog, 100, "steamwebhelper", 0.05);

    private static SplashObservation Eac => new(AntiCheat, 200, "start_protected_game", 0.2);

    private static SplashObservation Game(double share = 1) => new(GameWindow, 300, "Valheim", share);

    [Fact]
    public void DecktSteamUndAntiCheatAbBisDasSpielfensterDaIst()
    {
        var policy = new SplashPolicy();
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(0), Steam, gameRunning: false));
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(5), Steam, gameRunning: true));
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(10), Eac, gameRunning: true));

        // Ein großes Fenster muss kurz vorn bleiben, dann gilt es als Spiel.
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(12), Game(), gameRunning: true));
        Assert.Equal(SplashPlacement.BehindGame, policy.Decide(At(12) + SplashPolicy.ConfirmTime, Game(), gameRunning: true));
        Assert.Equal(300, policy.GameProcessId);
        Assert.Equal(GameWindow, policy.GameWindow);
    }

    [Fact]
    public void GeschuetzteSpieleZaehlenNachGroesseUndKleineFensterNie()
    {
        var policy = new SplashPolicy();
        var hidden = new SplashObservation(GameWindow, 300, "", 1);
        policy.Decide(At(0), hidden, gameRunning: true);
        Assert.Equal(SplashPlacement.BehindGame, policy.Decide(At(1), hidden, gameRunning: true));

        // Das Anti-Cheat-Fenster gehört oft zum Spielprozess selbst, ist aber klein.
        var small = new SplashPolicy();
        small.Decide(At(0), Game(0.2), gameRunning: true);
        Assert.Equal(SplashPlacement.Cover, small.Decide(At(10), Game(0.2), gameRunning: true));
        Assert.Null(small.GameProcessId);
    }

    [Fact]
    public void ProgrammeAusserhalbDesSpielordnersSindNieDasSpiel()
    {
        // THE FINALS: Discord schob sich groß nach vorn und wurde für das Spiel gehalten.
        var policy = new SplashPolicy();
        var discord = new SplashObservation(Browser, 500, "Discord", 1, IsGameProcess: false);
        policy.Decide(At(0), discord, gameRunning: true);
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(2), discord, gameRunning: true));
        Assert.Null(policy.GameProcessId);

        // NFS Heat: Der EA-Starter ist nicht das Spiel, und die EA-App bleibt sichtbar, falls sie etwas will.
        var eaStarter = new SplashObservation(new IntPtr(30), 600, "EASteamLauncher", 1);
        policy.Decide(At(3), eaStarter, gameRunning: true);
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(5), eaStarter, gameRunning: true));
        var eaApp = new SplashObservation(new IntPtr(31), 700, "EADesktop", 0.6);
        Assert.Equal(SplashPlacement.Bottom, policy.Decide(At(6), eaApp, gameRunning: true));
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(7), Steam, gameRunning: true));
        Assert.Null(policy.GameProcessId);
    }

    [Fact]
    public void OhneLaufendesSpielZaehltKeinFremdesFenster()
    {
        var policy = new SplashPolicy();
        var browser = new SplashObservation(Browser, 400, "firefox", 1);
        policy.Decide(At(0), browser, gameRunning: false);
        Assert.Equal(SplashPlacement.Cover, policy.Decide(At(3), browser, gameRunning: false));
        Assert.Null(policy.GameProcessId);
        Assert.True(SplashPolicy.IsHelper("Spiel_BE"));
        Assert.False(SplashPolicy.IsHelper("Valheim"));
    }

    [Fact]
    public void GibtNachEinerWeileDenPlatzObenFrei()
    {
        var policy = new SplashPolicy();
        policy.Decide(At(0), Steam, gameRunning: false);
        Assert.Equal(SplashPlacement.Bottom, policy.Decide(SplashPolicy.GiveUp, Steam, gameRunning: true));

        // Kommt das Spiel doch noch, legt sie sich dahinter.
        policy.Decide(At(50), Game(), gameRunning: true);
        Assert.Equal(SplashPlacement.BehindGame, policy.Decide(At(51), Game(), gameRunning: true));
    }

    [Fact]
    public void BleibtHinterDemSpielUndVerschwindetBeiAnderenProgrammen()
    {
        var policy = new SplashPolicy();
        policy.Decide(At(0), Game(), gameRunning: true);
        policy.Decide(At(1), Game(), gameRunning: true);

        Assert.Equal(SplashPlacement.BehindGame, policy.Decide(At(2), default, gameRunning: true));
        Assert.Equal(SplashPlacement.Hidden, policy.Decide(At(3), new SplashObservation(Browser, 400, "firefox", 1), gameRunning: true));
        // Zurück zum Konsolenmodus: Der Startbildschirm liegt darüber, eine zweite Bibliothek gibt es nicht.
        Assert.Equal(SplashPlacement.Front, policy.Decide(At(4), new SplashObservation(new IntPtr(20), Environment.ProcessId, "GameLauncher", 1, IsOwnProcess: true), gameRunning: true));

        // Neues Fenster desselben Spiels, z. B. nach dem Wechsel in den Vollbildmodus.
        var fullscreen = new SplashObservation(new IntPtr(21), 300, "Valheim", 1);
        Assert.Equal(SplashPlacement.BehindGame, policy.Decide(At(5), fullscreen, gameRunning: true));
        Assert.Equal(new IntPtr(21), policy.GameWindow);
    }
}
