using System.Net;
using System.Security.Cryptography;
using System.Text;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

public sealed class UpdateTests : IDisposable
{
    private const string DownloadAddress = "https://github.com/jokerjas-bot/Game-Launcher/releases/download/v1.2.0/GameLauncher-Setup-1.2.0.exe";
    private static readonly byte[] Installer = RandomNumberGenerator.GetBytes(300_000);

    private readonly TempFolder _folder = new();
    private readonly FakeDesktop _desktop = new();
    private byte[] _download = Installer;

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("v1.10", "1.10.0")]
    [InlineData("v1.0.0", null)]
    [InlineData("v0.9.9", null)]
    public async Task FindetNurNeuereVersionen(string tag, string? expected)
    {
        var update = await Service(Release(tag)).FindAsync();
        Assert.Equal(expected, update?.Version.ToString());
    }

    [Fact]
    public async Task OhneReleaseGibtEsKeinUpdateUndOhneNetzEineMeldung()
    {
        Assert.Null(await Service(null).FindAsync());
        await Assert.ThrowsAsync<UpdateException>(() => Service("kein JSON").FindAsync());
        await Assert.ThrowsAsync<UpdateException>(() => Service(Release("nightly")).FindAsync());
    }

    [Fact]
    public async Task NimmtNurInstallerAusDemEigenenProjektMitPruefsumme()
    {
        Assert.Null((await Service(Release(address: "https://example.com/GameLauncher-Setup-1.2.0.exe")).FindAsync())!.Installer);
        Assert.Null((await Service(Release(digest: "")).FindAsync())!.Installer);
        Assert.Equal(DownloadAddress, (await Service(Release()).FindAsync())!.Installer!.ToString());
    }

    [Fact]
    public async Task LaedtDenInstallerUndRaeumtIhnSpaeterWeg()
    {
        var service = Service(Release());
        var file = await service.DownloadAsync((await service.FindAsync())!);
        Assert.Equal(Installer, File.ReadAllBytes(file));

        service.DeleteDownloads();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task VerwirftVeraenderteDateien()
    {
        _download = [.. Installer[..^1], (byte)(Installer[^1] ^ 1)];
        var service = Service(Release());
        var update = (await service.FindAsync())!;
        await Assert.ThrowsAsync<UpdateException>(() => service.DownloadAsync(update));
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder.Path, "Updates")));
    }

    [Fact]
    public async Task InstalliertErstNachKlickUndNieWaehrendEinesSpiels()
    {
        var playing = true;
        var service = Service(Release());
        var dialog = new UpdateViewModel((await service.FindAsync())!, service, _desktop, () => playing);

        await dialog.InstallCommand.ExecuteAsync(null);
        Assert.Empty(_desktop.StartedInstallers);
        Assert.Contains("läuft ein Spiel", dialog.Status);

        playing = false;
        await dialog.InstallCommand.ExecuteAsync(null);
        Assert.Single(_desktop.StartedInstallers);
    }

    [Fact]
    public async Task PortableKopieFuehrtNurZurDownloadSeite()
    {
        _desktop.IsInstalled = false;
        var service = Service(Release());
        var dialog = new UpdateViewModel((await service.FindAsync())!, service, _desktop, () => false);
        await dialog.InstallCommand.ExecuteAsync(null);

        Assert.Equal([UpdateService.ReleasePage], _desktop.OpenedWebsites);
        Assert.Empty(_desktop.StartedInstallers);
    }

    public void Dispose() => _folder.Dispose();

    private static string Release(string tag = "v1.2.0", string address = DownloadAddress, string? digest = null) => $$"""
        {
          "tag_name": "{{tag}}",
          "assets": [
            { "name": "GameLauncher-1.2.0-portabel.exe", "size": 1, "digest": "sha256:00", "browser_download_url": "https://github.com/x" },
            { "name": "GameLauncher-Setup-1.2.0.exe", "size": {{Installer.Length}},
              "digest": "{{digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant()}}",
              "browser_download_url": "{{address}}" }
          ]
        }
        """;

    private UpdateService Service(string? release) => TestUpdates.Create(
        new HttpClient(new FakeHandler(request => request.RequestUri!.Host == "api.github.com"
            ? release is null ? (HttpStatusCode.NotFound, []) : (HttpStatusCode.OK, Encoding.UTF8.GetBytes(release))
            : (HttpStatusCode.OK, _download))),
        _folder.Path);
}
