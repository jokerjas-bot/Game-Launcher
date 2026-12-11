using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using GameLauncher.Core.Services;

namespace GameLauncher.App.Services;

/// <summary>
/// Bricht die Abfrage der Windows-Firewall ab, die beim ersten Start vieler Spiele nach eingehenden Verbindungen
/// fragt und zum Zulassen den Admin-PIN will. "Abbrechen" ist die vorsichtige Antwort: Windows sperrt dann nur
/// eingehende Verbindungen in öffentlichen Netzen, online spielen geht weiter. Der Launcher sieht nur nach, solange
/// ein Spiel startet oder läuft, und nur, wenn es in den Einstellungen eingeschaltet ist.
/// </summary>
public sealed class FirewallPromptCloser : IDisposable
{
    private readonly Func<bool> _isActive;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly HashSet<IntPtr> _cancelled = [];

    /// <param name="isActive">Ein Spiel startet oder läuft und die Einstellung ist an.</param>
    public FirewallPromptCloser(Func<bool> isActive)
    {
        _isActive = isActive;
        _timer.Tick += (_, _) => Check();
    }

    public void Start() => _timer.Start();

    public void Dispose() => _timer.Stop();

    // UAC-Abfragen bleiben bewusst unangetastet: Sie liegen auf dem geschützten Desktop, und meist installiert ein Spiel
    // damit sein Anti-Cheat. Ein automatisches "Nein" ließe z. B. THE FINALS nie starten.

    /// <summary>Ob ein Dialog die Firewall-Abfrage ist, an Titel und Text erkannt, auf Deutsch und Englisch.</summary>
    public static bool IsFirewallPrompt(string className, string title, IEnumerable<string> texts) =>
        className == "#32770"
        && (title.Contains("Sicherheitswarnung", StringComparison.OrdinalIgnoreCase) || title.Contains("Security Alert", StringComparison.OrdinalIgnoreCase))
        && texts.Any(text => text.Contains("Firewall", StringComparison.OrdinalIgnoreCase));

    private void Check()
    {
        if (!_isActive())
        {
            _cancelled.Clear();
            return;
        }

        var firewall = new List<IntPtr>();
        EnumWindows((window, _) =>
        {
            if (!_cancelled.Contains(window) && IsWindowVisible(window) && IsFirewallPrompt(ClassOf(window), TextOf(window), ChildTexts(window)))
            {
                firewall.Add(window);
            }

            return true;
        }, IntPtr.Zero);

        foreach (var prompt in firewall)
        {
            // Wie ein Klick auf "Abbrechen". Läuft der Dialog mit höheren Rechten, lässt Windows das nicht zu.
            var sent = PostMessage(prompt, WmCommand, new IntPtr(IdCancel), IntPtr.Zero);
            _cancelled.Add(prompt);
            Log.Info(sent ? "Firewall-Abfrage eines Spiels abgebrochen" : "Firewall-Abfrage ließ sich nicht abbrechen");
        }
    }

    private static List<string> ChildTexts(IntPtr window)
    {
        var texts = new List<string>();
        EnumChildWindows(window, (child, _) =>
        {
            if (TextOf(child) is { Length: > 0 } text)
            {
                texts.Add(text);
            }

            return true;
        }, IntPtr.Zero);
        return texts;
    }

    private static string ClassOf(IntPtr window)
    {
        var name = new StringBuilder(64);
        return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    private static string TextOf(IntPtr window)
    {
        var text = new StringBuilder(512);
        return GetWindowText(window, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    private const uint WmCommand = 0x0111;
    private const int IdCancel = 2;

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
