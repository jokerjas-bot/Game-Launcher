using System.Text.Json;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Providers.Epic;

/// <summary>
/// Liest die Store-Tags aus cache\prod\account\*\library-cache.json des neuen Epic Launchers, darunter
/// "Controller Support", Genres und Spielmodi. Das Format ist nicht dokumentiert; fehlt die Datei,
/// bleiben diese Angaben einfach leer.
/// </summary>
internal static class EpicLibraryCache
{
    /// <summary>Tag "Controller Support" bzw. "Für Controller" im Epic Store.</summary>
    public const string ControllerTag = "9549";

    /// <summary>Tags, die einen Spielmodus beschreiben, in der Reihenfolge der Anzeige.</summary>
    private static readonly string[] ModeTags = ["1370", "1203", "1264", "29088", "1183", "1299"];

    /// <summary>Angaben je Katalog-ID (itemId) eines Spiels.</summary>
    public static IReadOnlyDictionary<string, GameInfo> Read(string dataFolder)
    {
        var result = new Dictionary<string, GameInfo>(StringComparer.OrdinalIgnoreCase);
        var cache = Path.Combine(dataFolder, "cache", "prod");
        var accounts = Path.Combine(cache, "account");
        if (!Directory.Exists(accounts))
        {
            return result;
        }

        var germanNames = ReadGermanTagNames(Path.Combine(cache, "store-tags-cache.json"));
        foreach (var file in Directory.EnumerateFiles(accounts, "library-cache.json", SearchOption.AllDirectories))
        {
            try
            {
                using var stream = SharedFile.Open(file);
                using var document = JsonDocument.Parse(stream);
                foreach (var item in document.RootElement.Items("items"))
                {
                    if (item.Property("appId")?.Text("itemId") is { Length: > 0 } itemId)
                    {
                        result[itemId] = ToInfo(item, germanNames);
                    }
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                Log.Error("Epic: Bibliotheks-Cache nicht lesbar, Controller-Angaben können fehlen", e);
            }
        }

        return result;
    }

    private static GameInfo ToInfo(JsonElement item, IReadOnlyDictionary<string, string> germanNames)
    {
        var tags = item.Items("tags")
            .Select(t => (Id: IdOf(t), Group: t.Text("groupName"), Name: t.Text("name")))
            .Where(t => t.Id is not null)
            .ToList();
        string NameOf((string? Id, string? Group, string? Name) tag) => germanNames.GetValueOrDefault(tag.Id!) ?? tag.Name ?? tag.Id!;

        return new GameInfo
        {
            ControllerSupport = tags.Any(t => t.Id == ControllerTag) ? ControllerSupport.Full : null,
            Genres = tags.Where(t => t.Group == "genre").Select(NameOf).Distinct().ToList(),
            Modes = tags.Where(t => ModeTags.Contains(t.Id)).OrderBy(t => Array.IndexOf(ModeTags, t.Id)).Select(NameOf).Distinct().ToList(),
        };
    }

    /// <summary>Die Tags im Bibliotheks-Cache sind englisch; die deutsche Fassung steht, falls vorhanden, im Tag-Cache.</summary>
    private static Dictionary<string, string> ReadGermanTagNames(string file)
    {
        var names = new Dictionary<string, string>();
        if (!File.Exists(file))
        {
            return names;
        }

        try
        {
            using var stream = SharedFile.Open(file);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.Property("entries") is not { ValueKind: JsonValueKind.Object } entries)
            {
                return names;
            }

            foreach (var group in entries.EnumerateObject().Where(g => g.Name.EndsWith(":de", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var tag in group.Value.Items("tags"))
                {
                    if (IdOf(tag) is { } id && tag.Text("name") is { Length: > 0 } name)
                    {
                        names[id] = name;
                    }
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Info($"Epic: Tag-Namen nicht lesbar, es bleiben die englischen: {e.Message}");
        }

        return names;
    }

    /// <summary>Die Nummer steht meist als Text in der Datei, vereinzelt als Zahl.</summary>
    private static string? IdOf(JsonElement tag) => tag.Property("id") switch
    {
        { ValueKind: JsonValueKind.String } id => id.GetString(),
        { ValueKind: JsonValueKind.Number } id => id.GetRawText(),
        _ => null,
    };
}
