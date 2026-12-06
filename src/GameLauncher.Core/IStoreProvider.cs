using GameLauncher.Core.Models;
using GameLauncher.Core.Services;

namespace GameLauncher.Core;

/// <summary>
/// Anbindung eines Stores. Für einen weiteren Store genügt eine neue Implementierung,
/// die beim Start der App registriert wird.
/// </summary>
public interface IStoreProvider
{
    string Id { get; }

    string DisplayName { get; }

    /// <summary>Ob der Store-Client auf diesem PC installiert ist.</summary>
    bool IsInstalled { get; }

    /// <summary>Liest die installierten Spiele neu ein.</summary>
    IReadOnlyList<Game> DetectGames(CancellationToken cancellationToken = default);

    /// <summary>
    /// Startet das Spiel und bei Bedarf vorher den Client im Hintergrund.
    /// Kehrt zurück, sobald der Startbefehl übergeben ist.
    /// </summary>
    /// <exception cref="LaunchException">Mit einer für den Nutzer lesbaren Meldung.</exception>
    Task LaunchAsync(Game game, IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Was der Nutzer nach dem Startbefehl noch selbst tun muss, oder null, wenn das Spiel von allein startet.</summary>
    string? LaunchHint => null;

    /// <summary>Ob das Spiel gerade läuft. Muss schnell sein, da regelmäßig aufgerufen.</summary>
    bool IsRunning(Game game, ProcessSnapshot processes);

    /// <summary>Ob der Launcher Spiele dieses Stores beenden darf.</summary>
    bool CanStop => true;

    /// <summary>Ob es einen Store-Client gibt, der sich für Updates oder Deinstallation öffnen lässt.</summary>
    bool CanOpenInClient => false;

    /// <summary>Zeigt das Spiel (oder wenigstens die Bibliothek) im Store-Client.</summary>
    /// <exception cref="LaunchException">Mit einer für den Nutzer lesbaren Meldung.</exception>
    void OpenInClient(Game game) => throw new NotSupportedException();

    /// <summary>Ob Store-Seite, Dateiprüfung und Deinstallation über den Store-Client gehen.</summary>
    bool CanManage => false;

    /// <summary>Führt eine Verwaltungsaktion im Store-Client oder Browser aus.</summary>
    /// <exception cref="LaunchException">Mit einer für den Nutzer lesbaren Meldung.</exception>
    void Manage(Game game, ManageAction action) => throw new NotSupportedException();

    /// <summary>Ob der Client läuft, weil der Launcher ihn für ein Spiel gestartet hat.</summary>
    bool ClientStartedByLauncher => false;

    /// <summary>Bittet den Client, sich zu beenden. Erzwingt nichts.</summary>
    void CloseClient() => throw new NotSupportedException();
}

/// <summary>Was sich an einem installierten Spiel über den Store verwalten lässt.</summary>
public enum ManageAction
{
    /// <summary>Seite des Spiels im Store, im Browser.</summary>
    StorePage,

    /// <summary>Spieldateien prüfen und reparieren.</summary>
    Verify,

    /// <summary>Deinstallation; der Store-Client fragt selbst noch einmal nach.</summary>
    Uninstall,
}

/// <summary>Startfehler, dessen Meldung direkt in der Oberfläche angezeigt werden darf.</summary>
public sealed class LaunchException(string message, Exception? inner = null) : Exception(message, inner);
