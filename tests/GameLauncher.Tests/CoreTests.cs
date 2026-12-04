using System.Net;
using System.Text;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

public class LibraryServiceTests
{
    [Fact]
    public async Task MischtAlleStoresAlphabetischInEineListe()
    {
        var library = new LibraryService([new FakeProvider("a", "Zelda", "Astro"), new FakeProvider("b", "Mario")]);

        var result = await library.ScanAsync();

        Assert.Equal(["Astro", "Mario", "Zelda"], result.Games.Select(g => g.Title));
        Assert.Empty(result.FailedStores);
    }

    [Fact]
    public async Task EinDefekterStoreStoertDieAnderenNicht()
    {
        var library = new LibraryService([new FakeProvider("kaputt") { Fails = true }, new FakeProvider("b", "Mario")]);

        var result = await library.ScanAsync();

        Assert.Equal("Mario", Assert.Single(result.Games).Title);
        Assert.Equal(["kaputt"], result.FailedStores);
    }
}

public sealed class CoverServiceTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private readonly TempFolder _cache = new();

    [Fact]
    public async Task NimmtDasErsteErreichbareBildUndFindetEsSpaeterWieder()
    {
        var covers = Service(uri => uri.AbsolutePath == "/gut.jpg" ? (HttpStatusCode.OK, Jpeg) : (HttpStatusCode.NotFound, []));
        var game = GameWith("https://cdn.test/fehlt.jpg", "https://cdn.test/gut.jpg");

        var path = await covers.DownloadAsync(game);

        Assert.Equal(Jpeg, await File.ReadAllBytesAsync(path!));
        Assert.Equal(path, covers.FindDownloaded(game));
    }

    [Fact]
    public async Task VerwirftAntwortenDieKeinBildSind()
    {
        var covers = Service(_ => (HttpStatusCode.OK, "<html>"u8.ToArray()));

        Assert.Null(await covers.DownloadAsync(GameWith("https://cdn.test/a.jpg")));
        Assert.Empty(Directory.EnumerateFiles(_cache.Path));
    }

    [Fact]
    public async Task UeberstehtFehlendesInternet()
    {
        var covers = Service(_ => throw new HttpRequestException("offline"));

        Assert.Null(await covers.DownloadAsync(GameWith("https://cdn.test/a.jpg")));
    }

    [Fact]
    public void VerwaltetEigeneCoverGetrenntVonHeruntergeladenen()
    {
        var covers = Service(_ => (HttpStatusCode.NotFound, []));
        var source = _cache.Write("bild.png", "Bild");
        _cache.Write("test_alt.img", "Download");

        var fileName = covers.ImportCustom(GameWith(), source);
        File.Delete(source);
        covers.ClearDownloads();

        Assert.Equal("Bild", File.ReadAllText(covers.FindCustom(fileName)!));
        Assert.False(File.Exists(Path.Combine(_cache.Path, "test_alt.img")));

        covers.DeleteCustom(fileName);
        Assert.Null(covers.FindCustom(fileName));
        Assert.Null(covers.FindCustom(null));
    }

    [Fact]
    public async Task FindetAutomatischGeladenesCoverWieder()
    {
        var covers = Service(_ => (HttpStatusCode.OK, Jpeg));
        var game = GameWith();
        var cover = new GridCover(new Uri("https://cdn.test/a.jpg"), new Uri("https://cdn.test/klein.jpg"));

        Assert.Null(covers.FindDownloaded(game));
        Assert.Equal(await covers.DownloadAutomaticAsync(game, cover), covers.FindDownloaded(game));
    }

    private CoverService Service(Func<Uri, (HttpStatusCode, byte[])> answer) =>
        new(new HttpClient(new FakeHandler(request => answer(request.RequestUri!))), _cache.Path);

    private static Game GameWith(params string[] covers) => new()
    {
        ProviderId = "test",
        StoreId = "1",
        Title = "Test",
        InstallDirectory = "",
        RemoteCovers = covers.Select(c => new Uri(c)).ToList(),
    };

    public void Dispose() => _cache.Dispose();
}

public class SteamGridDbClientTests
{
    private readonly List<string> _requests = [];

    [Fact]
    public async Task SuchtSteamSpieleNachNummerUndAndereNachTitel()
    {
        var client = Client(path => path.Contains("autocomplete")
            ? "{\"data\":[{\"id\":7,\"name\":\"VALORANT\"},{\"id\":8}]}"
            : "{\"data\":[{\"url\":\"https://cdn.test/g.png\",\"thumb\":\"https://cdn.test/k.png\"},{\"url\":\"http://unsicher.test/x.png\"}]}");

        var bySteamId = await client.FindCoversAsync(GameOf("steam", "892970", "Valheim"));
        var byTitle = await client.FindCoversAsync(GameOf("riot", "valorant", "VALORANT™  "));

        Assert.Equal(new GridCover(new Uri("https://cdn.test/g.png"), new Uri("https://cdn.test/k.png")), Assert.Single(bySteamId));
        Assert.Single(byTitle);
        Assert.Equal(
            ["/api/v2/grids/steam/892970", "/api/v2/search/autocomplete/VALORANT", "/api/v2/grids/game/7"], _requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "abgelehnt")]
    [InlineData(HttpStatusCode.TooManyRequests, "Zu viele")]
    [InlineData(HttpStatusCode.InternalServerError, "nicht erreichbar")]
    public async Task ErklaertFehlerVerstaendlich(HttpStatusCode status, string expected)
    {
        var client = new SteamGridDbClient(new HttpClient(new FakeHandler(_ => (status, []))), () => "key");
        Assert.Contains(expected, (await Assert.ThrowsAsync<SteamGridDbException>(() => client.CheckKeyAsync())).Message);
    }

    [Fact]
    public async Task FragtOhneKeyNichtsAb()
    {
        var client = new SteamGridDbClient(new HttpClient(new FakeHandler(_ => throw new InvalidOperationException())), () => null);

        Assert.False(client.HasKey);
        await Assert.ThrowsAsync<SteamGridDbException>(() => client.FindCoversAsync(GameOf("steam", "1", "Test")));
    }

    private SteamGridDbClient Client(Func<string, string> answer) => new(
        new HttpClient(new FakeHandler(request =>
        {
            Assert.Equal("Bearer key", request.Headers.Authorization?.ToString());
            _requests.Add(request.RequestUri!.AbsolutePath);
            return (HttpStatusCode.OK, Encoding.UTF8.GetBytes(answer(request.RequestUri.AbsolutePath)));
        })),
        () => "key");

    private static Game GameOf(string provider, string id, string title) =>
        new() { ProviderId = provider, StoreId = id, Title = title, InstallDirectory = "" };
}
