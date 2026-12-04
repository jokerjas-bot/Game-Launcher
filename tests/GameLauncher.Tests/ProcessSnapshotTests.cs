using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

public class ProcessSnapshotTests
{
    private static readonly Game Rocket = new()
    {
        ProviderId = "test",
        StoreId = "1",
        Title = "Rakete",
        InstallDirectory = @"D:\Spiele\Rakete",
        InstalledExecutables = ["Launcher.exe"],
    };

    [Theory]
    [InlineData(@"D:\Spiele\Rakete\bin\Launcher.exe", true)]
    [InlineData(@"d:\spiele\rakete\launcher.exe", true)]
    [InlineData(@"D:\Spiele\Rakete 2\Launcher.exe", false)]
    [InlineData(@"C:\Anderes\Launcher.exe", false)]
    [InlineData(null, true)]
    public void AllgemeinerNameZaehltNurImSpielordner(string? path, bool expected) =>
        Assert.Equal(expected, new ProcessSnapshot([(7, "launcher.EXE")], _ => path).IsRunning(Rocket));

    /// <summary>Wichtig für VALORANT: Der Spielprozess darf dafür nicht geöffnet werden.</summary>
    [Fact]
    public void EindeutigerNameGenuegtOhneDenProzessAnzufassen()
    {
        var game = Rocket with { ProcessNames = ["VALORANT-Win64-Shipping.exe"] };
        var snapshot = new ProcessSnapshot(
            [(1, "VALORANT-Win64-Shipping.exe")], _ => throw new InvalidOperationException("Prozess wurde geöffnet"));

        Assert.True(snapshot.IsRunning(game));
    }

    [Fact]
    public void FindetDenEigenenProzess()
    {
        var path = Environment.ProcessPath!;
        var self = Rocket with
        {
            InstallDirectory = Path.GetDirectoryName(path)!,
            InstalledExecutables = [Path.GetFileName(path)],
        };

        Assert.True(ProcessSnapshot.Capture().IsRunning(self));
        Assert.False(ProcessSnapshot.Capture().IsRunning(self with { InstallDirectory = @"Z:\anderswo" }));
    }
}
