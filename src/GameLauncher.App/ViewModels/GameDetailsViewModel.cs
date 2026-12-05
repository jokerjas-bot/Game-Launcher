using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using GameLauncher.App.Imaging;
using GameLauncher.Core.Data;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Eine Angabe mit Beschriftung, z. B. "Größe" und "4,5 GB".</summary>
public sealed record Fact(string Label, string Value);

/// <summary>Große Ansicht eines Spiels.</summary>
public sealed partial class GameDetailsViewModel : ObservableObject
{
    private const int CoverWidth = 240;
    private const int BackgroundWidth = 1600;
    private const int ShownSessions = 4;

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly LauncherServices _services;
    private long? _installSize;

    [ObservableProperty]
    private ImageSource? _cover;

    /// <summary>Szenenbild des Spiels; gibt es keines, das weichgezeichnete Cover.</summary>
    [ObservableProperty]
    private ImageSource? _background;

    /// <summary>Weichgezeichnetes Bild, das dem ganzen Fenster die Farbstimmung des Spiels gibt.</summary>
    [ObservableProperty]
    private ImageSource? _backdrop;

    /// <summary>Farbe des Startknopfs. Null, wenn die Bilder keine eigene Farbe haben.</summary>
    [ObservableProperty]
    private Brush? _accent;

    /// <summary>Persönliche Zahlen: Spielzeit, zuletzt gespielt, letzte Wochen.</summary>
    [ObservableProperty]
    private IReadOnlyList<Fact> _statistics = [];

    /// <summary>Angaben zum Spiel selbst.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Highlights))]
    private IReadOnlyList<Fact> _facts = [];

    [ObservableProperty]
    private IReadOnlyList<Fact> _sessions = [];

    public GameDetailsViewModel(GameTileViewModel tile, LauncherServices services)
    {
        Tile = tile;
        _services = services;
        _cover = tile.Cover;
        _installSize = tile.Game.Info.InstallSize;
        UpdateNumbers();
        UpdateFacts();

        // Schwach verknüpft, damit die Kachel diese Ansicht nach dem Schließen nicht festhält.
        PropertyChangedEventManager.AddHandler(tile, OnTileChanged, "");
    }

    public GameTileViewModel Tile { get; }

    /// <summary>Zum Beispiel "Iron Gate AB · 2026".</summary>
    public string Subtitle => string.Join(" · ", new[]
    {
        Tile.Game.Info.Developer,
        Tile.Game.Info.ReleaseDate?.LocalDateTime.Year.ToString(German),
    }.OfType<string>());

    public string? Description => Tile.Game.Info.Description;

    /// <summary>Die wichtigsten Angaben für die Detailansicht des Konsolenmodus.</summary>
    public IReadOnlyList<Fact> Highlights => Facts.Where(f => f.Label is "Genre" or "Modus" or "Bewertung").ToList();

    public Task LoadAsync() => Task.WhenAll(LoadCoverAsync(), LoadArtAsync(), MeasureSizeAsync());

    private async Task LoadCoverAsync()
    {
        Cover = FindCover() is { } path && await CoverLoader.LoadAsync(path, CoverWidth) is { } loaded ? loaded.Image : Tile.Cover;
    }

    private string? FindCover()
    {
        var covers = _services.Covers;
        return covers.FindCustom(Tile.UserState.CustomCover) ?? covers.FindDownloaded(Tile.Game) ?? covers.FindLocal(Tile.Game);
    }

    /// <summary>Lädt nur Hintergrund und Farben, also alles, was der Startbereich über den Kacheln braucht.</summary>
    public async Task LoadArtAsync()
    {
        var scene = await _services.Covers.GetBackgroundAsync(Tile.Game);
        var cover = FindCover();
        if ((scene ?? cover) is not { } path)
        {
            return;
        }

        var ambience = await Ambience.LoadAsync(path);
        var accent = ambience?.Accent;
        if (accent is null && cover is not null && cover != path)
        {
            accent = (await Ambience.LoadAsync(cover))?.Accent; // Viele Szenenbilder sind fast schwarz, das Cover ist es selten.
        }

        var image = scene is null ? null : (await CoverLoader.LoadAsync(scene, BackgroundWidth))?.Image;
        Backdrop = ambience?.Backdrop;
        Accent = accent is { } color ? CreateBrush(color) : null;
        Background = image ?? Backdrop;
    }

    private static SolidColorBrush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Nennt der Store keine Größe, wird der Spielordner im Hintergrund zusammengezählt.</summary>
    private async Task MeasureSizeAsync()
    {
        if (_installSize is not null || Tile.IsManual)
        {
            return; // Bei eigenen Spielen kann die EXE in einem Sammelordner liegen, die Summe wäre irreführend.
        }

        try
        {
            _installSize = await Task.Run(() => FolderSize.Measure(Tile.Game.InstallDirectory));
            UpdateFacts();
        }
        catch (IOException e)
        {
            _installSize = 0;
            UpdateFacts();
            Log.Info($"Größe von {Tile.Title} nicht messbar: {e.Message}");
        }
    }

    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GameTileViewModel.Playtime) or nameof(GameTileViewModel.State):
                UpdateNumbers();
                break;
            case nameof(GameTileViewModel.HasCustomCover):
                _ = LoadCoverAsync();
                break;
            case nameof(GameTileViewModel.Cover) when Background is null && Tile.Cover is not null:
                _ = LoadArtAsync(); // Beim ersten Start trifft das Cover oft erst nach der Ansicht ein.
                break;
            case nameof(GameTileViewModel.ControllerText):
                UpdateFacts();
                break;
            case nameof(GameTileViewModel.Game):
                _installSize = Tile.Game.Info.InstallSize ?? _installSize;
                UpdateNumbers();
                UpdateFacts();
                break;
        }
    }

    private void UpdateNumbers()
    {
        var now = DateTime.Now;
        var sessions = _services.Database.LoadSessions(Tile.Game.Key);
        var recent = TimeSpan.FromSeconds(sessions.Where(s => s.EndedAt > now.AddDays(-14)).Sum(s => s.Duration.TotalSeconds));
        Statistics =
        [
            new("Spielzeit", Tile.TotalPlaytime is { } total ? PlayedText.Duration(total) : Tile.LastPlayed is null ? "Noch keine" : "Nicht erfasst"),
            new("Zuletzt gespielt", Tile.LastPlayed is { } played ? PlayedText.Date(played.LocalDateTime, now) : "Noch nie"),
            new("Letzte 14 Tage", recent > TimeSpan.Zero ? PlayedText.Duration(recent) : "–"),
        ];
        Sessions = sessions.Take(ShownSessions).Select(s => ToFact(s, now)).ToList();
    }

    private static Fact ToFact(PlaySession session, DateTime now)
    {
        var start = session.StartedAt.LocalDateTime;
        return new Fact(
            $"{PlayedText.Date(start, now)}, {start:HH:mm} – {session.EndedAt.LocalDateTime:HH:mm}", PlayedText.Duration(session.Duration));
    }

    private void UpdateFacts()
    {
        var info = Tile.Game.Info;
        var facts = new List<Fact>();
        Add("Genre", string.Join(", ", info.Genres));
        Add("Modus", string.Join(", ", info.Modes));
        Add("Controller", Tile.ControllerText);
        Add("Bewertung", string.Join(" · ", new[]
        {
            info.ReviewPercent is { } percent ? $"{percent} % positiv" : null,
            info.Metascore is { } score ? $"Metascore {score}" : null,
        }.OfType<string>()));
        Add("Erschienen", info.ReleaseDate?.LocalDateTime.ToString("d. MMMM yyyy", German));
        Add("Publisher", info.Publisher == info.Developer ? null : info.Publisher);

        // Der Platzhalter verhindert, dass die Ansicht beim Eintreffen der Größe um eine Zeile wächst.
        Add("Größe", _installSize switch
        {
            > 0 and var size => FormatSize(size),
            null when !Tile.IsManual => "Wird ermittelt …",
            _ => null,
        });
        Add("Installiert über", Tile.IsManual ? null : Tile.StoreName);
        Add("Ordner", Tile.Game.InstallDirectory);
        Facts = facts;

        void Add(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                facts.Add(new Fact(label, value));
            }
        }
    }

    /// <summary>Wie im Windows-Explorer mit 1024er-Schritten.</summary>
    public static string FormatSize(long bytes) => bytes >= 1L << 30
        ? $"{(bytes / (double)(1L << 30)).ToString("N1", German)} GB"
        : $"{Math.Max(1, bytes >> 20).ToString("N0", German)} MB";
}
