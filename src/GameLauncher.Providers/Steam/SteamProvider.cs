using System.ComponentModel;
using System.Diagnostics;
using GameLauncher.Core;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using Microsoft.Win32;

namespace GameLauncher.Providers.Steam;

public sealed class SteamProvider : IStoreProvider
{
    public const string ProviderId = "steam";

    private const string ClientProcess = "steam.exe";
    private const string SteamKey = @"HKEY_CURRENT_USER\Software\Valve\Steam";
    private static readonly TimeSpan ClientStartTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private volatile bool _clientStarted;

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
                    _clientStarted = true;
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
    public bool IsRunning(Game game, ProcessSnapshot processes) =>
        Registry.GetValue($@"{SteamKey}\Apps\{game.StoreId}", "Running", 0) is 1 && processes.Contains(ClientProcess);

    public bool CanOpenInClient => true;

    /// <summary>Öffnet die Seite des Spiels in der Steam-Bibliothek.</summary>
    public void OpenInClient(Game game)
    {
        _clientStarted = false; // Der Nutzer arbeitet jetzt selbst mit Steam, also nicht mehr automatisch schließen.
        try
        {
            Process.Start(new ProcessStartInfo($"steam://nav/games/details/{game.StoreId}") { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            throw new LaunchException($"Steam konnte nicht geöffnet werden: {e.Message}", e);
        }
    }

    public bool CanManage => true;

    public void Manage(Game game, ManageAction action)
    {
        var target = action switch
        {
            ManageAction.StorePage => $"https://store.steampowered.com/app/{game.StoreId}",
            ManageAction.Verify => $"steam://validate/{game.StoreId}",
            _ => $"steam://uninstall/{game.StoreId}",
        };

        if (action != ManageAction.StorePage)
        {
            _clientStarted = false; // Der Nutzer arbeitet jetzt selbst mit Steam.
        }

        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            throw new LaunchException($"Steam konnte nicht geöffnet werden: {e.Message}", e);
        }
    }

    public bool ClientStartedByLauncher => _clientStarted && (_clientStarted = IsClientProcessAlive());

    /// <summary>"-shutdown" ist Steams eigener Befehl zum geordneten Beenden.</summary>
    public void CloseClient()
    {
        _clientStarted = false;
        if (FindSteamExe() is { } exe)
        {
            Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false })?.Dispose();
        }
    }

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
               && Registry.GetValue(key, "pid", 0) is int pid && ProcessSnapshot.Capture().IdsOf(ClientProcess).Contains(pid);
    }

    private static bool IsClientProcessAlive() => ProcessSnapshot.Capture().Contains(ClientProcess);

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
