using System.ComponentModel;
using System.Diagnostics;
using GameLauncher.Core;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Providers.Riot;

/// <summary>Steuert nur den Riot Client fern. Spielprozesse werden weder geöffnet noch verändert.</summary>
public sealed class RiotProvider : IStoreProvider
{
    public const string ProviderId = "riot";

    private readonly RiotLibrary _library = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games"));

    public string Id => ProviderId;

    public string DisplayName => "Riot Games";

    public bool IsInstalled => _library.FindClientExe() is not null;

    /// <summary>Schlüssel, unter dem ein Riot-Spiel in der gemeinsamen Bibliothek steht.</summary>
    public static string KeyFor(string product, string patchline) => $"{ProviderId}:{product}.{patchline}";

    public IReadOnlyList<Game> DetectGames(CancellationToken cancellationToken = default) => _library.ReadGames(cancellationToken);

    public Task LaunchAsync(Game game, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var arguments = BuildLaunchArguments(game.StoreId);
        progress?.Report($"Der Riot Client öffnet sich. Klick dort auf „Play“, um {game.Title} zu starten.");
        StartClient(arguments);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Riot hat den automatischen Start serverseitig abgeschaltet (Schalter "autoLaunch.disabled" im Protokoll des
    /// Clients). Der Startbefehl öffnet seitdem nur noch die Seite des Spiels, auch über Riots eigene Verknüpfung.
    /// Den Klick nachzuahmen kommt wegen Vanguard nicht infrage.
    /// </summary>
    public string? LaunchHint => "Im Riot Client auf „Play“ klicken";

    public bool IsRunning(Game game, ProcessSnapshot processes) => processes.IsRunning(game);

    /// <summary>
    /// Der Cheat-Schutz Vanguard soll nie einen Zugriff von außen auf das Spiel sehen,
    /// auch keinen harmlosen. Riot-Spiele beendet der Nutzer deshalb im Spiel selbst.
    /// </summary>
    public bool CanStop => false;

    public bool CanOpenInClient => true;

    public void OpenInClient(Game game) => StartClient([]);

    private void StartClient(string[] arguments)
    {
        var client = _library.FindClientExe()
                     ?? throw new LaunchException("Der Riot Client wurde auf diesem PC nicht gefunden.");
        var start = new ProcessStartInfo(client) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(client) };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            Process.Start(start)?.Dispose();
        }
        catch (Win32Exception e)
        {
            throw new LaunchException($"Der Riot Client konnte nicht gestartet werden: {e.Message}", e);
        }
    }

    /// <param name="storeId">Produkt und Patchline, z. B. "valorant.live".</param>
    public static string[] BuildLaunchArguments(string storeId) => storeId.Split('.') is [var product, var patchline]
        ? [$"--launch-product={product}", $"--launch-patchline={patchline}"]
        : throw new LaunchException($"Ungültige Riot-Kennung: {storeId}");
}
