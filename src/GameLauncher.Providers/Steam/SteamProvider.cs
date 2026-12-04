using System.ComponentModel;
using System.Diagnostics;
using GameLauncher.Core;
using GameLauncher.Core.Models;
using Microsoft.Win32;

namespace GameLauncher.Providers.Steam;

public sealed class SteamProvider : IStoreProvider
{
    public const string ProviderId = "steam";

    private const string SteamKey = @"HKEY_CURRENT_USER\Software\Valve\Steam";
    private static readonly TimeSpan ClientStartTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    public string Id => ProviderId;

    public string DisplayName => "Steam";

    public bool IsInstalled => FindSteamExe() is not null;

    public IReadOnlyList<Game> DetectGames(CancellationToken cancellationToken = default) =>
        FindSteamExe() is { } exe
            ? new SteamLibrary(Path.GetDirectoryName(exe)!).ReadGames(cancellationToken)
            : [];

    public async Task LaunchAsync(Game game, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var steamExe = FindSteamExe()
                       ?? throw new LaunchException("Steam wurde auf diesem PC nicht gefunden.");
        if (!uint.TryParse(game.StoreId, out var appId))
        {
            throw new LaunchException($"{game.Title} hat keine gültige Steam-Kennung.");
        }

        try
        {
            if (!IsClientReady())
            {
                progress?.Report("Steam startet im Hintergrund …");
                if (!IsClientProcessAlive())
                {
                    Process.Start(new ProcessStartInfo(steamExe, "-silent") { UseShellExecute = false })?.Dispose();
                }

                await WaitForClientAsync(cancellationToken).ConfigureAwait(false);
            }

            progress?.Report($"{game.Title} startet …");
            Process.Start(new ProcessStartInfo($"steam://rungameid/{appId}") { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            throw new LaunchException($"Steam konnte nicht gestartet werden: {e.Message}", e);
        }
    }

    /// <summary>Steam pflegt diesen Wert selbst, ein Zugriff auf den Spielprozess ist nicht nötig.</summary>
    public bool IsRunning(Game game) =>
        Registry.GetValue($@"{SteamKey}\Apps\{game.StoreId}", "Running", 0) is 1 && IsClientProcessAlive();

    private static async Task WaitForClientAsync(CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        // Alte Anmeldewerte können vom letzten Lauf stehen geblieben sein, deshalb erst nach der ersten Pause prüfen.
        do
        {
            if (elapsed.Elapsed > ClientStartTimeout)
            {
                throw new LaunchException(
                    "Steam ist noch nicht bereit. Melde dich bei Steam an oder warte ein Update ab und starte das Spiel dann erneut.");
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }
        while (!IsClientReady());
    }

    /// <summary>
    /// Bereit heißt: Ein Benutzer ist angemeldet und der eingetragene Client-Prozess läuft.
    /// Nach einem Absturz bleiben alte Registry-Werte stehen, deshalb zählt auch die Prozessnummer.
    /// </summary>
    private static bool IsClientReady()
    {
        const string key = $@"{SteamKey}\ActiveProcess";
        return Registry.GetValue(key, "ActiveUser", 0) is int user && user != 0
               && Registry.GetValue(key, "pid", 0) is int pid && SteamProcessIds().Contains(pid);
    }

    private static bool IsClientProcessAlive() => SteamProcessIds().Count > 0;

    private static List<int> SteamProcessIds()
    {
        var ids = new List<int>();
        foreach (var process in Process.GetProcessesByName("steam"))
        {
            ids.Add(process.Id);
            process.Dispose();
        }

        return ids;
    }

    private static string? FindSteamExe()
    {
        var path = Registry.GetValue(SteamKey, "SteamPath", null) as string
                   ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var exe = Path.GetFullPath(Path.Combine(path, "steam.exe"));
        return File.Exists(exe) ? exe : null;
    }
}
