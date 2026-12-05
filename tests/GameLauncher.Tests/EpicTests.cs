using GameLauncher.Core.Models;
using GameLauncher.Providers.Epic;

namespace GameLauncher.Tests;

public sealed class EpicLibraryTests : IDisposable
{
    private const string Md5 = "b9e2062248d7ac053c3b822fe7ee9ff9";

    private readonly TempFolder _modern = new();
    private readonly TempFolder _legacy = new();
    private readonly TempFolder _games = new();

    [Fact]
    public void NeuerLauncher_LetzterEintragProInstallationGilt()
    {
        WriteJournal(
            Entry("A", "Rakete", version: "1"),
            Entry("A", "Rakete", version: "1", complete: false),
            Entry("B", "Geloescht", version: "1"),
            """{"installationId":"B","deleted":true}""",
            Entry("C", "ErsterDownload", version: null, complete: false),
            """{"installationId":"D","unvollst""");
        InstallGame("Rakete");
        InstallGame("Geloescht");
        InstallGame("ErsterDownload");

        var game = Assert.Single(Read());

        Assert.Equal("ns:Rakete-item:Rakete", game.StoreId);
        Assert.Equal("Rakete", game.Title);
        Assert.True(game.UpdatePending);
    }

    [Fact]
    public void NeuerLauncher_UebernimmtTitelCoverProzessUndDatum()
    {
        WriteJournal(Entry("A", "Rakete", version: "1"));
        InstallGame("Rakete", "helper/UnityCrashHandler64.exe");
        _modern.Write($"images/{Md5}.jpg", "bild");
        WriteCatalog("""
            "title":"Rakete Liga®","mainGameItem":null,"categories":[{"path":"games"},{"path":"applications"}],
            "customAttributes":{"ProcessNames":{"type":"STRING","value":"a.exe, b.exe"}},
            "keyImages":[
                {"type":"DieselGameBox","url":"https://cdn.test/quer.jpg","md5":"00000000000000000000000000000000"},
                {"type":"DieselGameBoxTall","url":"https://cdn.test/hoch.jpg","md5":"b9e2062248d7ac053c3b822fe7ee9ff9"}]
            """);
        _modern.Write("last-played.json", """
            {"konto1":{"ns:Rakete-item:Rakete":"2026-12-01T10:00:00+00:00"},
             "konto2":{"ns:Rakete-item:Rakete":"2026-12-02T14:48:28.565078400+00:00"}}
            """);

        var game = Assert.Single(Read());

        Assert.Equal("Rakete Liga®", game.Title);
        Assert.Equal(["a.exe", "b.exe"], game.ProcessNames);
        Assert.Equal(["Spiel.exe"], game.InstalledExecutables);
        Assert.Equal($"{Md5}.jpg", Path.GetFileName(Assert.Single(game.LocalCovers)));
        Assert.Equal("https://cdn.test/hoch.jpg", Assert.Single(game.RemoteCovers).ToString());
        Assert.Equal(2, game.LastPlayed!.Value.Day);
    }

    [Theory]
    [InlineData("""[{"path":"public"},{"path":"software"},{"path":"applications"}]""", EntryKind.Software)]
    [InlineData("""[{"path":"public"},{"path":"games"},{"path":"applications"}]""", EntryKind.Game)]
    [InlineData("[]", EntryKind.Game)]
    public void NeuerLauncher_UnterscheidetSpieleUndProgramme(string categories, EntryKind expected)
    {
        WriteJournal(Entry("A", "Rakete", version: "1"));
        InstallGame("Rakete");
        WriteCatalog($"\"categories\":{categories}");

        Assert.Equal(expected, Assert.Single(Read()).Kind);
    }

    [Fact]
    public void NeuerLauncher_UeberspringtZusatzinhalteUndFehlendeDateien()
    {
        WriteJournal(Entry("A", "Rakete", version: "1"), Entry("B", "Weg", version: "1"));
        InstallGame("Rakete");
        WriteCatalog("\"mainGameItem\":{\"id\":\"x\"}");

        Assert.Empty(Read());
    }

    [Fact]
    public void NeuerLauncher_ErkenntStarterFuerRiotSpiele()
    {
        var entry = Entry("A", "Rakete", version: "1");
        WriteJournal(entry[..^1] + ",\"launchCommand\":\"--launch-product=valorant --launch-patchline=live --thirdparty\"}");
        InstallGame("Rakete");

        Assert.Equal("riot:valorant.live", Assert.Single(Read()).StarterForKey);
    }

    [Fact]
    public void AlterLauncher_LiestManifesteUndGleichtSieAb()
    {
        WriteManifest("Eins", "Spiel Eins");
        WriteManifest("Zwei", "Nicht mehr registriert");
        WriteManifest("Dlc", "Zusatzinhalt", mainGame: "Eins");
        _legacy.Write("EpicGamesLauncher/Data/Manifests/kaputt.item", "{");
        _legacy.Write("UnrealEngineLauncher/LauncherInstalled.dat", """{"InstallationList":[{"AppName":"Eins"},{"AppName":"Dlc"}]}""");

        var game = Assert.Single(Read());

        Assert.Equal("Spiel Eins", game.Title);
        Assert.Equal("ns:Eins-item:Eins", game.StoreId);
    }

    [Fact]
    public void AlterLauncher_WirdNachDemUmstiegIgnoriert()
    {
        WriteManifest("Alt", "Altes Spiel");
        WriteJournal(Entry("A", "Rakete", version: "1"));
        InstallGame("Rakete");

        Assert.Equal("Rakete", Assert.Single(Read()).Title);
    }

    [Fact]
    public void OhneEpicDatenIstDieListeLeer() => Assert.Empty(Read());

    [Fact]
    public void StartlinkEnthaeltAlleTeileMaskiertUndBleibtImHintergrund() => Assert.Equal(
        "com.epicgames.launcher://apps/ns%3Aitem%3ASugar?action=launch&silent=true",
        EpicProvider.BuildLaunchUri("ns:item:Sugar"));

    [Fact]
    public void ClientLinkZeigtDirektDasSpiel()
    {
        Assert.Equal("com.epicgames.launcher://library?namespace=ns&catalogItemId=item&appName=Sugar", EpicProvider.BuildLibraryUri("ns:item:Sugar"));
        Assert.Equal("com.epicgames.launcher://library", EpicProvider.BuildLibraryUri("Sugar"));
    }

    [Fact]
    public void NeuerLauncher_ErkenntControllerUndGenresAusDenStoreTags()
    {
        WriteJournal(Entry("A", "Rakete", version: "1"), Entry("B", "Maus", version: "1"));
        InstallGame("Rakete");
        InstallGame("Maus");
        _modern.Write("cache/prod/account/konto1/library-cache.json", """
            {"items":[
              {"appId":{"namespaceId":"ns","itemId":"Rakete-item","appName":"Rakete"},"tags":[
                {"id":"9549","name":"Controller Support","groupName":"feature"},{"id":"1264","name":"Co-op","groupName":"feature"},
                {"id":"1370","name":"Single Player","groupName":"feature"},{"id":"22776","name":"Cross Platform","groupName":"feature"},
                {"id":"1212","name":"Racing","groupName":"genre"}]},
              {"appId":{"namespaceId":"ns","itemId":"Maus-item","appName":"Maus"},"tags":[{"id":1115,"name":"Strategy","groupName":"genre"}]}
            ]}
            """);
        _modern.Write("cache/prod/store-tags-cache.json", """
            {"entries":{"feature:de":{"tags":[{"id":"1370","name":"Einzelspieler"},{"id":"1264","name":"Koop"}]},
                        "genre:de":{"tags":[{"id":"1115","name":"Strategie"}]}}}
            """);

        var games = Read().ToDictionary(g => g.Title);

        Assert.Equal(ControllerSupport.Full, games["Rakete"].Info.ControllerSupport);
        Assert.Equal(["Einzelspieler", "Koop"], games["Rakete"].Info.Modes);
        Assert.Equal(["Racing"], games["Rakete"].Info.Genres);
        Assert.Null(games["Maus"].Info.ControllerSupport);
        Assert.Equal(["Strategie"], games["Maus"].Info.Genres);
    }

    private IReadOnlyList<Game> Read() => new EpicLibrary(_modern.Path, _legacy.Path).ReadGames();

    private void WriteJournal(params string[] lines) =>
        _modern.Write("installations.jsonl", string.Join('\n', lines.Prepend("""{"version":1,"entries":1}""")));

    private void WriteCatalog(string itemBody) =>
        _modern.Write("cache/prod/catalog-cache.json", "{\"items\":{\"Rakete-item\":{\"item\":{" + itemBody + "}}}}");

    private void InstallGame(string name, params string[] extraFiles)
    {
        foreach (var file in extraFiles.Prepend("bin/Spiel.exe"))
        {
            _games.Write($"{name}/{file}", "");
        }
    }

    private string Entry(string id, string name, string? version, bool complete = true)
    {
        var versionPart = version is null ? "\"pendingVersion\":\"2\"" : $"\"version\":\"{version}\"";
        return $$"""{"installationId":"{{id}}","complete":{{(complete ? "true" : "false")}},"dir":"{{FolderJson(name)}}","namespace":"ns","itemId":"{{name}}-item","artifactId":"{{name}}",{{versionPart}},"launchExecutable":"bin/Spiel.exe"}""";
    }

    private void WriteManifest(string name, string title, string mainGame = "")
    {
        InstallGame(name);
        _legacy.Write($"EpicGamesLauncher/Data/Manifests/{name}.item", $$"""
            {"DisplayName":"{{title}}","AppName":"{{name}}","MainGameAppName":"{{mainGame}}","CatalogNamespace":"ns",
             "CatalogItemId":"{{name}}-item","InstallLocation":"{{FolderJson(name)}}","LaunchExecutable":"bin/Spiel.exe"}
            """);
    }

    private string FolderJson(string name) => Path.Combine(_games.Path, name).Replace(@"\", @"\\");

    public void Dispose()
    {
        _modern.Dispose();
        _legacy.Dispose();
        _games.Dispose();
    }
}
