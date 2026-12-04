using System.Runtime.CompilerServices;
using GameLauncher.Core;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

internal static class TestSetup
{
    /// <summary>Verhindert, dass Tests in das echte Protokoll oder den echten Cover-Cache schreiben.</summary>
    [ModuleInitializer]
    internal static void UseIsolatedDataFolder() => Environment.SetEnvironmentVariable(
        AppPaths.OverrideVariable, Path.Combine(Path.GetTempPath(), "GameLauncherTests", "data"));
}

/// <summary>Ordner, der nach dem Test wieder verschwindet.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("GameLauncherTest_").FullName;

    public string Write(string relativePath, string content)
    {
        var file = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    public string CreateFolder(string relativePath) =>
        Directory.CreateDirectory(System.IO.Path.Combine(Path, relativePath)).FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>Store ohne echten Client.</summary>
internal sealed class FakeProvider(string id, params string[] titles) : IStoreProvider
{
    public bool Fails { get; init; }

    public Func<Game, Game> Customize { get; init; } = game => game;

    public List<string> Launched { get; } = [];

    public HashSet<string> Running { get; } = [];

    public string Id => id;

    public string DisplayName => id;

    public bool IsInstalled => true;

    public IReadOnlyList<Game> DetectGames(CancellationToken cancellationToken = default) => Fails
        ? throw new InvalidOperationException("Testfehler")
        : titles.Select(t => Customize(new Game { ProviderId = id, StoreId = t, Title = t, InstallDirectory = "" })).ToList();

    public Task LaunchAsync(Game game, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Fails)
        {
            throw new LaunchException("Start fehlgeschlagen");
        }

        Launched.Add(game.Title);
        return Task.CompletedTask;
    }

    public bool IsRunning(Game game, ProcessSnapshot processes) => Running.Contains(game.Title);
}
