using GameLauncher.App.Services;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>
/// Spielmodus: Solange ein Spiel läuft, tritt der Launcher zurück und räumt für das Spiel auf.
/// Er senkt seine eigene Priorität, gibt Speicher frei und pausiert die Update-Suche. Auf Wunsch schaltet er
/// den Energieplan auf Höchstleistung, gibt dem Spiel Vorrang und beendet Programme aus einer Liste.
/// Nach dem Spiel stellt er alles wieder her und startet die beendeten Programme neu.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>So lange dürfen Programme aus der Liste sich selbst schließen, bevor sie beendet werden.</summary>
    public static readonly TimeSpan AppCloseGrace = TimeSpan.FromSeconds(8);

    private readonly List<RunningApp> _closedForGame = [];

    /// <summary>Ob der Spielmodus gerade greift.</summary>
    public bool IsGameModeActive { get; private set; }

    /// <summary>Wird nach jeder Prüfung der laufenden Spiele aufgerufen.</summary>
    /// <param name="started">Spiele, die seit der letzten Prüfung neu laufen.</param>
    /// <summary>So lange nach dem Spielende warten geschlossene Programme, bevor sie wieder starten.</summary>
    public static readonly TimeSpan AppRestartDelay = TimeSpan.FromSeconds(3);

    private async Task UpdateGameModeAsync(IReadOnlyList<GameTileViewModel> started)
    {
        var playing = _tiles.Any(t => t.State is PlayState.Running or PlayState.Stopping);
        if (playing && !IsGameModeActive)
        {
            EnterGameMode();
        }
        else if (!playing && IsGameModeActive)
        {
            ExitGameMode();
        }

        if (playing && _services.Settings.GameModePriority)
        {
            foreach (var tile in started)
            {
                _services.Desktop.Prioritize(await FindProcessesAsync(tile.Game));
            }
        }
    }

    private void EnterGameMode()
    {
        IsGameModeActive = true;
        _updateTimer.Stop();
        _services.Desktop.SetLauncherBackground(true);

        var done = new List<string>();
        if (_services.Settings.GameModePowerPlan
            && _services.Desktop.GetPowerScheme() is { } previous
            && !string.Equals(previous, SystemTuning.HighPerformance, StringComparison.OrdinalIgnoreCase)
            && _services.Desktop.SetPowerScheme(SystemTuning.HighPerformance))
        {
            _services.Settings.SavedPowerScheme = previous;
            done.Add("Höchstleistung");
        }

        var apps = _services.Settings.GameModeCloseApps is { Count: > 0 } names ? _services.Desktop.FindApps(names) : [];
        if (apps.Count > 0)
        {
            _closedForGame.AddRange(apps.DistinctBy(a => a.Path, StringComparer.OrdinalIgnoreCase));
            _services.Desktop.CloseWindows(apps.Select(a => a.Id).ToList());
            _ = EndRemainingAppsAsync(apps);
            var count = apps.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            done.Add(count == 1 ? "1 Programm beendet" : $"{count} Programme beendet");
        }

        Log.Info($"Spielmodus an{(done.Count > 0 ? ": " + string.Join(", ", done) : "")}");
        if (done.Count > 0)
        {
            ShowInfo($"Spielmodus an: {string.Join(", ", done)}");
        }
    }

    /// <summary>
    /// Viele Programme schließen sich beim Klick aufs X nur in den Infobereich. Wer nach der Schonfrist noch läuft,
    /// wird beendet; der Nutzer hat diese Programme ausdrücklich dafür eingetragen.
    /// </summary>
    private async Task EndRemainingAppsAsync(IReadOnlyList<RunningApp> apps)
    {
        await Task.Delay(AppCloseGrace);
        if (!IsGameModeActive)
        {
            return;
        }

        var ids = apps.Select(a => a.Id).ToHashSet();
        var remaining = _services.Desktop.FindApps(apps.Select(a => a.Name).Distinct().ToList()).Where(a => ids.Contains(a.Id)).ToList();
        if (remaining.Count > 0)
        {
            _services.Desktop.Terminate(remaining.Select(a => a.Id).ToList());
        }
    }

    private void ExitGameMode()
    {
        IsGameModeActive = false;
        RestorePowerScheme();
        _services.Desktop.SetLauncherBackground(false);
        _ = RestartClosedAppsAsync();
        _updateTimer.Start();
        Log.Info("Spielmodus aus");
    }

    /// <summary>
    /// Startet die für das Spiel beendeten Programme wieder, sofern sie nicht schon von selbst laufen. Erst nach der
    /// Schließanimation und abseits der Oberfläche, damit die Rückkehr zur Bibliothek nicht stockt.
    /// </summary>
    private async Task RestartClosedAppsAsync()
    {
        var apps = _closedForGame.ToList();
        _closedForGame.Clear();
        if (apps.Count == 0)
        {
            return;
        }

        await Task.Delay(AppRestartDelay);
        var desktop = _services.Desktop;
        await Task.Run(() =>
        {
            var running = desktop.FindApps(apps.Select(a => a.Name).Distinct().ToList()).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var app in apps.Where(a => !running.Contains(a.Name)))
            {
                desktop.StartApp(app.Path);
            }
        });
    }

    /// <summary>Stellt den Energieplan von vor dem Spiel wieder her, auch nach einem Absturz beim nächsten Start.</summary>
    private void RestorePowerScheme()
    {
        if (_services.Settings.SavedPowerScheme is { } saved)
        {
            _services.Desktop.SetPowerScheme(saved);
            _services.Settings.SavedPowerScheme = null;
        }
    }
}
