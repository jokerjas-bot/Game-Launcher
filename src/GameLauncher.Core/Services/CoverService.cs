using System.Security.Cryptography;
using System.Text;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Services;

/// <summary>Findet das Cover eines Spiels lokal und lädt bei Bedarf eine bessere Fassung nach.</summary>
public sealed class CoverService(HttpClient http, string cacheDirectory)
{
    private const int MaxCoverBytes = 15 * 1024 * 1024;

    /// <summary>Begrenzt parallele Downloads, damit der erste Start die Leitung nicht belegt.</summary>
    private readonly SemaphoreSlim _downloads = new(4);

    /// <summary>Bereits auf dem PC vorhandenes Cover aus dem Cache des Stores.</summary>
    public string? FindLocal(Game game) => game.LocalCovers.FirstOrDefault(File.Exists);

    /// <summary>Früher heruntergeladenes Cover zur aktuellen Bildadresse.</summary>
    public string? FindDownloaded(Game game) =>
        game.RemoteCovers.Select(uri => CachePath(game, uri)).FirstOrDefault(File.Exists);

    /// <summary>Lädt das beste erreichbare Cover. Liefert null, wenn keines verfügbar ist.</summary>
    public async Task<string?> DownloadAsync(Game game, CancellationToken cancellationToken = default)
    {
        await _downloads.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var uri in game.RemoteCovers)
            {
                if (await TryDownloadAsync(game, uri, cancellationToken).ConfigureAwait(false) is { } path)
                {
                    return path;
                }
            }

            return null;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private async Task<string?> TryDownloadAsync(Game game, Uri uri, CancellationToken cancellationToken)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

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

            Directory.CreateDirectory(cacheDirectory);
            var target = CachePath(game, uri);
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
    }

    private static bool LooksLikeImage(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> jpeg = [0xFF, 0xD8, 0xFF];
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47];
        return data.StartsWith(jpeg) || data.StartsWith(png);
    }

    /// <summary>Die Adresse steckt im Dateinamen: Ändert der Store das Cover, wird neu geladen.</summary>
    private string CachePath(Game game, Uri uri)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{game.Key}|{uri}")))[..24];
        return Path.Combine(cacheDirectory, $"{game.ProviderId}_{hash}.img");
    }
}
