using GameLauncher.Core;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Riot;

namespace GameLauncher.Tests;

public sealed class RiotLibraryTests : IDisposable
{
    private readonly TempFolder _data = new();
    private readonly TempFolder _games = new();

    [Fact]
    public void FindetNurWirklichInstallierteSpiele()
    {
        AddProduct("valorant.live", "VALORANT/live", "VALORANT.exe");
        AddProduct("league_of_legends.live", "League of Legends"); // nur noch Metadaten übrig
        AddProduct("teamfighttactics.live", "TFT/Live");
        _data.CreateFolder("Metadata/league_of_legends.live.game_patch");
        _data.CreateFolder("Metadata/Riot Client");

        var game = Assert.Single(Read());

        Assert.Equal("riot:valorant.live", game.Key);
        Assert.Equal("VALORANT", game.Title);
        Assert.Equal(["VALORANT-Win64-Shipping.exe"], game.ProcessNames);
        Assert.Empty(game.InstalledExecutables); // sonst würde der Spielprozess für den Pfadvergleich geöffnet
    }

    [Fact]
    public void ErkenntLeagueTestserverUndNeueSpiele()
    {
        AddProduct("league_of_legends.live", "LoL", "LeagueClient.exe");
        AddProduct("league_of_legends.pbe", "LoL PBE", "LeagueClient.exe");
        AddProduct("lion.live", "Lion", "game/Kampf.exe", "game/CrashHelper.exe");

        var games = Read().OrderBy(g => g.Title).ToList();

        Assert.Equal(["2XKO", "League of Legends", "League of Legends (PBE)"], games.Select(g => g.Title));
        Assert.Equal(["Kampf.exe"], games[0].ProcessNames);
    }

    [Fact]
    public void FindetDenClientAuchUeberDieZuordnung()
    {
        Assert.Null(new RiotLibrary(_data.Path).FindClientExe());

        var client = _games.Write("Riot Client/RiotClientServices.exe", "");
        var clientJson = client.Replace('\\', '/');
        _data.Write("RiotClientInstalls.json",
            "{\"rc_live\":\"Z:/weg/RiotClientServices.exe\",\"associated_client\":{\"D:/VALORANT/live/\":\"" + clientJson + "\"}}");

        Assert.Equal(Path.GetFullPath(client), new RiotLibrary(_data.Path).FindClientExe());
    }

    [Fact]
    public void StartbefehlEntsprichtRiotsEigenerVerknuepfung()
    {
        Assert.Equal(["--launch-product=valorant", "--launch-patchline=live"], RiotProvider.BuildLaunchArguments("valorant.live"));
        Assert.Throws<LaunchException>(() => RiotProvider.BuildLaunchArguments("valorant"));
    }

    private IReadOnlyList<Game> Read() => new RiotLibrary(_data.Path).ReadGames();

    private void AddProduct(string id, string folder, params string[] files)
    {
        foreach (var file in files)
        {
            _games.Write($"{folder}/{file}", "");
        }

        _data.Write($"Metadata/{id}/{id}.product_settings.yaml", $"""
            dependencies:
                vanguard: true
            locale_data:
                available_locales:
                - "de_DE"
            product_install_full_path: "{_games.Path.Replace('\\', '/')}/{folder}"
            """);
    }

    public void Dispose()
    {
        _data.Dispose();
        _games.Dispose();
    }
}

public class StarterMergeTests
{
    private static readonly DateTimeOffset Date = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeProvider _epic = new("epic", "VALORANT")
    {
        Customize = g => g with { StarterForKey = "riot:VALORANT", LocalCovers = ["cover.jpg"], LastPlayed = Date },
    };

    [Fact]
    public async Task RiotEintragErsetztDenEpicStarterUndUebernimmtCoverUndDatum()
    {
        var result = await new LibraryService([_epic, new FakeProvider("riot", "VALORANT")]).ScanAsync();

        var game = Assert.Single(result.Games);
        Assert.Equal("riot", game.ProviderId);
        Assert.Equal(["cover.jpg"], game.LocalCovers);
        Assert.Equal(Date, game.LastPlayed);
    }

    [Fact]
    public async Task OhneRiotEintragBleibtDerEpicStarter()
    {
        var result = await new LibraryService([_epic, new FakeProvider("riot")]).ScanAsync();

        Assert.Equal("epic", Assert.Single(result.Games).ProviderId);
    }
}