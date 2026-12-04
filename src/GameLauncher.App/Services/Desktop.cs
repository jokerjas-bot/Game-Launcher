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
