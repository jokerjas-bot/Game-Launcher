using System.Text;
using GameLauncher.Core.Models;

namespace GameLauncher.Providers.Steam;

/// <summary>Zusatzangaben aus Steams lokalem App-Cache.</summary>
/// <param name="Type">Art laut Steam, z. B. "game", "tool" oder "application".</param>
/// <param name="CoverPaths">Relative CDN-Pfade der Hochformat-Cover, höchste Auflösung zuerst.</param>
/// <param name="BackgroundPath">Relativer CDN-Pfad des breiten Hintergrundbilds.</param>
/// <param name="Info">Angaben für die große Spielansicht.</param>
public sealed record SteamAppDetails(string? Type, IReadOnlyList<string> CoverPaths, string? BackgroundPath, GameInfo Info);

/// <summary>
/// Liest steam\appcache\appinfo.vdf (Binärformat, Versionen 28 und 29) und deren Nachfolger, die 256 Teildateien
/// in steam\appcache\appinfo (Version 30, seit Dezember 2026). Das Format ist nicht dokumentiert; Aufrufer müssen
/// deshalb auch ohne diese Angaben zurechtkommen.
/// </summary>
public static class SteamAppInfo
{
    private const uint MagicV28 = 0x07564428;
    private const uint MagicV29 = 0x07564429;
    private const uint MagicV30 = 0x0756442A;

    /// <summary>infoState, lastUpdated, Token, SHA1, changeNumber und SHA1 der Binärdaten.</summary>
    private const int EntryHeaderSize = 4 + 4 + 8 + 20 + 4 + 20;

    /// <summary>In Version 30 steht vor den Daten eines Eintrags nur noch deren SHA1.</summary>
    private const int ShardDataHashSize = 20;

    /// <summary>AppId, Position und Länge am Anfang jedes Verzeichniseintrags; der Rest wird nicht gebraucht.</summary>
    private const int MinShardIndexEntrySize = 4 + 4 + 4;

    private const int MaxDepth = 64;

    /// <summary>Steams feste Genre-Nummern, soweit sie bei Spielen vorkommen.</summary>
    private static readonly Dictionary<string, string> GenreNames = new()
    {
        ["1"] = "Action",
        ["2"] = "Strategie",
        ["3"] = "Rollenspiel",
        ["4"] = "Gelegenheitsspiel",
        ["9"] = "Rennspiel",
        ["18"] = "Sport",
        ["23"] = "Indie",
        ["25"] = "Abenteuer",
        ["28"] = "Simulation",
        ["29"] = "MMO",
        ["37"] = "Free-to-Play",
        ["70"] = "Early Access",
    };

    private static readonly (string Category, string Name)[] ModeNames =
    [
        ("category_2", "Einzelspieler"),
        ("category_1", "Mehrspieler"),
        ("category_9", "Koop"),
        ("category_38", "Online-Koop"),
        ("category_49", "PvP"),
        ("category_24", "Geteilter Bildschirm"),
    ];

    /// <exception cref="FormatException">Bei unbekannter Version oder beschädigten Daten.</exception>
    /// <exception cref="EndOfStreamException">Wenn die Datei zu früh endet.</exception>
    public static IReadOnlyDictionary<uint, SteamAppDetails> Read(Stream stream, IReadOnlySet<uint> wantedAppIds)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var magic = reader.ReadUInt32();
        if (magic == MagicV30)
        {
            return ReadShard(reader, wantedAppIds);
        }

        if (magic is not (MagicV28 or MagicV29))
        {
            throw new FormatException($"Unbekannte appinfo-Version 0x{magic:X8}.");
        }

        reader.ReadUInt32(); // Universe
        var keyTable = magic == MagicV29 ? ReadKeyTable(reader) : null;

        var result = new Dictionary<uint, SteamAppDetails>();
        while (result.Count < wantedAppIds.Count)
        {
            var appId = reader.ReadUInt32();
            if (appId == 0)
            {
                break;
            }

            var size = reader.ReadUInt32();
            var next = stream.Position + size;
            if (wantedAppIds.Contains(appId))
            {
                stream.Seek(EntryHeaderSize, SeekOrigin.Current);
                result[appId] = ReadApp(reader, keyTable);
            }

            stream.Position = next;
        }

        return result;
    }

    /// <summary>
    /// Eine Teildatei der Version 30: Kopf, Verzeichnis der Apps, eigene Schlüsseltabelle, dann die Daten.
    /// In welcher Teildatei eine App steht, ist nicht bekannt; Aufrufer lesen deshalb alle.
    /// </summary>
    private static Dictionary<uint, SteamAppDetails> ReadShard(BinaryReader reader, IReadOnlySet<uint> wantedAppIds)
    {
        var stream = reader.BaseStream;
        stream.Seek(4 + 4 + 4, SeekOrigin.Current); // Universe, Nummer und Anzahl der Teildateien
        var entryCount = reader.ReadUInt32();
        var indexSize = reader.ReadUInt32();
        var keyCount = reader.ReadUInt32();
        var keyTableSize = reader.ReadUInt32();
        stream.Seek(4 + 8, SeekOrigin.Current); // Größe der Daten und Prüfsumme

        var result = new Dictionary<uint, SteamAppDetails>();
        if (entryCount == 0)
        {
            return result;
        }

        var entrySize = indexSize / entryCount;
        if (entrySize < MinShardIndexEntrySize || indexSize % entryCount != 0)
        {
            throw new FormatException("Unplausibles Verzeichnis in appinfo.");
        }

        var indexStart = stream.Position;
        var found = new List<(uint AppId, uint Offset)>();
        for (var i = 0L; i < entryCount; i++)
        {
            stream.Position = indexStart + (i * entrySize);
            var appId = reader.ReadUInt32();
            var offset = reader.ReadUInt32();
            if (wantedAppIds.Contains(appId))
            {
                found.Add((appId, offset));
            }
        }

        if (found.Count == 0)
        {
            return result;
        }

        stream.Position = indexStart + indexSize;
        var keyTable = ReadKeys(reader, keyCount);
        var dataStart = indexStart + indexSize + keyTableSize;
        foreach (var (appId, offset) in found)
        {
            stream.Position = dataStart + offset + ShardDataHashSize;
            result[appId] = ReadApp(reader, keyTable);
        }

        return result;
    }

    private static SteamAppDetails ReadApp(BinaryReader reader, string[]? keyTable)
    {
        var root = new VdfNode();
        ReadChildren(reader, root, keyTable, 0);
        return ToDetails(root["appinfo"] ?? root);
    }

    private static SteamAppDetails ToDetails(VdfNode app)
    {
        var common = app["common"];
        var assets = common?["library_assets_full"];
        var capsule = assets?["library_capsule"];
        var covers = new[] { capsule?["image2x"], capsule?["image"] }.Select(ImagePath).OfType<string>().ToList();
        return new SteamAppDetails(
            common?.GetString("type"), covers, ImagePath(assets?["library_hero"]?["image"]),
            common is null ? GameInfo.Empty : ReadInfo(common));
    }

    private static string? ImagePath(VdfNode? images) =>
        images?.GetString("english") ?? images?.Children.FirstOrDefault().Value?.Value;

    private static GameInfo ReadInfo(VdfNode common)
    {
        // Das erste Erscheinen zählt: "steam_release_date" ist bei Early-Access-Spielen der Tag der Vollversion.
        var released = common.GetLong("original_release_date") is > 0 and var original ? original : common.GetLong("steam_release_date");
        var categories = common["category"]?.Children.Select(c => c.Key).ToHashSet() ?? [];
        return new GameInfo
        {
            Developer = ReadCompanies(common, "developer"),
            Publisher = ReadCompanies(common, "publisher"),
            ReleaseDate = released > 0 ? DateTimeOffset.FromUnixTimeSeconds(released) : null,
            Genres = common["genres"]?.Children
                .Select(g => GenreNames.GetValueOrDefault(g.Value.Value ?? "")).OfType<string>().ToList() ?? [],
            Modes = ModeNames.Where(m => categories.Contains(m.Category)).Select(m => m.Name).Distinct().ToList(),
            ControllerSupport = common.GetString("controller_support") switch
            {
                "full" => Core.Models.ControllerSupport.Full,
                "partial" => Core.Models.ControllerSupport.Partial,
                _ => null,
            },
            ReviewPercent = common.GetLong("review_percentage") is > 0 and <= 100 and var percent ? (int)percent : null,
            Metascore = common.GetLong("metacritic_score") is > 0 and <= 100 and var score ? (int)score : null,
        };
    }

    private static string? ReadCompanies(VdfNode common, string role)
    {
        var names = common["associations"]?.Children
            .Where(a => a.Value.GetString("type") == role)
            .Select(a => a.Value.GetString("name"))
            .OfType<string>()
            .Distinct()
            .ToList() ?? [];
        return names.Count > 0 ? string.Join(", ", names) : null;
    }

    private static string[] ReadKeyTable(BinaryReader reader)
    {
        var tableOffset = reader.ReadInt64();
        var entries = reader.BaseStream.Position;
        reader.BaseStream.Position = tableOffset;

        var keys = ReadKeys(reader, reader.ReadUInt32());
        reader.BaseStream.Position = entries;
        return keys;
    }

    private static string[] ReadKeys(BinaryReader reader, uint count)
    {
        if (count > 1_000_000)
        {
            throw new FormatException("Unplausible Schlüsseltabelle in appinfo.vdf.");
        }

        var keys = new string[count];
        for (var i = 0; i < count; i++)
        {
            keys[i] = ReadString(reader);
        }

        return keys;
    }

    private static void ReadChildren(BinaryReader reader, VdfNode parent, string[]? keyTable, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException("appinfo.vdf ist zu tief verschachtelt.");
        }

        while (true)
        {
            var type = reader.ReadByte();
            if (type is 8 or 11)
            {
                return;
            }

            var key = ReadKey(reader, keyTable);
            switch (type)
            {
                case 0:
                    var node = new VdfNode();
                    ReadChildren(reader, node, keyTable, depth + 1);
                    parent.Add(key, node);
                    break;
                case 1:
                    parent.Add(key, new VdfNode { Value = ReadString(reader) });
                    break;
                case 2 or 3 or 4 or 6:
                    parent.Add(key, new VdfNode { Value = reader.ReadInt32().ToString() });
                    break;
                case 7 or 10:
                    parent.Add(key, new VdfNode { Value = reader.ReadInt64().ToString() });
                    break;
                default:
                    throw new FormatException($"Unbekannter Datentyp {type} in appinfo.vdf.");
            }
        }
    }

    private static string ReadKey(BinaryReader reader, string[]? keyTable)
    {
        if (keyTable is null)
        {
            return ReadString(reader);
        }

        var index = reader.ReadInt32();
        return index >= 0 && index < keyTable.Length
            ? keyTable[index]
            : throw new FormatException("Ungültiger Schlüsselverweis in appinfo.vdf.");
    }

    private static string ReadString(BinaryReader reader)
    {
        var bytes = new List<byte>(32);
        for (var b = reader.ReadByte(); b != 0; b = reader.ReadByte())
        {
            bytes.Add(b);
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }
}
