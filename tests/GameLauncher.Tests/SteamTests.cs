using System.Text;
using GameLauncher.Core.Models;
using GameLauncher.Providers.Steam;

namespace GameLauncher.Tests;

public class VdfTextTests
{
    [Fact]
    public void LiestVerschachtelteBloeckeUndMaskiertePfade()
    {
        var root = VdfText.Parse("""
            // Kommentar
            "libraryfolders"
            {
                "0" { "path" "C:\\Program Files (x86)\\Steam" "label" "" }
                "1" { "path" "D:\\SteamLibrary" }
            }
            """);

        var folders = root["LibraryFolders"]!;
        Assert.Equal(@"C:\Program Files (x86)\Steam", folders["0"]!.GetString("path"));
        Assert.Equal("", folders["0"]!.GetString("label"));
        Assert.Equal(@"D:\SteamLibrary", folders["1"]!.GetString("path"));
    }

    [Theory]
    [InlineData("\"a\" {")]
    [InlineData("\"a\"")]
    [InlineData("\"a")]
    [InlineData("}")]
    [InlineData("\"a\" }")]
    public void MeldetKaputteDateien(string text) => Assert.Throws<FormatException>(() => VdfText.Parse(text));
}

public class SteamAppInfoTests
{
    [Theory]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    public void LiestArtUndCoverNurFuerGesuchteApps(int version)
    {
        using var stream = BuildAppInfo(version);

        var result = SteamAppInfo.Read(stream, new HashSet<uint> { 20, 99 });

        var details = Assert.Single(result).Value;
        Assert.Equal("Tool", details.Type);
        Assert.Equal(["abc/library_capsule_2x.jpg", "abc/library_capsule.jpg"], details.CoverPaths);
        Assert.Equal("Studio", details.Info.Developer);
        Assert.Null(details.Info.Publisher);
        Assert.Equal(2021, details.Info.ReleaseDate!.Value.Year);
        Assert.Equal(["Abenteuer"], details.Info.Genres);
        Assert.Equal(["Koop"], details.Info.Modes);
        Assert.Equal(93, details.Info.ReviewPercent);
        Assert.Equal(ControllerSupport.Full, details.Info.ControllerSupport);
    }

    [Fact]
    public void LehntUnbekannteVersionAb() =>
        Assert.Throws<FormatException>(() => SteamAppInfo.Read(new MemoryStream(new byte[64]), new HashSet<uint> { 1 }));

    [Fact]
    public void LiestLeereTeildatei()
    {
        var empty = new byte[44];
        BitConverter.GetBytes(0x0756442Au).CopyTo(empty, 0);

        Assert.Empty(SteamAppInfo.Read(new MemoryStream(empty), new HashSet<uint> { 1 }));
    }

    internal static MemoryStream BuildAppInfo(int version)
    {
        var keys = new List<string>();
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        if (version == 30)
        {
            return BuildShard();
        }

        writer.Write(version == 29 ? 0x07564429u : 0x07564428u);
        writer.Write(1u);
        if (version == 29)
        {
            writer.Write(0L);
        }

        WriteEntry(10, "Game");
        WriteEntry(20, "Tool");
        writer.Write(0u);

        if (version == 29)
        {
            var tableOffset = stream.Position;
            writer.Write((uint)keys.Count);
            keys.ForEach(k => WriteText(writer, k));
            stream.Position = 8;
            writer.Write(tableOffset);
        }

        stream.Position = 0;
        return stream;

        // Version 30: Kopf mit 44 Byte, Verzeichnis mit 80 Byte je App, Schlüsseltabelle, Daten.
        MemoryStream BuildShard()
        {
            var first = BuildBody(10, "Game", headerSize: 20);
            var second = BuildBody(20, "Tool", headerSize: 20);
            var table = keys.SelectMany(k => Encoding.UTF8.GetBytes(k).Append((byte)0)).ToArray();
            foreach (var value in new[] { 0x0756442Au, 1u, 6u, 256u, 2u, 160u, (uint)keys.Count, (uint)table.Length, (uint)(first.Length + second.Length) })
            {
                writer.Write(value);
            }

            writer.Write(new byte[8]);
            foreach (var (appId, offset, size) in new[] { (10u, 0, first.Length), (20u, first.Length, second.Length) })
            {
                writer.Write(appId);
                writer.Write(offset);
                writer.Write(size);
                writer.Write(new byte[68]);
            }

            writer.Write(table);
            writer.Write(first);
            writer.Write(second);
            stream.Position = 0;
            return stream;
        }

        void WriteEntry(uint appId, string type)
        {
            var body = BuildBody(appId, type, headerSize: 60);
            writer.Write(appId);
            writer.Write((uint)body.Length);
            writer.Write(body);
        }

        byte[] BuildBody(uint appId, string type, int headerSize)
        {
            using var body = new MemoryStream();
            var w = new BinaryWriter(body);
            w.Write(new byte[headerSize]);
            Open(w, "appinfo");
            w.Write((byte)2); Key(w, "appid"); w.Write((int)appId);
            Open(w, "common");
            w.Write((byte)1); Key(w, "type"); WriteText(w, type);
            w.Write((byte)1); Key(w, "controller_support"); WriteText(w, "full");
            w.Write((byte)2); Key(w, "steam_release_date"); w.Write(1612224000);
            w.Write((byte)2); Key(w, "review_percentage"); w.Write(93);
            Open(w, "associations");
            Open(w, "0");
            w.Write((byte)1); Key(w, "type"); WriteText(w, "developer");
            w.Write((byte)1); Key(w, "name"); WriteText(w, "Studio");
            w.Write(new byte[] { 8, 8 });
            Open(w, "genres");
            w.Write((byte)2); Key(w, "0"); w.Write(25);
            w.Write((byte)2); Key(w, "1"); w.Write(9999);
            w.Write((byte)8);
            Open(w, "category");
            w.Write((byte)2); Key(w, "category_9"); w.Write(1);
            w.Write((byte)8);
            Open(w, "library_assets_full");
            Open(w, "library_capsule");
            foreach (var (name, file) in new[] { ("image", "abc/library_capsule.jpg"), ("image2x", "abc/library_capsule_2x.jpg") })
            {
                Open(w, name);
                w.Write((byte)1); Key(w, "english"); WriteText(w, file);
                w.Write((byte)8);
            }

            w.Write(new byte[] { 8, 8, 8, 8, 8 });
            return body.ToArray();
        }

        void Open(BinaryWriter w, string key)
        {
            w.Write((byte)0);
            Key(w, key);
        }

        void Key(BinaryWriter w, string key)
        {
            if (version == 28)
            {
                WriteText(w, key);
                return;
            }

            if (!keys.Contains(key))
            {
                keys.Add(key);
            }

            w.Write(keys.IndexOf(key));
        }
    }

    private static void WriteText(BinaryWriter writer, string text)
    {
        writer.Write(Encoding.UTF8.GetBytes(text));
        writer.Write((byte)0);
    }
}

public sealed class SteamLibraryTests : IDisposable
{
    private readonly TempFolder _steam = new();
    private readonly TempFolder _second = new();

    [Fact]
    public void FindetSpieleInAllenBibliotheken()
    {
        AddGame(_steam, 1, "Erstes Spiel ", "Eins", flags: 4);
        AddGame(_second, 2, "Zweites Spiel™", "Zwei", flags: 6, lastPlayed: 1794601116);
        LinkSecondLibrary();

        var games = Read();

        Assert.Equal(2, games.Count);
        var first = games.Single(g => g.StoreId == "1");
        Assert.Equal("Erstes Spiel", first.Title);
        Assert.False(first.UpdatePending);
        Assert.Null(first.LastPlayed);
        var second = games.Single(g => g.StoreId == "2");
        Assert.Equal("steam:2", second.Key);
        Assert.True(second.UpdatePending);
        Assert.Equal(1794601116, second.LastPlayed!.Value.ToUnixTimeSeconds());
        Assert.StartsWith(_second.Path, second.InstallDirectory);
    }

    [Fact]
    public void UeberspringtUnvollstaendigeKaputteUndGeloeschteEintraege()
    {
        AddGame(_steam, 1, "Wird gerade geladen", "Eins", flags: 1026);
        AddGame(_steam, 2, "Ordner fehlt", "Zwei", flags: 4, createFolder: false);
        AddGame(_steam, 228980, "Steamworks Common Redistributables", "Shared", flags: 4);
        _steam.Write("steamapps/appmanifest_3.acf", "\"AppState\" { \"appid\" ");
        AddGame(_steam, 4, "Gut", "Vier", flags: 4);

        Assert.Equal("Gut", Assert.Single(Read()).Title);
    }

    [Fact]
    public void FindetCoverImUnterordnerUndBevorzugtDieGrosseFassung()
    {
        AddGame(_steam, 1, "Spiel", "Eins", flags: 4);
        _steam.Write("appcache/librarycache/1/hash1/library_capsule.jpg", "x");
        _steam.Write("appcache/librarycache/1/library_600x900.jpg", "x");

        var game = Assert.Single(Read());

        Assert.Equal(["library_600x900.jpg", "library_capsule.jpg"], game.LocalCovers.Select(Path.GetFileName));
        Assert.All(game.RemoteCovers, uri => Assert.Equal("https", uri.Scheme));
    }

    [Fact]
    public void LiestGroesseSpielzeitUndHintergrund()
    {
        AddGame(_steam, 1, "Spiel", "Eins", flags: 4);
        _steam.Write("appcache/librarycache/1/hash/library_hero.jpg", "x");
        _steam.Write("userdata/123/config/localconfig.vdf", """
            "UserLocalConfigStore" { "Software" { "Valve" { "Steam" { "apps" { "1" { "Playtime" "90" } "2" { "LastPlayed" "5" } } } } } }
            """);

        var info = Assert.Single(Read()).Info;

        Assert.Equal(TimeSpan.FromMinutes(90), info.StorePlaytime);
        Assert.Equal("library_hero.jpg", Path.GetFileName(Assert.Single(info.LocalBackgrounds)));
        Assert.Single(info.RemoteBackgrounds);
    }

    [Fact]
    public void GiltOhneAppInfoAlsSpiel()
    {
        AddGame(_steam, 1, "Spiel", "Eins", flags: 4);
        _steam.Write("appcache/appinfo.vdf", "kaputt");

        Assert.Equal(EntryKind.Game, Assert.Single(Read()).Kind);
    }

    [Fact]
    public void LiestControllerAngabenAusTeildateienTrotzKaputterDatei()
    {
        AddGame(_steam, 10, "Spiel", "Eins", flags: 4);
        _steam.Write("appcache/appinfo/appinfo_00.vdf", "kaputt");
        using (var shard = SteamAppInfoTests.BuildAppInfo(30))
        {
            File.WriteAllBytes(Path.Combine(_steam.Path, "appcache", "appinfo", "appinfo_06.vdf"), shard.ToArray());
        }

        Assert.Equal(ControllerSupport.Full, Assert.Single(Read()).Info.ControllerSupport);
    }

    private IReadOnlyList<Game> Read() => new SteamLibrary(_steam.Path).ReadGames();

    private void LinkSecondLibrary() => _steam.Write("steamapps/libraryfolders.vdf", $$"""
        "libraryfolders"
        {
            "0" { "path" "{{_steam.Path.Replace(@"\", @"\\")}}" }
            "1" { "path" "{{_second.Path.Replace(@"\", @"\\")}}" }
            "2" { "path" "Z:\\gibt\\es\\nicht" }
        }
        """);

    private static void AddGame(
        TempFolder library, int appId, string name, string folder, int flags, long lastPlayed = 0, bool createFolder = true)
    {
        library.Write($"steamapps/appmanifest_{appId}.acf", $$"""
            "AppState"
            {
                "appid" "{{appId}}"
                "name" "{{name}}"
                "StateFlags" "{{flags}}"
                "installdir" "{{folder}}"
                "LastPlayed" "{{lastPlayed}}"
            }
            """);
        if (createFolder)
        {
            library.CreateFolder($"steamapps/common/{folder}");
        }
    }

    public void Dispose()
    {
        _steam.Dispose();
        _second.Dispose();
    }
}
