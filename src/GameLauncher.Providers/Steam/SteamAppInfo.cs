using System.Text;

namespace GameLauncher.Providers.Steam;

/// <summary>Zusatzangaben aus Steams lokalem App-Cache.</summary>
/// <param name="Type">Art laut Steam, z. B. "game", "tool" oder "application".</param>
/// <param name="CoverPaths">Relative CDN-Pfade der Hochformat-Cover, höchste Auflösung zuerst.</param>
public sealed record SteamAppDetails(string? Type, IReadOnlyList<string> CoverPaths);

/// <summary>
/// Liest steam\appcache\appinfo.vdf (Binärformat, Versionen 28 und 29). Das Format ist nicht
/// dokumentiert; Aufrufer müssen deshalb auch ohne diese Angaben zurechtkommen.
/// </summary>
public static class SteamAppInfo
{
    private const uint MagicV28 = 0x07564428;
    private const uint MagicV29 = 0x07564429;

    /// <summary>infoState, lastUpdated, Token, SHA1, changeNumber und SHA1 der Binärdaten.</summary>
    private const int EntryHeaderSize = 4 + 4 + 8 + 20 + 4 + 20;

    private const int MaxDepth = 64;

    /// <exception cref="FormatException">Bei unbekannter Version oder beschädigten Daten.</exception>
    /// <exception cref="EndOfStreamException">Wenn die Datei zu früh endet.</exception>
    public static IReadOnlyDictionary<uint, SteamAppDetails> Read(Stream stream, IReadOnlySet<uint> wantedAppIds)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var magic = reader.ReadUInt32();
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
                var root = new VdfNode();
                ReadChildren(reader, root, keyTable, 0);
                result[appId] = ToDetails(root["appinfo"] ?? root);
            }

            stream.Position = next;
        }

        return result;
    }

    private static SteamAppDetails ToDetails(VdfNode app)
    {
        var common = app["common"];
        var capsule = common?["library_assets_full"]?["library_capsule"];
        var covers = new[] { capsule?["image2x"], capsule?["image"] }
            .Select(images => images?.GetString("english") ?? images?.Children.FirstOrDefault().Value?.Value)
            .OfType<string>()
            .ToList();
        return new SteamAppDetails(common?.GetString("type"), covers);
    }

    private static string[] ReadKeyTable(BinaryReader reader)
    {
        var tableOffset = reader.ReadInt64();
        var entries = reader.BaseStream.Position;
        reader.BaseStream.Position = tableOffset;

        var count = reader.ReadUInt32();
        if (count > 1_000_000)
        {
            throw new FormatException("Unplausible Schlüsseltabelle in appinfo.vdf.");
        }

        var keys = new string[count];
        for (var i = 0; i < count; i++)
        {
            keys[i] = ReadString(reader);
        }

        reader.BaseStream.Position = entries;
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
