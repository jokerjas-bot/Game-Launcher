namespace GameLauncher.App;

/// <summary>Hauptfenster des Launchers: die normale Bibliothek oder der Konsolenmodus.</summary>
public interface ILauncherWindow
{
    /// <summary>Holt das Fenster nach vorn, auch wenn es minimiert ist.</summary>
    void BringToFront();
}
