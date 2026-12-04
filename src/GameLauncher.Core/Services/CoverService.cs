using System.Security.Cryptography;
using System.Text;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Services;

/// <summary>
/// Verwaltet Cover-Dateien: eigene Bilder des Nutzers, heruntergeladene Bilder und die aus dem Cache der Stores.
/// </summary>
public sealed class CoverService(HttpClient http, string cacheDirectory)
{
    private const int MaxCoverBytes = 25 * 1024 * 1024;

    /// <summary>Platzhalter-Adresse, unter der ein automatisch gefundenes SteamGridDB-Cover abgelegt wird.</summary>
    private static readonly Uri AutomaticAddress = new("https://www.steamgriddb.com/automatic");

    /// <summary>Begrenzt parallele Downloads, damit der erste Start die Leitung nicht belegt.</summary>
    private readonly SemaphoreSlim _downloads = new(4);

    private string CustomDirectory => Path.Combine(cacheDirectory, "Eigene");

    /// <summary>Bereits auf dem PC vorhandenes Cover aus dem Cache des Stores.</summary>
    public string? FindLocal(Game game) => game.LocalCovers.FirstOrDefault(File.Exists);

    /// <summary>Früher heruntergeladenes Cover zur aktuellen Bildadresse.</summary>
    public string? FindDownloaded(Game game) =>
        game.RemoteCovers.Append(AutomaticAddress).Select(uri => CachePath(game, uri)).FirstOrDefault(File.Exists);

    /// <param name="fileName">Der gespeicherte Dateiname oder null, wenn kein eigenes Cover gewählt ist.</param>
    public string? FindCustom(string? fileName) =>
        fileName is not null && Path.Combine(CustomDirectory, Path.GetFileName(fileName)) is var path && File.Exists(path) ? path : null;

    /// <summary>Lädt das beste vom Store angebotene Cover. Liefert null, wenn keines erreichbar ist.</summary>
    public async Task<string?> DownloadAsync(Game game, CancellationToken cancellationToken = default)
    {
        foreach (var uri in game.RemoteCovers)
        {
            if (await TryDownloadAsync(game, uri, CachePath(game, uri), cancellationToken).ConfigureAwait(false) is { } path)
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>Hintergrundbild für die große Spielansicht: vom PC oder einmalig vom Store geladen.</summary>
    public async Task<string?> GetBackgroundAsync(Game game, CancellationToken cancellationToken = default)
    {
        if (game.Info.LocalBackgrounds.FirstOrDefault(File.Exists) is { } local)
        {
            return local;
        }

        foreach (var uri in game.Info.RemoteBackgrounds)
        {
            var cached = CachePath(game, uri);
            if (File.Exists(cached)
                || await TryDownloadAsync(game, uri, cached, cancellationToken).ConfigureAwait(false) is not null)
            {
                return cached;
            }
        }

        return null;
    }

    /// <summary>Legt ein bei SteamGridDB gefundenes Cover als automatisches Cover des Spiels ab.</summary>
    public Task<string?> DownloadAutomaticAsync(Game game, GridCover cover, CancellationToken cancellationToken = default) =>
        TryDownloadAsync(game, cover.Image, CachePath(game, AutomaticAddress), cancellationToken);

    /// <summary>Lädt ein vom Nutzer ausgesuchtes Cover. Liefert den zu speichernden Dateinamen oder null.</summary>
    public async Task<string?> DownloadCustomAsync(Game game, GridCover cover, CancellationToken cancellationToken = default)
    {
        var path = NewCustomPath(game);
        return await TryDownloadAsync(game, cover.Image, path, cancellationToken).ConfigureAwait(false) is null ? null : Path.GetFileName(path);
    }

    /// <summary>Lädt ein kleines Vorschaubild, ohne es zu speichern.</summary>
    public async Task<byte[]?> DownloadPreviewAsync(GridCover cover, CancellationToken cancellationToken = default)
    {
        try
        {
            return await http.GetByteArrayAsync(cover.Thumbnail, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            Log.Info($"Vorschaubild nicht ladbar: {e.Message}");
            return null;
        }
    }

    /// <summary>Kopiert ein eigenes Bild, damit das Original verschoben oder gelöscht werden darf.</summary>
    /// <returns>Der zu speichernde Dateiname.</returns>
    public string ImportCustom(Game game, string sourceFile)
    {
        var path = NewCustomPath(game);
        Directory.CreateDirectory(CustomDirectory);
        File.Copy(sourceFile, path);
        return Path.GetFileName(path);
    }

    public void DeleteCustom(string? fileName)
    {
        if (FindCustom(fileName) is { } path)
        {
            TryDelete(path);
        }
    }

    /// <summary>Löscht heruntergeladene Cover, damit sie neu geladen werden. Eigene Cover bleiben erhalten.</summary>
    public void ClearDownloads()
    {
        if (Directory.Exists(cacheDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(cacheDirectory, "*.img"))
            {
                TryDelete(file);
            }
        }
    }

    private async Task<string?> TryDownloadAsync(Game game, Uri uri, string target, CancellationToken cancellationToken)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        await _downloads.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxCoverBytes)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (!LooksLikeImage(bytes))
            {
                return null;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, target, overwrite: true);
            return target;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException
                                  || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            Log.Info($"Cover für {game.Title} nicht ladbar ({uri.Host}): {e.Message}");
            return null;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Cover-Datei nicht löschbar: {path}", e);
        }
    }

    private static bool LooksLikeImage(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> jpeg = [0xFF, 0xD8, 0xFF];
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47];
        return data.StartsWith(jpeg) || data.StartsWith(png);
    }

    /// <summary>Die Adresse steckt im Dateinamen: Ändert der Store das Cover, wird neu geladen.</summary>
    private string CachePath(Game game, Uri uri) =>
        Path.Combine(cacheDirectory, $"{game.ProviderId}_{Hash($"{game.Key}|{uri}")}.img");

    /// <summary>Jede Auswahl bekommt einen neuen Namen, das bisherige Cover bleibt bis zum Speichern nutzbar.</summary>
    private string NewCustomPath(Game game) =>
        Path.Combine(CustomDirectory, $"{game.ProviderId}_{Hash(game.Key)}_{Guid.NewGuid().ToString("N")[..8]}.img");

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
}
