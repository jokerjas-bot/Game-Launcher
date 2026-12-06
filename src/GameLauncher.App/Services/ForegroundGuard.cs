using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace GameLauncher.App.Services;

/// <summary>Was gerade statt des Launchers vorn ist.</summary>
/// <param name="GameActive">Ein Spiel startet, läuft oder wird beendet.</param>
/// <param name="ProcessName">Programm des vorderen Fensters ohne ".exe", null ohne vorderes Fenster.</param>
/// <param name="WindowClass">Fensterklasse, um den leeren Desktop von Explorer-Fenstern zu unterscheiden.</param>
/// <param name="IsFullscreen">Das Fenster bedeckt den ganzen Bildschirm, z. B. ein Spiel oder ein Video.</param>
/// <param name="IsOwnProcess">Ein anderes Fenster des Launchers selbst.</param>
public readonly record struct ForegroundSituation(
    bool GameActive,
    string? ProcessName,
    string? WindowClass = null,
    bool IsFullscreen = false,
    bool IsOwnProcess = false);

/// <summary>
/// Entscheidet, wann der Konsolenmodus sich wieder nach vorn holt. Wie eine Konsole bleibt er vorn, wenn sich
/// ein anderes Programm davorschiebt, etwa ein Store-Client oder eine Update-Meldung. Er bleibt aber hinten,
/// wenn der Nutzer selbst gewechselt hat oder ein Spiel läuft. Die Zeit kommt von außen, damit sich das prüfen lässt.
/// </summary>
public sealed class ForegroundPolicy
{
    /// <summary>So lange darf ein anderes Fenster vorn sein, bevor der Launcher es zurückholt.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(1.5);

    /// <summary>Abstand zwischen zwei Versuchen, falls Windows den ersten abweist.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Drängt sich dasselbe Programm immer wieder davor, gibt der Launcher nach so vielen Versuchen auf,
    /// statt mit ihm um den Vordergrund zu kämpfen. Vielleicht ist es doch ein Spiel, das er nicht kennt.
    /// </summary>
    public const int MaxAttempts = 3;

    /// <summary>Bleibt der Launcher so lange vorn, zählen frühere Versuche nicht mehr.</summary>
    public static readonly TimeSpan CalmPeriod = TimeSpan.FromSeconds(30);

    /// <summary>Startmenü, Suche, Taskleiste und Overlays gehören dem Nutzer. Dorthin wechselt kein Programm von selbst.</summary>
    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "StartMenuExperienceHost", "SearchHost", "SearchApp", "SearchUI", "ShellExperienceHost", "ShellHost",
        "GameBar", "GameBarFTServer", "XboxGameBarWidgets", "Taskmgr", "LockApp", "ScreenClippingHost", "SnippingTool",
        "TextInputHost",
    };

    /// <summary>Der leere Desktop. Dort landet der Fokus, wenn sich ein Fenster schließt; gewählt hat ihn niemand.</summary>
    private static readonly HashSet<string> DesktopClasses = new(StringComparer.Ordinal) { "Progman", "WorkerW" };

    private TimeSpan? _lostAt;
    private TimeSpan _nextAttempt;
    private TimeSpan? _activeSince;
    private int _attempts;
    private bool _reclaiming;

    /// <summary>Der Nutzer hat selbst gewechselt; bis er zurückkommt, bleibt der Launcher hinten.</summary>
    public bool UserLeft { get; private set; }

    /// <summary>Der Launcher hat den Vordergrund verloren.</summary>
    /// <param name="byUser">Mausklick, Alt+Tab, Windows-Taste oder Minimieren war im Spiel.</param>
    public void OnDeactivated(TimeSpan now, bool byUser)
    {
        _lostAt = now;
        _activeSince = null;
        _nextAttempt = now + Grace;
        UserLeft |= byUser;
    }

    /// <summary>Der Launcher ist wieder vorn. Kam der Nutzer selbst zurück, beginnt alles von vorn.</summary>
    public void OnActivated(TimeSpan now)
    {
        _lostAt = null;
        _activeSince = now;
        if (!_reclaiming)
        {
            UserLeft = false;
            _attempts = 0;
        }

        _reclaiming = false;
    }

    /// <summary>Z. B. "Zum Windows-Desktop" im Menü.</summary>
    public void LeaveByUser() => UserLeft = true;

    /// <summary>Wird regelmäßig gefragt, solange der Launcher läuft.</summary>
    /// <returns>Ob der Launcher sich jetzt nach vorn holen soll.</returns>
    public bool ShouldReclaim(TimeSpan now, ForegroundSituation situation)
    {
        if (_lostAt is null)
        {
            if (_activeSince is { } since && now - since >= CalmPeriod)
            {
                _attempts = 0;
            }

            return false;
        }

        if (IsChosenByUser(situation))
        {
            UserLeft = true;
        }

        // Der Desktop bedeckt zwar den ganzen Bildschirm, ist aber kein Vollbildprogramm.
        var fullscreen = situation.IsFullscreen && !IsDesktop(situation);
        if (UserLeft || situation.GameActive || situation.IsOwnProcess || situation.ProcessName is null
            || fullscreen || _attempts >= MaxAttempts || now < _nextAttempt)
        {
            return false;
        }

        _attempts++;
        _nextAttempt = now + RetryInterval;
        _reclaiming = true;
        return true;
    }

    private static bool IsChosenByUser(ForegroundSituation situation) =>
        situation.ProcessName is { } name && ShellProcesses.Contains(name) && !IsDesktop(situation);

    private static bool IsDesktop(ForegroundSituation situation) =>
        situation.WindowClass is { } windowClass && DesktopClasses.Contains(windowClass);
}

/// <summary>
/// Setzt <see cref="ForegroundPolicy"/> für ein Fenster um: merkt sich, wie es den Vordergrund verloren hat,
/// schaut zweimal pro Sekunde nach und holt es notfalls mit dem Wissen von Windows wieder nach vorn.
/// </summary>
public sealed class ForegroundGuard : IDisposable
{
    private readonly Window _window;
    private readonly Func<bool> _isGameActive;
    private readonly Func<bool> _isEnabled;
    private readonly ForegroundPolicy _policy = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <param name="isEnabled">Einstellung "Im Vordergrund halten"; ist sie aus, holt sich das Fenster nie selbst zurück.</param>
    public ForegroundGuard(Window window, Func<bool> isGameActive, Func<bool> isEnabled)
    {
        _window = window;
        _isGameActive = isGameActive;
        _isEnabled = isEnabled;
        _timer.Tick += (_, _) => Check();
        window.Activated += (_, _) => _policy.OnActivated(_clock.Elapsed);
        window.Deactivated += (_, _) => _policy.OnDeactivated(_clock.Elapsed, IsUserSwitching() || window.WindowState == WindowState.Minimized);
        window.StateChanged += (_, _) =>
        {
            if (window.WindowState == WindowState.Minimized)
            {
                _policy.LeaveByUser();
            }
        };
    }

    /// <summary>Wird nach jeder Prüfung gemeldet, damit das Fenster z. B. die Controller-Abfrage anpassen kann.</summary>
    public event EventHandler? Checked;

    public bool UserLeft => _policy.UserLeft;

    public void Start() => _timer.Start();

    public void LeaveByUser() => _policy.LeaveByUser();

    public void Dispose() => _timer.Stop();

    /// <summary>Holt ein Fenster auch dann nach vorn, wenn Windows einem Hintergrundprogramm das sonst verweigert.</summary>
    public static void ForceToFront(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Maximized;
        }

        // Windows gibt den Vordergrund nur ab, wenn der Wunsch aus dem Eingabestrom des vorderen Fensters kommt.
        // Dafür hängt sich der Launcher kurz an dessen Eingabe an.
        // Nie an ein hängendes Fenster anhängen, etwa ein Spiel, das sich gerade beendet: Sonst hängt der Launcher mit.
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero || IsHungAppWindow(foreground) ? 0 : GetWindowThreadProcessId(foreground, out _);
        var ownThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != ownThread && AttachThreadInput(ownThread, foregroundThread, true);
        try
        {
            BringWindowToTop(handle);
            SetForegroundWindow(handle);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(ownThread, foregroundThread, false);
            }
        }

        window.Topmost = true;
        window.Topmost = false;
        window.Activate();
    }

    private void Check()
    {
        if (!_window.IsActive && _window.IsVisible && _isEnabled() && _policy.ShouldReclaim(_clock.Elapsed, Describe(_isGameActive())))
        {
            ForceToFront(_window);
        }
        else if (_window.IsActive)
        {
            _policy.ShouldReclaim(_clock.Elapsed, new ForegroundSituation(false, null));
        }

        Checked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Beschreibt das vordere Fenster für <see cref="ForegroundPolicy"/>.</summary>
    private static ForegroundSituation Describe(bool gameActive)
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero)
        {
            return new ForegroundSituation(gameActive, null);
        }

        GetWindowThreadProcessId(handle, out var processId);
        string? name = null;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            name = process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Das Programm ist schon wieder weg oder geschützt; dann gilt es als unbekanntes Programm.
            name = "";
        }

        var className = new StringBuilder(256);
        _ = GetClassName(handle, className, className.Capacity);
        return new ForegroundSituation(gameActive, name, className.ToString(), IsFullscreen(handle), processId == Environment.ProcessId);
    }

    private static bool IsFullscreen(IntPtr handle)
    {
        var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(handle, out var window) || !GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        var screen = info.Monitor;
        return window.Left <= screen.Left && window.Top <= screen.Top && window.Right >= screen.Right && window.Bottom >= screen.Bottom;
    }

    /// <summary>
    /// Ob gerade eine Maustaste, Alt, Strg oder die Windows-Taste gedrückt ist. Genau so wechselt ein Mensch das Fenster;
    /// ein Programm, das sich davorschiebt, drückt keine Tasten.
    /// </summary>
    private static bool IsUserSwitching()
    {
        int[] keys = [0x01, 0x02, 0x04, 0x05, 0x06, 0x11, 0x12, 0x5B, 0x5C];
        return keys.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0);
    }

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsHungAppWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);
}
