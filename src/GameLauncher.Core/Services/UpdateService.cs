using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace GameLauncher.Core.Services;

/// <param name="Installer">Adresse des Installers oder null, wenn das Release keinen prüfbaren enthält.</param>
/// <param name="Sha256">Von GitHub berechnete Prüfsumme des Installers.</param>
/// <param name="Size">Größe des Installers in Bytes.</param>
public sealed record AvailableUpdate(Version Version, Uri? Installer, string Sha256, long Size);

/// <summary>Fehler, dessen Meldung direkt in der Oberfläche angezeigt werden darf.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Sucht neue Versionen in den öffentlichen Releases auf GitHub und lädt deren Installer.</summary>
public sealed class UpdateService(HttpClient http, Version current, string folder)
{
    public const string ReleasePage = Repository + "/releases/latest";

    private const string Repository = "https://github.com/jokerjas-bot/Game-Launcher";
    private const string LatestRelease = "https://api.github.com/repos/jokerjas-bot/Game-Launcher/releases/latest";
    private const string InstallerPrefix = "GameLauncher-Setup-";
    private const string DigestPrefix = "sha256:";
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);

    /// <summary>Liefert die neueste Version, falls sie neuer ist als diese.</summary>
    /// <exception cref="UpdateException">Wenn GitHub nicht erreichbar ist oder unverständlich antwortet.</exception>
    public async Task<AvailableUpdate?> FindAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = CreateRequest(new Uri(LatestRelease));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null; // Noch kein Release veröffentlicht.
            }

            response.EnsureSuccessStatusCode();
            var update = Read(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return update.Version > Normalize(current) ? update : null;
        }
        catch (Exception e) when (IsNetworkError(e, cancellationToken)
                                  || e is JsonException or InvalidOperationException or KeyNotFoundException
                                      or FormatException or ArgumentException or OverflowException)
        {
            throw new UpdateException("GitHub ist gerade nicht erreichbar. Versuch es später noch einmal.", e);
        }
    }

    /// <summary>Lädt den Installer und gibt seinen Pfad erst zurück, wenn die Prüfsumme stimmt.</summary>
    /// <param name="progress">Anteil von 0 bis 1.</param>
    /// <exception cref="UpdateException">Wenn der Download scheitert oder die Datei nicht stimmt.</exception>
    public async Task<string> DownloadAsync(AvailableUpdate update, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var target = Path.Combine(folder, $"{InstallerPrefix}{update.Version}.exe");
        var partial = target + ".teil";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadTimeout);
        try
        {
            Directory.CreateDirectory(folder);
            var hash = await DownloadToAsync(update, partial, progress, timeout.Token).ConfigureAwait(false);
            if (!string.Equals(hash, update.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                throw new UpdateException("Die geladene Datei ist beschädigt und wurde gelöscht. Versuch es noch einmal.");
            }

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch (Exception e) when (IsNetworkError(e, cancellationToken))
        {
            throw new UpdateException("Der Download ist abgebrochen. Prüfe deine Internetverbindung und versuch es noch einmal.", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"Das Update konnte nicht gespeichert werden: {e.Message}", e);
        }
    }

    /// <summary>Entfernt bereits benutzte Installer.</summary>
    public void DeleteDownloads()
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Direkt nach einem Update läuft der Installer noch einen Moment. Beim nächsten Mal klappt es.
            Log.Info($"Alter Installer noch nicht löschbar: {e.Message}");
        }
    }

    private async Task<string> DownloadToAsync(AvailableUpdate update, string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(update.Installer ?? throw new UpdateException("Dieses Release enthält keinen Installer."));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long written = 0;
        int count;
        while (written <= update.Size && (count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            written += count;
            progress?.Report(Math.Min(1, written / (double)update.Size));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>GitHub verlangt die Angabe eines Programmnamens. Mehr wird nicht übertragen.</summary>
    private HttpRequestMessage CreateRequest(Uri address)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd($"GameLauncher/{Normalize(current)}");
        return request;
    }

    private static AvailableUpdate Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        var version = Normalize(Version.Parse((release.GetProperty("tag_name").GetString() ?? "").TrimStart('v')));
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            var address = asset.GetProperty("browser_download_url").GetString() ?? "";
            var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() ?? "" : "";

            // Ohne Prüfsumme oder von einer fremden Adresse wird nichts ausgeführt.
            if (name.StartsWith(InstallerPrefix, StringComparison.Ordinal) && name.EndsWith(".exe", StringComparison.Ordinal)
                && address.StartsWith(Repository + "/releases/download/", StringComparison.Ordinal)
                && digest.StartsWith(DigestPrefix, StringComparison.Ordinal))
            {
                return new AvailableUpdate(version, new Uri(address), digest[DigestPrefix.Length..], asset.GetProperty("size").GetInt64());
            }
        }

        return new AvailableUpdate(version, null, "", 0);
    }

    /// <summary>Sonst gälte 1.1 als älter als 1.1.0.</summary>
    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

    /// <summary>Ein Abbruch durch den Nutzer ist kein Fehler, eine Zeitüberschreitung schon.</summary>
    private static bool IsNetworkError(Exception e, CancellationToken cancellationToken) =>
        e is HttpRequestException or HttpIOException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
