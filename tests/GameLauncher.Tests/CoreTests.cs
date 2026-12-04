using System.Net;
using GameLauncher.Core;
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

    private sealed class FakeProvider(string id, params string[] titles) : IStoreProvider
    {
        public bool Fails { get; init; }

        public string Id => id;

        public string DisplayName => id;

        public bool IsInstalled => true;

        public IReadOnlyList<Game> DetectGames(CancellationToken cancellationToken = default) => Fails
            ? throw new InvalidOperationException("Testfehler")
            : titles.Select(t => new Game { ProviderId = id, StoreId = t, Title = t, InstallDirectory = "" }).ToList();

        public Task LaunchAsync(Game game, IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public bool IsRunning(Game game) => false;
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

    private CoverService Service(Func<Uri, (HttpStatusCode, byte[])> answer) =>
        new(new HttpClient(new FakeHandler(answer)), _cache.Path);

    private static Game GameWith(params string[] covers) => new()
    {
        ProviderId = "test",
        StoreId = "1",
        Title = "Test",
        InstallDirectory = "",
        RemoteCovers = covers.Select(c => new Uri(c)).ToList(),
    };

    public void Dispose() => _cache.Dispose();

    private sealed class FakeHandler(Func<Uri, (HttpStatusCode Status, byte[] Body)> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = answer(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }
}
