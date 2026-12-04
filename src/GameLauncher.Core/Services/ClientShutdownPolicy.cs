using GameLauncher.Core.Models;

namespace GameLauncher.Core.Services;

/// <summary>
/// Entscheidet, wann ein Store-Client nach dem Spielen geschlossen werden darf: nur wenn der Launcher ihn selbst
/// gestartet hat, schon ein Spiel daraus lief und seit einer Weile keines mehr läuft.
/// </summary>
public sealed class ClientShutdownPolicy
{
    /// <summary>Zeit für das Hochladen von Spielständen und für einen schnellen Neustart des Spiels.</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, DateTimeOffset?> _idleSince = [];

    /// <param name="busyProviders">Stores, aus denen gerade ein Spiel läuft oder startet.</param>
    /// <returns>Stores, deren Client jetzt geschlossen werden soll.</returns>
    public IReadOnlyList<IStoreProvider> Update(
        IEnumerable<IStoreProvider> providers, IReadOnlySet<string> busyProviders, DateTimeOffset now)
    {
        var result = new List<IStoreProvider>();
        foreach (var provider in providers)
        {
            if (!provider.ClientStartedByLauncher)
            {
                _idleSince.Remove(provider.Id);
            }
            else if (busyProviders.Contains(provider.Id))
            {
                _idleSince[provider.Id] = null;
            }
            else if (_idleSince.TryGetValue(provider.Id, out var since))
            {
                if (since is null)
                {
                    _idleSince[provider.Id] = now;
                }
                else if (now - since >= GracePeriod)
                {
                    _idleSince.Remove(provider.Id);
                    result.Add(provider);
                }
            }
        }

        return result;
    }
}
