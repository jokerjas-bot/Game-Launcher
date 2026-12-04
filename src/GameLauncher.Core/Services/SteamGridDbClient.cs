using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Services;

/// <param name="Image">Bild in voller Größe.</param>
/// <param name="Thumbnail">Kleine Vorschau.</param>
public sealed record GridCover(Uri Image, Uri Thumbnail);

/// <summary>Fehler, dessen Meldung direkt in der Oberfläche angezeigt werden darf.</summary>
public sealed class SteamGridDbException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Cover-Suche über die offizielle API von SteamGridDB mit dem API-Key des Nutzers.
/// Übertragen werden nur die Steam-AppID oder der Spieltitel.
/// </summary>
public sealed partial class SteamGridDbClient(HttpClient http, Func<string?> apiKey)
{
    private const string BaseAddress = "https://www.steamgriddb.com/api/v2";
    private const string CoverFilter = "dimensions=600x900,342x482,660x930&types=static&mimes=image/png,image/jpeg";
    private const string SteamProviderId = "steam";

    public bool HasKey => !string.IsNullOrWhiteSpace(apiKey());

    /// <exception cref="SteamGridDbException">Bei fehlendem oder falschem Key und bei Netzwerkproblemen.</exception>
    public async Task<IReadOnlyList<GridCover>> FindCoversAsync(Game game, CancellationToken cancellationToken = default)
    {
        if (game.ProviderId == SteamProviderId)
        {
            var bySteamId = await GetAsync($"grids/steam/{game.StoreId}?{CoverFilter}", ReadCovers, cancellationToken).ConfigureAwait(false);
            if (bySteamId.Count > 0)
            {
                return bySteamId;
            }
        }

        var gameId = (await SearchAsync(game.Title, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        return gameId == 0
            ? []
            : await GetAsync($"grids/game/{gameId}?{CoverFilter}", ReadCovers, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Prüft den hinterlegten Key mit einer harmlosen Suche.</summary>
    /// <exception cref="SteamGridDbException">Wenn der Key nicht funktioniert.</exception>
    public async Task CheckKeyAsync(CancellationToken cancellationToken = default) =>
        await SearchAsync("Portal", cancellationToken).ConfigureAwait(false);

    private Task<List<long>> SearchAsync(string title, CancellationToken cancellationToken)
    {
        // Markenzeichen und Editionszusätze verhindern sonst Treffer.
        var term = Whitespace().Replace(TrademarkSigns().Replace(title, " "), " ").Trim();
        return GetAsync(
            $"search/autocomplete/{Uri.EscapeDataString(term)}",
            data => data.EnumerateArray()
                .Select(g => g.TryGetProperty("id", out var id) && id.TryGetInt64(out var number) ? number : 0)
                .Where(id => id > 0)
                .ToList(),
            cancellationToken);
    }

    private static List<GridCover> ReadCovers(JsonElement data)
    {
        var covers = new List<GridCover>();
        foreach (var item in data.EnumerateArray())
        {
            if (ReadUri(item, "url") is { } image)
            {
                covers.Add(new GridCover(image, ReadUri(item, "thumb") ?? image));
            }
        }

        return covers;
    }

    private static Uri? ReadUri(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : null;

    private async Task<List<T>> GetAsync<T>(string path, Func<JsonElement, List<T>> read, CancellationToken cancellationToken)
    {
        if (apiKey() is not { Length: > 0 } key)
        {
            throw new SteamGridDbException("Trage zuerst in den Einstellungen deinen SteamGridDB-API-Key ein.");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseAddress}/{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.NotFound:
                    return [];
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new SteamGridDbException("SteamGridDB hat den API-Key abgelehnt. Prüfe ihn in den Einstellungen.");
                case HttpStatusCode.TooManyRequests:
                    throw new SteamGridDbException("Zu viele Anfragen an SteamGridDB. Versuch es in ein paar Minuten noch einmal.");
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? read(data) : [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or FormatException
                                  || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // FormatException: Der Key enthält Zeichen, die in einer Anfrage nicht erlaubt sind.
            throw new SteamGridDbException(
                e is FormatException ? "Der API-Key enthält ungültige Zeichen." : "SteamGridDB ist gerade nicht erreichbar.", e);
        }
    }

    [GeneratedRegex("[™®©]")]
    private static partial Regex TrademarkSigns();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
