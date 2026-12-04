using GameLauncher.App.Imaging;
using GameLauncher.App.ViewModels;

namespace GameLauncher.Tests;

public class AppTests
{
    [Theory]
    [InlineData("2026-12-04 23:00", "Heute gespielt")]
    [InlineData("2026-12-03 23:59", "Gestern gespielt")]
    [InlineData("2026-11-28 08:00", "Vor 6 Tagen gespielt")]
    [InlineData("2026-11-27 08:00", "Gespielt am 27.11.2026")]
    public void DatumWirdVerstaendlichAngezeigt(string played, string expected) =>
        Assert.Equal(expected, RelativeDate.Format(DateTime.Parse(played), new DateTime(2026, 12, 4, 9, 0, 0)));

    [Fact]
    public async Task LiestSymbolAusExe()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        Assert.NotNull(await ExecutableIcon.LoadAsync(Path.Combine(windows, "explorer.exe")));
        Assert.Null(await ExecutableIcon.LoadAsync(@"Z:\gibt\es\nicht.exe"));
    }
}