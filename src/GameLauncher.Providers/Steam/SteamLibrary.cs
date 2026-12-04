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

    private sealed record Manifest(uint AppId, string Name, string Directory, bool UpdatePending, DateTimeOffset? LastPlayed);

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
        return manifests.Values.Select(m => ToGame(m, details.GetValueOrDefault(m.AppId))).ToList();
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
                var folders = VdfText.Parse(ReadShared(index))["libraryfolders"];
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
            var state = VdfText.Parse(ReadShared(file))["AppState"];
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
                lastPlayed > 0 ? DateTimeOffset.FromUnixTimeSeconds(lastPlayed) : null);
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Error($"Steam: {Path.GetFileName(file)} übersprungen", e);
            return null;
        }
    }

    private IReadOnlyDictionary<uint, SteamAppDetails> ReadAppInfo(IReadOnlySet<uint> appIds)
    {
        try
        {
            using var stream = OpenShared(Path.Combine(steamPath, "appcache", "appinfo.vdf"));
            return SteamAppInfo.Read(stream, appIds);
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Error("Steam: appinfo.vdf nicht lesbar, Zusatzangaben fehlen", e);
            return new Dictionary<uint, SteamAppDetails>();
        }
    }

    private Game ToGame(Manifest manifest, SteamAppDetails? details)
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
            LocalCovers = FindLocalCovers(manifest.AppId),
            RemoteCovers = remote.ToList(),
        };
    }

    /// <summary>Im Zweifel als Spiel behandeln: lieber ein Programm zu viel zeigen als ein Spiel zu wenig.</summary>
    private static EntryKind KindOf(string? type) => type?.ToLowerInvariant() switch
    {
        "tool" or "application" or "config" or "music" or "video" => EntryKind.Software,
        _ => EntryKind.Game,
    };

    /// <summary>Steam legt Cover je nach Alter direkt im App-Ordner oder in einem Unterordner mit Hash-Namen ab.</summary>
    private IReadOnlyList<string> FindLocalCovers(uint appId)
    {
        var folder = Path.Combine(steamPath, "appcache", "librarycache", appId.ToString());
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return new[] { "library_600x900.jpg", "library_capsule.jpg" }
            .SelectMany(name => Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories))
            .ToList();
    }

    /// <summary>Steam schreibt parallel in diese Dateien, deshalb ohne exklusive Sperre öffnen.</summary>
    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string ReadShared(string path)
    {
        using var reader = new StreamReader(OpenShared(path));
        return reader.ReadToEnd();
    }
}
