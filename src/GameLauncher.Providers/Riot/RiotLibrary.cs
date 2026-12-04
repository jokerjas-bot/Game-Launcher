using System.Text.Json;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Providers.Riot;

/// <summary>Liest die installierten Riot-Spiele aus den Metadaten des Riot Clients.</summary>
/// <param name="dataFolder">Üblicherweise C:\ProgramData\Riot Games.</param>
public sealed class RiotLibrary(string dataFolder)
{
    private const string SettingsSuffix = ".product_settings.yaml";
    private const string LivePatchline = "live";

    /// <param name="Executable">Datei im Spielordner, die eine echte Installation beweist.</param>
    /// <param name="Processes">Prozesse, die nur laufen, während das Spiel offen ist.</param>
    private sealed record KnownProduct(string Title, string Executable, string[] Processes);

    /// <summary>
    /// Produkte mit bekannten Prozessnamen. Unbekannte (neue) Riot-Spiele werden trotzdem erkannt,
    /// dann mit den im Spielordner gefundenen Programmnamen.
    /// </summary>
    private static readonly Dictionary<string, KnownProduct> KnownProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["valorant"] = new("VALORANT", "VALORANT.exe", ["VALORANT-Win64-Shipping.exe"]),
        ["league_of_legends"] = new("League of Legends", "LeagueClient.exe", ["LeagueClient.exe", "League of Legends.exe"]),
    };

    /// <summary>Titel für Produkte, deren interner Name nicht dem Spielnamen entspricht.</summary>
    private static readonly Dictionary<string, string> OtherTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bacon"] = "Legends of Runeterra",
        ["lion"] = "2XKO",
        ["teamfighttactics"] = "Teamfight Tactics",
    };

    /// <summary>Pfad der RiotClientServices.exe oder null, wenn der Riot Client nicht installiert ist.</summary>
    public string? FindClientExe()
    {
        var file = Path.Combine(dataFolder, "RiotClientInstalls.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(SharedFile.ReadText(file));
            var root = document.RootElement;
            var associated = root.Property("associated_client") is { ValueKind: JsonValueKind.Object } clients
                ? clients.EnumerateObject().Select(c => c.Value.ValueKind == JsonValueKind.String ? c.Value.GetString() : null)
                : [];
            return new[] { root.Text("rc_live"), root.Text("rc_default") }
                .Concat(associated)
                .OfType<string>()
                .Where(path => path.Length > 0)
                .Select(Path.GetFullPath)
                .FirstOrDefault(File.Exists);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Error("Riot: RiotClientInstalls.json nicht lesbar", e);
            return null;
        }
    }

    public IReadOnlyList<Game> ReadGames(CancellationToken cancellationToken = default)
    {
        var metadata = Path.Combine(dataFolder, "Metadata");
        if (!Directory.Exists(metadata))
        {
            return [];
        }

        var games = new List<Game>();
        foreach (var folder in Directory.EnumerateDirectories(metadata))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadProduct(folder) is { } game)
            {
                games.Add(game);
            }
        }

        return games;
    }

    /// <summary>
    /// Metadaten bleiben nach einer Deinstallation liegen. Als installiert gilt ein Spiel deshalb nur,
    /// wenn im eingetragenen Ordner auch seine Programmdatei existiert.
    /// </summary>
    private static Game? ReadProduct(string folder)
    {
        try
        {
            // Ordnername: <Produkt>.<Patchline>, z. B. "valorant.live".
            var storeId = Path.GetFileName(folder);
            var settings = Path.Combine(folder, storeId + SettingsSuffix);
            if (storeId.Split('.') is not [{ Length: > 0 } product, { Length: > 0 } patchline] || !File.Exists(settings))
            {
                return null;
            }

            var values = ReadTopLevelValues(settings);
            if (!values.TryGetValue("product_install_full_path", out var path) || path.Length == 0)
            {
                return null;
            }

            var directory = Path.GetFullPath(path);
            if (!Directory.Exists(directory))
            {
                return null;
            }

            var known = KnownProducts.GetValueOrDefault(product);
            var executable = known is not null
                ? Path.Combine(directory, known.Executable)
                : Directory.EnumerateFiles(directory, "*.exe").FirstOrDefault();
            var processes = known?.Processes ?? GameExecutables.FindNames(directory);
            if (known is not null ? !File.Exists(executable) : processes.Count == 0)
            {
                return null;
            }

            var title = known?.Title ?? OtherTitles.GetValueOrDefault(product) ?? TitleFromShortcut(values) ?? product;
            return new Game
            {
                ProviderId = RiotProvider.ProviderId,
                StoreId = storeId,
                Title = patchline == LivePatchline ? title : $"{title} ({patchline.ToUpperInvariant()})",
                InstallDirectory = directory,
                ExecutablePath = executable,

                // Bewusst nur Namen: Für die Statusanzeige wird kein Riot-Prozess geöffnet (Vanguard).
                ProcessNames = processes,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Error($"Riot: {Path.GetFileName(folder)} übersprungen", e);
            return null;
        }
    }

    private static string? TitleFromShortcut(Dictionary<string, string> values) =>
        values.TryGetValue("shortcut_name", out var name) && Path.GetFileNameWithoutExtension(name) is { Length: > 0 } title ? title : null;

    /// <summary>Für die wenigen benötigten Angaben genügen die nicht eingerückten "Schlüssel: Wert"-Zeilen.</summary>
    private static Dictionary<string, string> ReadTopLevelValues(string yamlFile)
    {
        var values = new Dictionary<string, string>();
        foreach (var line in SharedFile.ReadText(yamlFile).Split('\n'))
        {
            var separator = line.IndexOf(':');
            if (separator > 0 && !char.IsWhiteSpace(line[0]) && line[0] is not ('-' or '#'))
            {
                values[line[..separator]] = line[(separator + 1)..].Trim().Trim('"', '\'').Replace(@"\\", @"\");
            }
        }

        return values;
    }
}
