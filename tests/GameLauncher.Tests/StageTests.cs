using System.Net;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameLauncher.App.Imaging;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

/// <summary>Listenansicht mit Spielseite und Startbereich der Kachelansicht.</summary>
public sealed class StageTests : DatabaseTest
{
    private readonly FakeProvider _store = new("Store", "Alpha", "Beta", "Gamma")
    {
        Customize = g => g with { LastPlayed = g.Title == "Beta" ? Start : null },
    };

    [Fact]
    public void ListeBeginntMitZuletztGespieltemUndMerktSichDieAnsicht()
    {
        OnUiThread(async model =>
        {
            Assert.True(model.ShowAsGrid);
            model.ShowAsList = true;
            Assert.Equal("Beta", model.SelectedTile?.Title);
            Assert.Equal("Beta", model.Page?.Tile.Title);
            Assert.Same(model.Page, model.Stage);

            model.SelectedTile = Tile(model, "Gamma");
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.Equal("Gamma", model.Page?.Tile.Title);
        });
        OnUiThread(model =>
        {
            Assert.True(model.ShowAsList);
            Assert.NotNull(model.Page);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void SuchePasstDieSpielseiteAn() => OnUiThread(model =>
    {
        model.ShowAsList = true;
        model.SearchText = "alp";
        Assert.Equal("Alpha", model.Page?.Tile.Title);

        model.SearchText = "xyz";
        Assert.Null(model.Page);
        Assert.Null(model.SelectedTile);

        model.SearchText = "";
        Assert.NotNull(model.Page);
        return Task.CompletedTask;
    });

    [Fact]
    public void StartbereichZeigtLaufendesSpielUndWeichtDerSuche() => OnUiThread(async model =>
    {
        Assert.Equal("Beta", model.Spotlight?.Tile.Title);
        Assert.True(model.ShowSpotlight);

        model.SearchText = "a";
        Assert.False(model.ShowSpotlight);
        model.SearchText = "";
        Assert.True(model.ShowSpotlight);

        _store.Running.Add("Gamma");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Gamma", model.Spotlight?.Tile.Title);
    });

    [Fact]
    public void GeschlossenesFensterHaeltKeineSpielseite() => OnUiThread(async model =>
    {
        model.ShowAsList = true;
        await model.SetWindowVisibleAsync(false);
        Assert.Null(model.Page);
        Assert.Null(model.Spotlight);

        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Null(model.Stage);

        await model.SetWindowVisibleAsync(true);
        Assert.NotNull(model.Page);
    });

    [Theory]
    [InlineData(200, 0, 0)]
    [InlineData(20, 20, 220)]
    [InlineData(120, 0, 160)]
    [InlineData(240, 220, 30)]
    public void SpielfarbeBleibtMitDunklerSchriftLesbar(byte red, byte green, byte blue)
    {
        var accent = Ambience.Create(Fill(red, green, blue)).Accent;
        Assert.NotNull(accent);
        Assert.True(Ambience.Luminance(accent.Value) >= Ambience.MinLuminance);
    }

    [Fact]
    public void GrauesBildHatKeineEigeneFarbe() => Assert.Null(Ambience.Create(Fill(90, 92, 95)).Accent);

    private static BitmapSource Fill(byte red, byte green, byte blue)
    {
        var pixels = Enumerable.Range(0, 40 * 20).SelectMany(_ => new byte[] { blue, green, red, 255 }).ToArray();
        return BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgr32, null, pixels, 40 * 4);
    }

    private static GameTileViewModel Tile(MainViewModel model, string title) =>
        model.Games.Cast<GameTileViewModel>().Single(t => t.Title == title);

    private void OnUiThread(Func<MainViewModel, Task> test) => UiThread.Run(async () =>
    {
        var http = new HttpClient(new FakeHandler(_ => (HttpStatusCode.NotFound, [])));
        var model = new MainViewModel(new LauncherServices(
            new LibraryService([_store]), new CoverService(http, Path.Combine(Folder, "Cover")), new SteamGridDbClient(http, () => null),
            Database, new PlaytimeTracker(Database), new LauncherSettings(Database), new FakeDesktop(), TestUpdates.Create(http, Folder)));
        await model.SetWindowVisibleAsync(true);
        await model.RefreshCommand.ExecuteAsync(null);
        await test(model);
    });
}
