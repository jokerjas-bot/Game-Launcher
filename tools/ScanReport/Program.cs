// Gibt die gefundenen Spiele als Text aus. Nur zum Prüfen der Erkennung, gehört nicht zum Release.
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Epic;
using GameLauncher.Providers.Riot;
using GameLauncher.Providers.Steam;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var library = new LibraryService([new SteamProvider(), new EpicProvider(), new RiotProvider()]);
var result = await library.ScanAsync();

foreach (var group in result.Games.GroupBy(g => g.Kind).OrderBy(g => g.Key))
{
    Console.WriteLine($"== {(group.Key == EntryKind.Game ? "Spiele" : "Programme (ausgeblendet)")}: {group.Count()}");
    foreach (var game in group)
    {
        Console.WriteLine($"{game.ProviderId,-6} {game.Title,-42} Cover lokal={game.LocalCovers.Count} online={game.RemoteCovers.Count} "
                          + $"Update={(game.UpdatePending ? "ja" : "nein"),-4} zuletzt={game.LastPlayed?.LocalDateTime:dd.MM.yyyy}");
        var info = game.Info;
        Console.WriteLine($"       {info.Developer} | {info.ReleaseDate:dd.MM.yyyy} | {string.Join(", ", info.Genres)} | {string.Join(", ", info.Modes)} | "
                          + $"Controller={info.ControllerSupport} | {info.ReviewPercent}% | Meta={info.Metascore} | {info.InstallSize / 1e9:0.0} GB | "
                          + $"{info.StorePlaytime?.TotalHours:0.0} Std. | Hintergrund {info.LocalBackgrounds.Count}/{info.RemoteBackgrounds.Count} | {info.Description}");
    }
}

foreach (var store in result.FailedStores)
{
    Console.WriteLine($"FEHLER bei {store}, Details in {AppPaths.LogFile}");
}
