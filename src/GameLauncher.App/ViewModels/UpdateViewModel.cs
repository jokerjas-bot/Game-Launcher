using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.App.Services;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Dialog zu einer neuen Version: lädt den Installer und startet ihn.</summary>
/// <param name="isPlaying">Während eines Spiels würde der Neustart die Sitzung zerteilen.</param>
public sealed partial class UpdateViewModel(AvailableUpdate update, UpdateService updates, IDesktop desktop, Func<bool> isPlaying) : ObservableObject
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly bool _canInstall = update.Installer is not null && desktop.IsInstalled;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool _isDownloading;

    /// <summary>Anteil des Downloads von 0 bis 1.</summary>
    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _status = update.Installer is not null && desktop.IsInstalled
        ? "Der Launcher lädt das Update, schließt sich kurz und öffnet sich dann in der neuen Version. Deine Daten bleiben erhalten."
        : "Diese Kopie wurde nicht mit dem Installer eingerichtet. Lade die neue Version von GitHub und ersetze damit die alte Datei.";

    public string Heading { get; } = $"Version {update.Version} ist da";

    public string InstallLabel => _canInstall ? "Jetzt aktualisieren" : "Zum Download";

    private bool CanInstall => !IsDownloading;

    /// <summary>Beendet einen laufenden Download, wenn der Dialog geschlossen wird.</summary>
    public void Cancel() => _cancellation.Cancel();

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (!_canInstall)
        {
            OpenReleasePage();
            return;
        }

        if (isPlaying())
        {
            Status = "Gerade läuft ein Spiel. Beende es zuerst und klick dann noch einmal.";
            return;
        }

        IsDownloading = true;
        try
        {
            Status = "Das Update wird geladen …";
            var installer = await updates.DownloadAsync(update, new Progress<double>(share => Progress = share), _cancellation.Token);
            if (isPlaying())
            {
                Status = "Das Update ist geladen, aber inzwischen läuft ein Spiel. Beende es zuerst und klick dann noch einmal.";
                IsDownloading = false;
                return;
            }

            // Der Knopf bleibt gesperrt, bis der Installer diese App beendet.
            Status = "Der Launcher schließt sich und öffnet sich gleich neu.";
            desktop.StartInstaller(installer);
        }
        catch (OperationCanceledException)
        {
            // Der Dialog ist schon geschlossen.
        }
        catch (UpdateException e)
        {
            Log.Error("Update fehlgeschlagen", e);
            Status = e.Message;
            IsDownloading = false;
        }
    }

    [RelayCommand]
    private void OpenReleasePage() => desktop.OpenWebsite(UpdateService.ReleasePage);
}
