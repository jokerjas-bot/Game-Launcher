using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace GameLauncher.Providers;

/// <summary>
/// Windows-Neustart-Manager: der offizielle Weg, mit dem auch Installationsprogramme andere Anwendungen
/// um ein geordnetes Beenden bitten. Programme, die das ablehnen, laufen weiter.
/// </summary>
internal static class RestartManager
{
    private const int SessionKeyLength = 32;

    /// <exception cref="Win32Exception">Wenn Windows die Anfrage nicht ausführen konnte.</exception>
    public static void RequestShutdown(string executablePath)
    {
        ThrowOnError(RmStartSession(out var session, 0, new StringBuilder(SessionKeyLength + 1)));
        try
        {
            ThrowOnError(RmRegisterResources(session, 1, [executablePath], 0, IntPtr.Zero, 0, null));
            ThrowOnError(RmShutdown(session, 0, IntPtr.Zero));
        }
        finally
        {
            _ = RmEndSession(session);
        }
    }

    private static void ThrowOnError(int result)
    {
        if (result != 0)
        {
            throw new Win32Exception(result);
        }
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder sessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint session, uint fileCount, string[] files, uint applicationCount, IntPtr applications, uint serviceCount, string[]? services);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmShutdown(uint session, uint flags, IntPtr statusCallback);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);
}
