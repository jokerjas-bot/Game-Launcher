using GameLauncher.Core.Models;

namespace GameLauncher.Core.Services;

/// <summary>Ergebnis eines Suchlaufs: gemeinsame Liste aller Stores plus Namen der fehlgeschlagenen Stores.</summary>
public sealed record ScanResult(IReadOnlyList<Game> Games, IReadOnlyList<string> FailedStores);

/// <summary>Führt die Spiele aller Provider zu einer einzigen Bibliothek zusammen.</summary>
public sealed class LibraryService(IReadOnlyList<IStoreProvider> providers)
{
    public IReadOnlyList<IStoreProvider> Providers => providers;

    public IStoreProvider ProviderFor(Game game) => providers.First(p => p.Id == game.ProviderId);

    public async Task<ScanResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        var scans = providers.Select(p => Task.Run(() => ScanProvider(p, cancellationToken), cancellationToken));
        var results = await Task.WhenAll(scans).ConfigureAwait(false);

        var games = MergeStarters(results.SelectMany(r => r.Games).DistinctBy(g => g.Key).ToList())
            .OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new ScanResult(games, results.Where(r => r.Failed).Select(r => r.Store).ToList());
    }

    /// <summary>
    /// Ist dasselbe Spiel über zwei Stores eingetragen, bleibt nur der eigentliche Eintrag übrig.
    /// Er übernimmt vom Starter, was ihm selbst fehlt, z. B. das Cover.
    /// </summary>
    private static IEnumerable<Game> MergeStarters(IReadOnlyList<Game> games)
    {
        var keys = games.Select(g => g.Key).ToHashSet();
        var starters = games.Where(g => g.StarterForKey is { } key && keys.Contains(key)).ToLookup(g => g.StarterForKey!);
        return games
            .Where(g => g.StarterForKey is not { } key || !keys.Contains(key))
            .Select(g => starters[g.Key].Aggregate(g, (game, starter) => game with
            {
                LocalCovers = [.. game.LocalCovers, .. starter.LocalCovers],
                RemoteCovers = [.. game.RemoteCovers, .. starter.RemoteCovers],
                Info = game.Info.CompletedBy(starter.Info),
                LastPlayed = Nullable.Compare(game.LastPlayed, starter.LastPlayed) >= 0 ? game.LastPlayed : starter.LastPlayed,
            }));
    }

    /// <summary>Ein defekter Store darf die übrigen nicht mitreißen.</summary>
    private static (string Store, IReadOnlyList<Game> Games, bool Failed) ScanProvider(
        IStoreProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            var games = provider.IsInstalled ? provider.DetectGames(cancellationToken) : [];
            Log.Info($"{provider.DisplayName}: {games.Count} Einträge gefunden");
            return (provider.DisplayName, games, false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"{provider.DisplayName}: Erkennung fehlgeschlagen", e);
            return (provider.DisplayName, [], true);
        }
    }
}
