using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Suche nach neuen Versionen des Launchers.</summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromDays(1);

    /// <summary>Öfter als geprüft wird, damit ein Fehlversuch ohne Internet nicht einen ganzen Tag kostet.</summary>
    private readonly DispatcherTimer _updateTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(1) };

    private DateTime _lastUpdateCheck;

    /// <summary>Neuere Version oder null. Blendet den Hinweis in der Kopfzeile ein.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    private AvailableUpdate? _update;

    public bool HasUpdate => Update is not null;

    private void StartUpdateChecks()
    {
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesInBackgroundAsync();
        _updateTimer.Start();
        _ = CheckForUpdatesInBackgroundAsync();
    }

    public async Task CheckForUpdatesInBackgroundAsync()
    {
        if (!_services.Settings.CheckForUpdates || DateTime.UtcNow - _lastUpdateCheck < UpdateCheckInterval)
        {
            return;
        }

        try
        {
            await FindUpdateAsync();
        }
        catch (UpdateException e)
        {
            Log.Info($"Suche nach Updates fehlgeschlagen: {e.InnerException?.Message}");
        }
    }

    /// <summary>Ausdrückliche Suche aus den Einstellungen. Liefert eine Meldung, wenn es nichts Neues gibt.</summary>
    public async Task<string> CheckForUpdatesNowAsync()
    {
        try
        {
            await FindUpdateAsync();
        }
        catch (UpdateException e)
        {
            return e.Message;
        }

        if (Update is null)
        {
            return "Du hast die neueste Version.";
        }

        ShowUpdate();
        return $"Version {Update.Version} ist da.";
    }

    private async Task FindUpdateAsync()
    {
        Update = await _services.Updates.FindAsync();
        _lastUpdateCheck = DateTime.UtcNow;
        if (Update is null)
        {
            _services.Updates.DeleteDownloads();
        }
    }

    [RelayCommand]
    private void ShowUpdate()
    {
        if (Update is not null)
        {
            OpenDialog(new UpdateViewModel(
                Update, _services.Updates, _services.Desktop, () => _tiles.Any(t => !t.IsHidden && t.State != PlayState.Idle)));
        }
    }

    partial void OnDialogChanged(object? oldValue, object? newValue) => (oldValue as UpdateViewModel)?.Cancel();
}
