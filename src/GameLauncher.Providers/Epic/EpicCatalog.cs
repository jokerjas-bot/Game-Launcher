using System.Text.Json;
using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Providers.Epic;

/// <summary>Angaben zu einem Spiel aus dem lokalen Katalog-Cache des Epic Launchers.</summary>
internal sealed record EpicCatalogItem(
    string? Title,
    EntryKind Kind,
    bool IsAddon,
    IReadOnlyList<string> ProcessNames,
    IReadOnlyList<string> LocalCovers,
    IReadOnlyList<Uri> RemoteCovers,
    GameInfo Info);

/// <summary>
/// Liest cache\prod\catalog-cache.json des neuen Epic Launchers. Das Format ist nicht dokumentiert;
/// fehlt die Datei oder ein Eintrag, funktioniert die Erkennung mit weniger Angaben weiter.
/// </summary>
internal static class EpicCatalog
{
    /// <summary>Hochformat-Bilder in der Reihenfolge ihrer Eignung.</summary>
    private static readonly string[] CoverTypes = ["DieselGameBoxTall", "OfferImageTall"];

    private static readonly string[] BackgroundTypes = ["DieselGameBox", "OfferImageWide"];

    public static IReadOnlyDictionary<string, EpicCatalogItem> Read(string dataFolder)
    {
        var result = new Dictionary<string, EpicCatalogItem>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(dataFolder, "cache", "prod", "catalog-cache.json");
        if (!File.Exists(file))
        {
            return result;
        }

        try
        {
            using var stream = SharedFile.Open(file);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.Property("items") is not { ValueKind: JsonValueKind.Object } items)
            {
                return result;
            }

            foreach (var entry in items.EnumerateObject())
            {
                if (entry.Value.Property("item") is { ValueKind: JsonValueKind.Object } item)
                {
                    result[entry.Name] = ToItem(item, Path.Combine(dataFolder, "images"));
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Epic: Katalog-Cache nicht lesbar, Titel und Cover können fehlen", e);
        }

        return result;
    }

    private static EpicCatalogItem ToItem(JsonElement item, string imageFolder)
    {
        var categories = item.Items("categories").Select(c => c.Text("path")).OfType<string>().ToList();
        var (localCovers, remoteCovers) = FindImages(item, imageFolder, CoverTypes);
        var (localBackgrounds, remoteBackgrounds) = FindImages(item, imageFolder, BackgroundTypes);
        var title = item.Text("title")?.Trim();
        var description = item.Text("description")?.Trim();

        return new EpicCatalogItem(
            title,
            categories.Count > 0 && !categories.Contains("games") ? EntryKind.Software : EntryKind.Game,
            item.Property("mainGameItem") is { ValueKind: JsonValueKind.Object } || categories.Contains("addons"),
            ReadProcessNames(item),
            localCovers,
            remoteCovers,
            new GameInfo
            {
                Developer = item.Text("developer")?.Trim() is { Length: > 0 } developer ? developer : null,
                Description = string.IsNullOrEmpty(description) || description == title ? null : description, // oft nur der Titel
                LocalBackgrounds = localBackgrounds,
                RemoteBackgrounds = remoteBackgrounds,
            });
    }

    private static (List<string> Local, List<Uri> Remote) FindImages(JsonElement item, string imageFolder, string[] types)
    {
        var images = item.Items("keyImages")
            .Where(image => types.Contains(image.Text("type")))
            .OrderBy(image => Array.IndexOf(types, image.Text("type")))
            .ToList();
        return (
            images.Select(image => FindLocalImage(imageFolder, image.Text("md5"))).OfType<string>().ToList(),
            images.Select(image => Uri.TryCreate(image.Text("url"), UriKind.Absolute, out var uri) ? uri : null).OfType<Uri>().ToList());
    }

    private static List<string> ReadProcessNames(JsonElement item) =>
        (item.Property("customAttributes")?.Property("ProcessNames")?.Text("value") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToList();

    /// <summary>Der Launcher benennt gespeicherte Bilder nach der MD5-Summe aus dem Katalog.</summary>
    private static string? FindLocalImage(string folder, string? md5)
    {
        if (md5 is null || md5.Length != 32 || !md5.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        var path = Path.Combine(folder, $"{md5}.jpg");
        return File.Exists(path) ? path : null;
    }
}
