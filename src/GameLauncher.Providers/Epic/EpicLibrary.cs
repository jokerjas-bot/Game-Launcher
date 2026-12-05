using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Riot;

namespace GameLauncher.Providers.Epic;

/// <summary>
/// Liest die installierten Epic-Spiele. Unterstützt beide Launcher-Generationen:
/// den neuen Launcher (installations.jsonl im Benutzerprofil) und den alten (*.item-Dateien in ProgramData).
/// </summary>
/// <param name="modernData">Datenordner des neuen Launchers, z. B. %LOCALAPPDATA%\com.epicgames.eglv2.</param>
/// <param name="legacyData">Gemeinsamer Epic-Ordner des alten Launchers, z. B. C:\ProgramData\Epic.</param>
public sealed partial class EpicLibrary(string modernData, string legacyData)
{
    private sealed record Installation(
        string Namespace, string ItemId, string AppName, string Directory, string Executable,
        string? Arguments, string? Title, bool UpdatePending)
    {
        /// <summary>So bezeichnet Epic selbst ein Spiel; zugleich alles, was der Startlink braucht.</summary>
        public string StoreId => $"{Namespace}:{ItemId}:{AppName}";
    }

    private const string ModernIndexFile = "installations.jsonl";

    public static bool UsesModernLauncher(string modernData) => File.Exists(Path.Combine(modernData, ModernIndexFile));

    public IReadOnlyList<Game> ReadGames(CancellationToken cancellationToken = default)
    {
        // Nach dem Umstieg pflegt nur noch der neue Launcher seine Liste; die alte wäre veraltet.
        var installations = UsesModernLauncher(modernData)
            ? ReadModern(Path.Combine(modernData, ModernIndexFile))
            : ReadLegacy();
        var catalog = EpicCatalog.Read(modernData);
        var tags = EpicLibraryCache.Read(modernData);
        var lastPlayed = ReadLastPlayed();

        var games = new List<Game>();
        foreach (var installation in installations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var details = catalog.GetValueOrDefault(installation.ItemId);
            if (details is not { IsAddon: true } && ToGame(installation, details, lastPlayed) is { } game)
            {
                games.Add(tags.GetValueOrDefault(installation.ItemId) is { } fromTags
                    ? game with { Info = game.Info.CompletedBy(fromTags) }
                    : game);
            }
        }

        return games;
    }

    /// <summary>Die Datei ist ein fortlaufendes Journal: Pro Installation gilt jeweils der letzte Eintrag.</summary>
    private static IEnumerable<Installation> ReadModern(string index)
    {
        var current = new Dictionary<string, Installation?>();
        foreach (var line in SharedFile.ReadText(index).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                var entry = document.RootElement;
                if (entry.Text("installationId") is { } id)
                {
                    current[id] = entry.IsTrue("deleted") ? null : ToInstallation(entry);
                }
            }
            catch (JsonException e)
            {
                // Die letzte Zeile kann unvollständig sein, während der Launcher gerade schreibt.
                Log.Info($"Epic: Zeile in installations.jsonl übersprungen: {e.Message}");
            }
        }

        return current.Values.OfType<Installation>();
    }

    /// <summary>Ohne "version" läuft noch der erste Download, das Spiel ist also nicht installiert.</summary>
    private static Installation? ToInstallation(JsonElement entry) =>
        entry.Text("version") is { Length: > 0 }
        && entry.Text("namespace") is { Length: > 0 } catalogNamespace
        && entry.Text("itemId") is { Length: > 0 } itemId
        && entry.Text("artifactId") is { Length: > 0 } appName
        && entry.Text("dir") is { Length: > 0 } directory
        && entry.Text("launchExecutable") is { Length: > 0 } executable
            ? new Installation(catalogNamespace, itemId, appName, directory, executable,
                entry.Text("launchCommand"), null, !entry.IsTrue("complete"))
            : null;

    private IEnumerable<Installation> ReadLegacy()
    {
        var manifests = Path.Combine(legacyData, "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests))
        {
            return [];
        }

        var registered = ReadLegacyAppNames();
        return Directory.EnumerateFiles(manifests, "*.item")
            .Select(ReadLegacyManifest)
            .OfType<Installation>()
            .Where(i => registered is null || registered.Contains(i.AppName))
            .ToList();
    }

    private static Installation? ReadLegacyManifest(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(SharedFile.ReadText(file));
            var item = document.RootElement;
            var mainGame = item.Text("MainGameAppName");
            if (item.Text("AppName") is not { Length: > 0 } appName
                || item.Text("CatalogNamespace") is not { Length: > 0 } catalogNamespace
                || item.Text("CatalogItemId") is not { Length: > 0 } itemId
                || item.Text("InstallLocation") is not { Length: > 0 } directory
                || item.Text("LaunchExecutable") is not { Length: > 0 } executable
                || (!string.IsNullOrEmpty(mainGame) && mainGame != appName)) // Zusatzinhalt eines anderen Spiels
            {
                return null;
            }

            return new Installation(catalogNamespace, itemId, appName, directory, executable,
                item.Text("LaunchCommand"), item.Text("DisplayName")?.Trim(), item.IsTrue("bIsIncompleteInstall"));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"Epic: {Path.GetFileName(file)} übersprungen", e);
            return null;
        }
    }

    /// <summary>Abgleich mit LauncherInstalled.dat. Null bedeutet: nicht verfügbar, also nicht filtern.</summary>
    private HashSet<string>? ReadLegacyAppNames()
    {
        var file = Path.Combine(legacyData, "UnrealEngineLauncher", "LauncherInstalled.dat");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(SharedFile.ReadText(file));
            return document.RootElement.Items("InstallationList").Select(i => i.Text("AppName")).OfType<string>().ToHashSet();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Epic: LauncherInstalled.dat nicht lesbar", e);
            return null;
        }
    }

    private static Game? ToGame(
        Installation installation, EpicCatalogItem? details, IReadOnlyDictionary<string, DateTimeOffset> lastPlayed)
    {
        try
        {
            var directory = Path.GetFullPath(installation.Directory);
            var executable = Path.GetFullPath(Path.Combine(directory, installation.Executable));
            if (!File.Exists(executable))
            {
                return null;
            }

            return new Game
            {
                ProviderId = EpicProvider.ProviderId,
                StoreId = installation.StoreId,
                Title = installation.Title ?? details?.Title ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)),
                InstallDirectory = directory,
                ExecutablePath = executable,
                Kind = installation.Namespace == "ue" ? EntryKind.Software : details?.Kind ?? EntryKind.Game,
                LastPlayed = lastPlayed.TryGetValue(installation.StoreId, out var time) ? time : null,
                UpdatePending = installation.UpdatePending,
                ProcessNames = details?.ProcessNames ?? [],
                InstalledExecutables = GameExecutables.FindNames(directory),
                LocalCovers = details?.LocalCovers ?? [],
                RemoteCovers = details?.RemoteCovers ?? [],
                Info = details?.Info ?? GameInfo.Empty,
                StarterForKey = FindRiotProduct(installation.Arguments),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Error($"Epic: {installation.AppName} übersprungen", e);
            return null;
        }
    }

    /// <summary>Riot-Spiele liegen bei Epic nur als kleiner Starter mit Riot-Startparametern.</summary>
    private static string? FindRiotProduct(string? arguments) =>
        RiotArguments().Match(arguments ?? "") is { Success: true } match
            ? RiotProvider.KeyFor(match.Groups[1].Value, match.Groups[2].Value)
            : null;

    [GeneratedRegex(@"--launch-product=([\w-]+)\s+--launch-patchline=([\w-]+)")]
    private static partial Regex RiotArguments();

    /// <summary>Letzte Spielzeitpunkte aller auf diesem PC genutzten Epic-Konten; der jeweils neueste zählt.</summary>
    private Dictionary<string, DateTimeOffset> ReadLastPlayed()
    {
        var result = new Dictionary<string, DateTimeOffset>();
        var file = Path.Combine(modernData, "last-played.json");
        if (!File.Exists(file))
        {
            return result;
        }

        try
        {
            using var document = JsonDocument.Parse(SharedFile.ReadText(file));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var game in document.RootElement.EnumerateObject()
                         .Where(account => account.Value.ValueKind == JsonValueKind.Object)
                         .SelectMany(account => account.Value.EnumerateObject()))
            {
                if (game.Value.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(game.Value.GetString(), CultureInfo.InvariantCulture, out var time)
                    && (!result.TryGetValue(game.Name, out var known) || known < time))
                {
                    result[game.Name] = time;
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Epic: last-played.json nicht lesbar", e);
        }

        return result;
    }
}
