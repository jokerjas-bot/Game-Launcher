using System.ComponentModel;
using System.Diagnostics;
using GameLauncher.Core;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Providers.Manual;

/// <summary>Von Hand hinzugefügte Spiele, die ohne Store-Client starten.</summary>
public sealed class ManualProvider(LauncherDatabase database) : IStoreProvider
{
    public const string ProviderId = "manual";

    private const int ErrorCancelledByUser = 1223;

    public string Id => ProviderId;

    public string DisplayName => "Selbst hinzugefügt";

    public bool IsInstalled => true;

    /// <summary>Fehlt die Datei, etwa auf einem abgezogenen Laufwerk, erscheint das Spiel erst wieder, wenn sie da ist.</summary>
    public IReadOnlyList<Game> DetectGames(CancellationToken cancellationToken = default) =>
        database.LoadManualGames().Where(g => File.Exists(g.ExecutablePath)).Select(ToGame).ToList();

    public Task LaunchAsync(Game game, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var entry = database.LoadManualGames().FirstOrDefault(g => g.Id == game.StoreId);
        if (entry is null || !File.Exists(entry.ExecutablePath))
        {
            throw new LaunchException($"Die Programmdatei von {game.Title} wurde nicht gefunden.");
        }

        progress?.Report($"{game.Title} startet …");
        try
        {
            // Über die Shell, damit Programme mit Administratorrechten die übliche Windows-Abfrage zeigen.
            Process.Start(new ProcessStartInfo(entry.ExecutablePath, entry.Arguments)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(entry.ExecutablePath),
            })?.Dispose();
        }
        catch (Win32Exception e)
        {
            throw new LaunchException(e.NativeErrorCode == ErrorCancelledByUser
                ? $"Der Start von {game.Title} wurde abgebrochen."
                : $"{game.Title} konnte nicht gestartet werden: {e.Message}", e);
        }

        return Task.CompletedTask;
    }

    public bool IsRunning(Game game, ProcessSnapshot processes) => processes.IsRunning(game);

    private static Game ToGame(ManualGame entry) => new()
    {
        ProviderId = ProviderId,
        StoreId = entry.Id,
        Title = entry.Title,
        InstallDirectory = Path.GetDirectoryName(entry.ExecutablePath)!,
        ExecutablePath = entry.ExecutablePath,
        InstalledExecutables = [Path.GetFileName(entry.ExecutablePath)],
    };
}
