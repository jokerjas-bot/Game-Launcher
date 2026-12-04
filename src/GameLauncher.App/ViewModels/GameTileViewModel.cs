using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using GameLauncher.App.Imaging;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

public enum PlayState
{
    Idle,
    Launching,
    Running,
}

/// <summary>Eine Kachel der Bibliothek.</summary>
public sealed partial class GameTileViewModel(Game game) : ObservableObject
{
    /// <summary>Darunter wirkt ein Cover auf der Kachel unscharf und wird durch eine größere Fassung ersetzt.</summary>
    private const int SharpCoverWidth = 600;

    private bool _coverRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle), nameof(ShowUpdateBadge))]
    private Game _game = game;

    [ObservableProperty]
    private ImageSource? _cover;

    /// <summary>Symbol der Spiel-EXE, falls es nirgends ein Cover gibt.</summary>
    [ObservableProperty]
    private ImageSource? _icon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(PlayLabel), nameof(CanPlay), nameof(ShowUpdateBadge))]
    private PlayState _state;

    /// <summary>Zeitpunkt des letzten Startbefehls, um einen erfolglosen Start zu erkennen.</summary>
    public DateTime LaunchedAt { get; set; }

    public string Title => Game.Title;

    public bool CanPlay => State == PlayState.Idle;

    public bool ShowUpdateBadge => Game.UpdatePending && State == PlayState.Idle;

    public string PlayLabel => State switch
    {
        PlayState.Launching => "STARTET …",
        PlayState.Running => "LÄUFT",
        _ => "SPIELEN",
    };

    public string Subtitle => State switch
    {
        PlayState.Launching => "Wird gestartet …",
        PlayState.Running => "Läuft gerade",
        _ => Game.LastPlayed is { } time ? RelativeDate.Format(time.LocalDateTime, DateTime.Now) : "Noch nicht gespielt",
    };

    /// <summary>Zeigt sofort das vorhandene Cover und ersetzt es bei Bedarf durch eine schärfere Fassung.</summary>
    public async Task LoadCoverAsync(CoverService covers)
    {
        if (_coverRequested)
        {
            return;
        }

        _coverRequested = true;
        if (await TryShowAsync(covers.FindDownloaded(Game)) is not null)
        {
            return;
        }

        var local = await TryShowAsync(covers.FindLocal(Game));
        if (local is null || local.OriginalWidth < SharpCoverWidth)
        {
            await TryShowAsync(await covers.DownloadAsync(Game));
        }

        if (Cover is null && Game.ExecutablePath is { } executable)
        {
            Icon = await ExecutableIcon.LoadAsync(executable);
        }
    }

    private async Task<LoadedCover?> TryShowAsync(string? path)
    {
        if (path is null || await CoverLoader.LoadAsync(path) is not { } loaded)
        {
            return null;
        }

        Cover = loaded.Image;
        return loaded;
    }
}
