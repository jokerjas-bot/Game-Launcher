using System.Runtime.InteropServices;

namespace GameLauncher.App.Services;

/// <summary>
/// Beendet Spiele mit den Mitteln, die auch Taskleiste und Task-Manager nutzen. Es wird kein Speicher gelesen
/// oder verändert; das einzige angeforderte Recht ist das zum Beenden.
/// </summary>
internal static class GameProcesses
{
    private const uint CloseMessage = 0x0010; // WM_CLOSE
    private const uint Owner = 4; // GW_OWNER
    private const uint TerminateRight = 0x0001; // PROCESS_TERMINATE

    /// <summary>Schickt allen Hauptfenstern dieser Prozesse dieselbe Nachricht wie ein Klick auf das X.</summary>
    /// <returns>Anzahl der erreichten Fenster.</returns>
    public static int CloseWindows(IReadOnlyCollection<int> processIds)
    {
        var closed = 0;
        EnumWindows((window, parameter) =>
        {
            _ = GetWindowThreadProcessId(window, out var processId);
            if (processIds.Contains((int)processId) && IsWindowVisible(window) && GetWindow(window, Owner) == IntPtr.Zero
                && PostMessage(window, CloseMessage, IntPtr.Zero, IntPtr.Zero))
            {
                closed++;
            }

            return true;
        }, IntPtr.Zero);
        return closed;
    }

    /// <returns>Ob sich alle Prozesse beenden ließen.</returns>
    public static bool Terminate(IReadOnlyCollection<int> processIds)
    {
        var success = true;
        foreach (var id in processIds)
        {
            var process = OpenProcess(TerminateRight, false, (uint)id);
            if (process == IntPtr.Zero)
            {
                success = false;
                continue;
            }

            success &= TerminateProcess(process, 1);
            CloseHandle(process);
        }

        return success;
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint relation);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
