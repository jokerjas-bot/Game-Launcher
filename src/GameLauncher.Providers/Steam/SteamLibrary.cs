using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Providers.Steam;

/// <summary>Liest die installierten Spiele aus den lokalen Dateien einer Steam-Installation.</summary>
public sealed class SteamLibrary(string steamPath)
{
    private const string CdnBase = "https://shared.steamstatic.com/store_item_assets/steam/apps";

    /// <summary>Gemeinsame Laufzeitdateien, kein startbares Programm.</summary>
    private const uint RedistributablesAppId = 228980;

    private const long StateUpdateRequired = 2;
    private const long StateFullyInstalled = 4;

    private sealed record Manifest(uint AppId, string Name, string Directory, bool UpdatePending, DateTimeOffset? LastPlayed, long Size);

    public IReadOnlyList<Game> ReadGames(CancellationToken cancellationToken = default)
    {
        var manifests = new Dictionary<uint, Manifest>();
        foreach (var steamApps in FindSteamAppsFolders())
        {
            foreach (var file in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadManifest(file, steamApps) is { } manifest)
                {
                    manifests.TryAdd(manifest.AppId, manifest);
                }
            }
        }

        var details = ReadAppInfo(manifests.Keys.ToHashSet());
        var playtimes = ReadPlaytimes();
        return manifests.Values
            .Select(m => ToGame(m, details.GetValueOrDefault(m.AppId), playtimes.TryGetValue(m.AppId, out var time) ? time : null))
            .ToList();
    }

    /// <summary>Alle steamapps-Ordner: der Hauptordner und die in libraryfolders.vdf eingetragenen.</summary>
    private IEnumerable<string> FindSteamAppsFolders()
    {
        var libraries = new List<string> { steamPath };
        var index = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(index))
        {
            try
            {
                var folders = VdfText.Parse(SharedFile.ReadText(index))["libraryfolders"];
                // Ältere Steam-Versionen schreiben den Pfad direkt als Wert statt in einen Block.
                libraries.AddRange(folders?.Children
                    .Select(c => c.Value.GetString("path") ?? (int.TryParse(c.Key, out _) ? c.Value.Value : null))
                    .OfType<string>() ?? []);
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                Log.Error("Steam: libraryfolders.vdf nicht lesbar, nur der Hauptordner wird durchsucht", e);
            }
        }

        return libraries
            .Select(path => Path.GetFullPath(Path.Combine(path, "steamapps")))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists);
    }

    private static Manifest? ReadManifest(string file, string steamApps)
    {
        try
        {
            var state = VdfText.Parse(SharedFile.ReadText(file))["AppState"];
            var name = state?.GetString("name")?.Trim();
            var installDir = state?.GetString("installdir");
            if (state is null || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(installDir)
                || !uint.TryParse(state.GetString("appid"), out var appId) || appId == RedistributablesAppId)
            {
                return null;
            }

            var flags = state.GetLong("StateFlags");
            var directory = Path.Combine(steamApps, "common", installDir);
            if ((flags & StateFullyInstalled) == 0 || !Directory.Exists(directory))
            {
                return null;
            }

            var lastPlayed = state.GetLong("LastPlayed");
            return new Manifest(appId, name, directory, (flags & StateUpdateRequired) != 0,
                lastPlayed > 0 ? DateTimeOffset.FromUnixTimeSeconds(lastPlayed) : null,
                state.GetLong("SizeOnDisk"));
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Error($"Steam: {Path.GetFileName(file)} übersprungen", e);
            return null;
        }
    }

    /// <summary>Neuere Steam-Versionen verteilen die Angaben auf viele Teildateien in einem Ordner statt auf eine Datei.</summary>
    private IReadOnlyDictionary<uint, SteamAppDetails> ReadAppInfo(IReadOnlySet<uint> appIds)
    {
        var cache = Path.Combine(steamPath, "appcache");
        var result = new Dictionary<uint, SteamAppDetails>();
        try
        {
            var shards = Path.Combine(cache, "appinfo");
            var files = Directory.Exists(shards) ? Directory.GetFiles(shards, "appinfo_*.vdf") : [];
            foreach (var file in files.Length > 0 ? files : [Path.Combine(cache, "appinfo.vdf")])
            {
                AddAppInfo(file, appIds, result);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Steam: Ordner appinfo nicht lesbar, Zusatzangaben fehlen", e);
        }

        return result;
    }

    /// <summary>Eine kaputte Teildatei kostet nur die Angaben zu den Spielen darin.</summary>
    private static void AddAppInfo(string file, IReadOnlySet<uint> appIds, Dictionary<uint, SteamAppDetails> result)
    {
        try
        {
            using var stream = SharedFile.Open(file);
            foreach (var (appId, details) in SteamAppInfo.Read(stream, appIds))
            {
                result[appId] = details;
            }
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Error($"Steam: {Path.GetFileName(file)} nicht lesbar, Zusatzangaben fehlen", e);
        }
    }

    /// <summary>Gesamte Spielzeiten des zuletzt genutzten Steam-Kontos aus dessen lokaler Einstellungsdatei.</summary>
    private Dictionary<uint, TimeSpan> ReadPlaytimes()
    {
        var result = new Dictionary<uint, TimeSpan>();
        try
        {
            var userData = new DirectoryInfo(Path.Combine(steamPath, "userdata"));
            var file = !userData.Exists ? null : userData.EnumerateDirectories()
                .Select(user => new FileInfo(Path.Combine(user.FullName, "config", "localconfig.vdf")))
                .Where(f => f.Exists)
                .MaxBy(f => f.LastWriteTimeUtc);
            if (file is null)
            {
                return result;
            }

            var apps = VdfText.Parse(SharedFile.ReadText(file.FullName))["UserLocalConfigStore"]?["Software"]?["Valve"]?["Steam"]?["apps"];
            foreach (var app in apps?.Children ?? [])
            {
                if (uint.TryParse(app.Key, out var appId) && app.Value.GetLong("Playtime") is > 0 and < int.MaxValue and var minutes)
                {
                    result[appId] = TimeSpan.FromMinutes(minutes);
                }
            }
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Steam: Spielzeiten nicht lesbar", e);
        }

        return result;
    }

    private Game ToGame(Manifest manifest, SteamAppDetails? details, TimeSpan? playtime)
    {
        var remote = (details?.CoverPaths ?? [])
            .Append("library_600x900_2x.jpg")
            .Append("library_600x900.jpg")
            .Distinct()
            .Select(path => new Uri($"{CdnBase}/{manifest.AppId}/{path}"));

        return new Game
        {
            ProviderId = SteamProvider.ProviderId,
            StoreId = manifest.AppId.ToString(),
            Title = manifest.Name,
            InstallDirectory = manifest.Directory,
            Kind = KindOf(details?.Type),
            LastPlayed = manifest.LastPlayed,
            UpdatePending = manifest.UpdatePending,
            LocalCovers = FindLocalImages(manifest.AppId, "library_600x900.jpg", "library_capsule.jpg"),
            RemoteCovers = remote.ToList(),
            Info = (details?.Info ?? GameInfo.Empty) with
            {
                InstallSize = manifest.Size > 0 ? manifest.Size : null,
                StorePlaytime = playtime,
                LocalBackgrounds = FindLocalImages(manifest.AppId, "library_hero.jpg"),
                RemoteBackgrounds = [new Uri($"{CdnBase}/{manifest.AppId}/{details?.BackgroundPath ?? "library_hero.jpg"}")],
            },
        };
    }

    /// <summary>Im Zweifel als Spiel behandeln: lieber ein Programm zu viel zeigen als ein Spiel zu wenig.</summary>
    private static EntryKind KindOf(string? type) => type?.ToLowerInvariant() switch
    {
        "tool" or "application" or "config" or "music" or "video" => EntryKind.Software,
        _ => EntryKind.Game,
    };

    /// <summary>Steam legt Bilder je nach Alter direkt im App-Ordner oder in einem Unterordner mit Hash-Namen ab.</summary>
    private IReadOnlyList<string> FindLocalImages(uint appId, params string[] fileNames)
    {
        var folder = Path.Combine(steamPath, "appcache", "librarycache", appId.ToString());
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return fileNames
            .SelectMany(name => Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories))
            .ToList();
    }
}
