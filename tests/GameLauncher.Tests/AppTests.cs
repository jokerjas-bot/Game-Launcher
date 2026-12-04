using GameLauncher.App.Imaging;
using GameLauncher.App.ViewModels;

namespace GameLauncher.Tests;

public class AppTests
{
    [Theory]
    [InlineData("2026-12-04 23:00", "Heute")]
    [InlineData("2026-12-03 23:59", "Gestern")]
    [InlineData("2026-11-28 08:00", "Vor 6 Tagen")]
    [InlineData("2026-11-27 08:00", "27.11.2026")]
    public void DatumWirdVerstaendlichAngezeigt(string played, string expected) =>
        Assert.Equal(expected, PlayedText.Date(DateTime.Parse(played), new DateTime(2026, 12, 4, 9, 0, 0)));

    [Theory]
    [InlineData(0.5, "unter 1 Min.")]
    [InlineData(59.9, "59 Min.")]
    [InlineData(60, "1 Std.")]
    [InlineData(215, "3,5 Std.")]
    [InlineData(74100, "1.235 Std.")]
    public void SpielzeitWirdVerstaendlichAngezeigt(double minutes, string expected) =>
        Assert.Equal(expected, PlayedText.Duration(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void UntertitelVerbindetDatumUndSpielzeit()
    {
        var now = new DateTime(2026, 12, 4, 9, 0, 0);
        DateTimeOffset played = now.AddDays(-1);

        Assert.Equal("Noch nicht gespielt", PlayedText.Summary(null, null, now));
        Assert.Equal("40 Min. gespielt", PlayedText.Summary(null, TimeSpan.FromMinutes(40), now));
        Assert.Equal("Gestern gespielt", PlayedText.Summary(played, null, now));
        Assert.Equal("Gestern · 2 Std.", PlayedText.Summary(played, TimeSpan.FromHours(2), now));
    }

    [Fact]
    public async Task LiestSymbolAusExe()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        Assert.NotNull(await ExecutableIcon.LoadAsync(Path.Combine(windows, "explorer.exe")));
        Assert.Null(await ExecutableIcon.LoadAsync(@"Z:\gibt\es\nicht.exe"));
    }
}