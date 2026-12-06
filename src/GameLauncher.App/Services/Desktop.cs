using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using GameLauncher.Core.Services;
using Microsoft.Win32;

namespace GameLauncher.App.Services;

/// <summary>Zugriffe auf Windows, die Tests durch eine Attrappe ersetzen.</summary>
public interface IDesktop
{
    string? PickExecutable();

    string? PickImage();

    /// <summary>Fragt nach einem Speicherort, z. B. für eine Sicherung.</summary>
    string? PickSaveFile(string title, string fileName, string filter);

    void OpenFolder(string path);

    void OpenWebsite(string address);

    /// <summary>Bittet die Fenster dieser Prozesse, sich zu schließen. Liefert die Anzahl der erreichten Fenster.</summary>
    int CloseWindows(IReadOnlyCollection<int> processIds);

    /// <summary>Beendet die Prozesse sofort. Liefert false, wenn Windows das nicht erlaubt.</summary>
    bool Terminate(IReadOnlyCollection<int> processIds);

    /// <summary>Ob diese Kopie mit dem Installer eingerichtet wurde und sich deshalb selbst aktualisieren kann.</summary>
    bool IsInstalled { get; }

    /// <summary>Startet den Installer einer neuen Version. Er beendet diese App und öffnet danach die neue.</summary>
    void StartInstaller(string path);

    /// <summary>Ob der Launcher mit Windows startet.</summary>
    bool StartsWithWindows { get; set; }

    /// <summary>Energiesparmodus, Neustart oder Herunterfahren des PCs.</summary>
    void Power(PowerAction action);

    /// <summary>Kennung des aktiven Energieplans, oder null, wenn Windows sie nicht nennt.</summary>
    string? GetPowerScheme();

    /// <summary>Schaltet den Energieplan um. Liefert false, wenn es ihn nicht gibt.</summary>
    bool SetPowerScheme(string scheme);

    /// <summary>Gibt den Prozessen eines Spiels Vorrang vor anderen Programmen.</summary>
    void Prioritize(IReadOnlyCollection<int> processIds);

    /// <summary>Während des Spielens tritt der Launcher selbst zurück: niedrige Priorität, wenig Arbeitsspeicher.</summary>
    void SetLauncherBackground(bool background);

    /// <summary>Laufende Programme mit diesen Namen (ohne ".exe"), samt Pfad zum späteren Neustart.</summary>
    IReadOnlyList<RunningApp> FindApps(IReadOnlyCollection<string> names);

    /// <summary>Startet ein Programm, z. B. eines, das für ein Spiel geschlossen wurde.</summary>
    void StartApp(string path);
}

/// <summary>Ein laufendes Programm.</summary>
public sealed record RunningApp(int Id, string Name, string Path);

public enum PowerAction
{
    Sleep,
    Restart,
    Shutdown,
}

public sealed class Desktop : IDesktop
{
    /// <summary>Startet den Launcher ohne Fenster, nur mit Symbol im Infobereich.</summary>
    public const string TrayArgument = "--tray";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "GameLauncher";

    /// <summary>Nur ein Fortschrittsfenster, keine Fragen. "/UPDATE=1" wertet installer/GameLauncher.iss aus.</summary>
    private const string UpdateArguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1";

    private static string RunCommand => $"\"{Environment.ProcessPath}\" {TrayArgument}";

    public string? PickExecutable() => Pick("Spiel auswählen", "Programme (*.exe)|*.exe");

    public string? PickImage() => Pick("Cover auswählen", "Bilder (*.jpg, *.png, *.webp, *.bmp)|*.jpg;*.jpeg;*.png;*.webp;*.bmp");

    public string? PickSaveFile(string title, string fileName, string filter)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = fileName, Filter = filter, OverwritePrompt = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Open(path);
        }
    }

    public void OpenWebsite(string address) => Open(address);

    public int CloseWindows(IReadOnlyCollection<int> processIds) => GameProcesses.CloseWindows(processIds);

    public bool Terminate(IReadOnlyCollection<int> processIds) => GameProcesses.Terminate(processIds);

    /// <summary>Gilt nur für diese Programmdatei: Nach dem Verschieben des Launchers zeigt der Schalter ehrlich "aus".</summary>
    public bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(RunValue) as string, RunCommand, StringComparison.OrdinalIgnoreCase);
        }

        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                key.SetValue(RunValue, RunCommand);
            }
            else
            {
                key.DeleteValue(RunValue, throwOnMissingValue: false);
            }
        }
    }

    /// <summary>Inno Setup legt sein Deinstallationsprogramm neben die EXE.</summary>
    public bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    public void StartInstaller(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path, UpdateArguments) { UseShellExecute = false })?.Dispose();
        }
        catch (Win32Exception e)
        {
            throw new UpdateException($"Der Installer ließ sich nicht starten: {e.Message}", e);
        }
    }

    public void Power(PowerAction action)
    {
        if (action == PowerAction.Sleep)
        {
            // Schlafen statt Ruhezustand; Programme dürfen nicht widersprechen, Aufwecken per Timer bleibt erlaubt.
            if (!SetSuspendState(false, false, false))
            {
                Log.Info($"Energiesparmodus abgelehnt (Fehler {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
            }

            return;
        }

        // Ohne /f: Programme mit ungespeicherten Daten dürfen noch nachfragen.
        var arguments = action == PowerAction.Restart ? "/r /t 0" : "/s /t 0";
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
        }
        catch (Win32Exception e)
        {
            Log.Error("PC ließ sich nicht herunterfahren", e);
        }
    }

    public string? GetPowerScheme() => SystemTuning.GetPowerScheme();

    public bool SetPowerScheme(string scheme) => SystemTuning.SetPowerScheme(scheme);

    public void Prioritize(IReadOnlyCollection<int> processIds) => SystemTuning.Prioritize(processIds);

    public void SetLauncherBackground(bool background) => SystemTuning.SetLauncherBackground(background);

    public IReadOnlyList<RunningApp> FindApps(IReadOnlyCollection<string> names) => SystemTuning.FindApps(names);

    public void StartApp(string path) => Open(path);

    [System.Runtime.InteropServices.DllImport("powrprof.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)]
    private static extern bool SetSuspendState(
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)] bool hibernate,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)] bool force,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)] bool disableWakeEvent);

    private static string? Pick(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            Log.Error($"Nicht zu öffnen: {target}", e);
        }
    }
}
