using System.Net;
using System.Runtime.CompilerServices;
using GameLauncher.App.Services;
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

/// <summary>Beantwortet Internetanfragen ohne Internet.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, (HttpStatusCode Status, byte[] Body)> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (status, body) = answer(request);
        return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
    }
}

internal static class TestUpdates
{
    public static UpdateService Create(HttpClient http, string folder) =>
        new(http, new Version(1, 0, 0, 0), System.IO.Path.Combine(folder, "Updates"));
}

/// <summary>Ersetzt Dateidialoge, Explorer und Autostart.</summary>
internal sealed class FakeDesktop : IDesktop
{
    public string? Executable { get; set; }

    public string? Image { get; set; }

    public List<string> OpenedFolders { get; } = [];

    public bool StartsWithWindows { get; set; }

    public bool IsInstalled { get; set; } = true;

    public List<string> StartedInstallers { get; } = [];

    public void StartInstaller(string path) => StartedInstallers.Add(path);

    public List<PowerAction> PowerActions { get; } = [];

    public void Power(PowerAction action) => PowerActions.Add(action);

    public string? PowerScheme { get; set; } = "ausgewogen";

    /// <summary>Energiepläne, die es auf diesem "PC" gibt.</summary>
    public HashSet<string> PowerSchemes { get; } = ["ausgewogen", SystemTuning.HighPerformance];

    public List<int> PrioritizedProcesses { get; } = [];

    public List<bool> LauncherBackground { get; } = [];

    public List<RunningApp> RunningApps { get; } = [];

    public List<string> StartedApps { get; } = [];

    public string? GetPowerScheme() => PowerScheme;

    public bool SetPowerScheme(string scheme)
    {
        if (!PowerSchemes.Contains(scheme))
        {
            return false;
        }

        PowerScheme = scheme;
        return true;
    }

    public void Prioritize(IReadOnlyCollection<int> processIds) => PrioritizedProcesses.AddRange(processIds);

    public void SetLauncherBackground(bool background) => LauncherBackground.Add(background);

    public IReadOnlyList<RunningApp> FindApps(IReadOnlyCollection<string> names) =>
        RunningApps.Where(a => names.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).ToList();

    public void StartApp(string path) => StartedApps.Add(path);

    public string? PickExecutable() => Executable;

    public string? PickImage() => Image;

    public string? SaveFile { get; set; }

    public string? PickSaveFile(string title, string fileName, string filter) => SaveFile;

    public void OpenFolder(string path) => OpenedFolders.Add(path);

    public List<int> ClosedProcesses { get; } = [];

    /// <summary>Wie viele Fenster auf die Bitte zum Schließen reagieren.</summary>
    public int WindowCount { get; set; } = 1;

    public List<int> TerminatedProcesses { get; } = [];

    public int CloseWindows(IReadOnlyCollection<int> processIds)
    {
        ClosedProcesses.AddRange(processIds);
        return WindowCount;
    }

    public bool Terminate(IReadOnlyCollection<int> processIds)
    {
        TerminatedProcesses.AddRange(processIds);
        return true;
    }

    public List<string> OpenedWebsites { get; } = [];

    public void OpenWebsite(string address) => OpenedWebsites.Add(address);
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

    public string? LaunchHint { get; init; }

    public bool CanStop { get; set; } = true;

    public bool CanOpenInClient => true;

    public List<string> Opened { get; } = [];

    public void OpenInClient(Game game) => Opened.Add(game.Title);

    public bool ClientStartedByLauncher { get; set; }

    public void CloseClient() => ClientStartedByLauncher = false;
}
