using System.ComponentModel;
using System.Diagnostics;
using GameLauncher.Core;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using Microsoft.Win32;

namespace GameLauncher.Providers.Epic;

public sealed class EpicProvider : IStoreProvider
{
    public const string ProviderId = "epic";

    private const string ClientProcess = "EpicGamesLauncher.exe";
    private const string ProtocolKey = @"HKEY_CLASSES_ROOT\com.epicgames.launcher\shell\open\command";

    public string Id => ProviderId;

    public string DisplayName => "Epic Games";

    public bool IsInstalled => FindClientExe() is not null;

    public IReadOnlyList<Game> DetectGames(CancellationToken cancellationToken = default) =>
        new EpicLibrary(FindModernData(), FindLegacyData()).ReadGames(cancellationToken);

    public Task LaunchAsync(Game game, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!IsInstalled)
        {
            throw new LaunchException("Der Epic Games Launcher wurde auf diesem PC nicht gefunden.");
        }

        progress?.Report(ProcessSnapshot.Capture().Contains(ClientProcess)
            ? $"{game.Title} startet …"
            : $"Epic startet im Hintergrund, danach {game.Title} …");
        try
        {
            // Der Link startet bei Bedarf auch den Client selbst. "silent" hält dessen Fenster im Hintergrund.
            Process.Start(new ProcessStartInfo(BuildLaunchUri(game.StoreId)) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            throw new LaunchException($"Epic Games konnte nicht gestartet werden: {e.Message}", e);
        }

        return Task.CompletedTask;
    }

    public bool IsRunning(Game game, ProcessSnapshot processes) => processes.IsRunning(game);

    /// <param name="storeId">Namespace, Artikel und App-Name, durch Doppelpunkte getrennt.</param>
    public static string BuildLaunchUri(string storeId) =>
        $"com.epicgames.launcher://apps/{Uri.EscapeDataString(storeId)}?action=launch&silent=true";

    /// <summary>Beim neuen Launcher steht der Datenordner im Benutzerzweig der Registry.</summary>
    private static string FindModernData() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Epic Games\EpicGamesLauncher", "AppDataPath", null) is string { Length: > 0 } path
            ? path
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");

    private static string FindLegacyData() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic");

    /// <summary>Liest die EXE aus der Protokoll-Registrierung, z. B. "C:\...\EpicGamesLauncher.exe" "%1".</summary>
    private static string? FindClientExe()
    {
        if (Registry.GetValue(ProtocolKey, null, null) is not string command)
        {
            return null;
        }

        var exe = command.StartsWith('"') ? command.Split('"')[1] : command.Split(" %1")[0].Trim();
        return File.Exists(exe) ? exe : null;
    }
}
