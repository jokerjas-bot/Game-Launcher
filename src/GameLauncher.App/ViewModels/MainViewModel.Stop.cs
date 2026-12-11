using CommunityToolkit.Mvvm.Input;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Spiele beenden: erst höflich wie mit dem X des Fensters, auf ausdrücklichen Wunsch auch erzwungen.</summary>
public sealed partial class MainViewModel
{
    /// <summary>So lange darf ein Spiel speichern und aufräumen, bevor das Erzwingen angeboten wird.</summary>
    private static readonly TimeSpan StopGracePeriod = TimeSpan.FromSeconds(15);

    public bool CanStopGame(Game game) => _services.Library.ProviderFor(game).CanStop;

    /// <summary>Hauptknopf eines Spiels: je nach Zustand spielen oder beenden.</summary>
    [RelayCommand]
    private void PlayOrStop(GameTileViewModel tile)
    {
        if (tile.CanStop)
        {
            StopGame(tile);
        }
        else
        {
            PlayCommand.Execute(tile);
        }
    }

    private void StopGame(GameTileViewModel tile) => OpenDialog(new ConfirmViewModel(
        $"{tile.Title} beenden?",
        "Das Spiel wird geschlossen wie mit dem X des Fensters. Nicht gespeicherter Fortschritt kann verloren gehen.",
        "Beenden",
        async () =>
        {
            CloseDialog();
            await CloseGameAsync(tile);
        }));

    private async Task CloseGameAsync(GameTileViewModel tile)
    {
        if (!tile.CanStop)
        {
            return; // Inzwischen von selbst beendet.
        }

        tile.State = PlayState.Stopping;
        tile.StoppingSince = DateTime.UtcNow;
        UpdatePollInterval();

        var processes = await FindProcessesAsync(tile.Game);
        if (processes.Count == 0)
        {
            tile.State = PlayState.Running;
            ShowError($"{tile.Title} lässt sich von hier aus nicht beenden. Schließe es bitte im Spiel selbst.");
        }
        else if (_services.Desktop.CloseWindows(processes) == 0)
        {
            OfferForcedStop(tile, "Das Spiel hat kein Fenster, das sich schließen lässt.");
        }
    }

    /// <summary>Das Spiel läuft trotz Aufforderung noch, vielleicht wegen einer eigenen Rückfrage.</summary>
    private void OfferForcedStop(GameTileViewModel tile, string reason)
    {
        tile.State = PlayState.Running;
        if (OfferForcedStopOnSplash(tile))
        {
            return;
        }

        if (!_isWindowVisible || Dialog is not (null or GameDetailsViewModel))
        {
            ShowError($"{tile.Title} läuft noch. {reason}");
            return;
        }

        OpenDialog(new ConfirmViewModel(
            $"{tile.Title} läuft noch",
            $"{reason} Beim Erzwingen endet es sofort, ohne zu speichern.",
            "Beenden erzwingen",
            async () =>
            {
                CloseDialog();
                if (!_services.Desktop.Terminate(await FindProcessesAsync(tile.Game)))
                {
                    ShowError($"Windows hat das Beenden von {tile.Title} nicht erlaubt. Schließe es bitte im Spiel selbst.");
                }

                await PollAsync();
            }));
    }

    private static Task<IReadOnlyList<int>> FindProcessesAsync(Game game) =>
        Task.Run(() => ProcessSnapshot.Capture().FindProcesses(game));
}
