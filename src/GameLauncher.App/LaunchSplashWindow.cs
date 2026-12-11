using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.App.Views;
using GameLauncher.Core.Services;

namespace GameLauncher.App;

/// <summary>
/// Eigenes Vollbildfenster für die Startanimation. Es nimmt nie den Fokus und liegt während des Starts über allem,
/// was Steam oder Anti-Cheat dazwischenschieben. Ist das Spielfenster vorn, legt es sich dahinter; beim Beenden
/// kommt es wieder nach oben und blendet mit der Schließanimation zur Bibliothek über.
/// </summary>
public sealed class LaunchSplashWindow : Window
{
    private static readonly IntPtr TopMost = new(-1);
    private static readonly IntPtr Bottom = new(1);

    private readonly MainViewModel _viewModel;
    private readonly Func<Window?> _host;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch _clock = new();
    private readonly Gamepad _gamepad = new();

    /// <summary>Fenster, die schon vor dem Start da waren, z. B. ein eigenes Overlay. Mit denen kämpft die Animation nicht.</summary>
    private readonly HashSet<IntPtr> _earlier = [];

    private SplashPolicy _policy = new();
    private SplashPlacement? _placement;
    private IntPtr _placedBehind;
    private IntPtr _gameProcess;
    private int _gameProcessId;
    private TimeSpan? _windowGoneSince;
    private int _raises;

    /// <summary>Höchstens so oft schiebt sich die Animation über ein Startfenster, das sich selbst nach oben holt.</summary>
    private const int MaxRaises = 20;

    /// <summary>So lange muss das Spielfenster fehlen, bevor das Spiel als geschlossen gilt.</summary>
    private static readonly TimeSpan WindowGoneTime = TimeSpan.FromSeconds(1.5);

    /// <param name="host">Das Launcher-Fenster; die Animation erscheint auf seinem Bildschirm.</param>
    public LaunchSplashWindow(MainViewModel viewModel, Func<Window?> host)
    {
        _viewModel = viewModel;
        _host = host;
        Title = "Game Launcher";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = new SolidColorBrush(Color.FromRgb(0x0C, 0x0F, 0x12));
        Content = new LaunchSplash { DataContext = viewModel };
        SourceInitialized += (_, _) =>
        {
            var handle = Handle;
            SetWindowLong(handle, ExStyle, GetWindowLong(handle, ExStyle) | NoActivate | ToolWindow);
        };

        _timer.Tick += (_, _) => Check();
        _gamepad.Pressed += (_, button) =>
        {
            // Ist der Konsolenmodus vorn, liest er den Controller selbst; sonst käme jeder Druck doppelt an.
            if (button is PadButton.B && _host() is not { IsActive: true })
            {
                _viewModel.SplashBackCommand.Execute(null);
            }
        };
        viewModel.PropertyChanged += OnModelChanged;
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.HasLaunchSplash) when _viewModel.HasLaunchSplash:
                Open();
                break;
            case nameof(MainViewModel.HasLaunchSplash):
                Conclude();
                break;
            case nameof(MainViewModel.LaunchSplashClosing) when _viewModel.HasLaunchSplash && _viewModel.LaunchSplashClosing:
                // Zurück nach oben: Die Bibliothek kommt darunter nach vorn und wird mit dem Ausblenden sichtbar.
                Log.Info("Startanimation: Schließanimation beginnt");
                _timer.Stop();
                _gamepad.Stop();
                ReleaseGameProcess();
                Place(SplashPlacement.Cover, force: true);
                Redraw();
                break;
            case nameof(MainViewModel.LaunchSplashClosing) when _viewModel.HasLaunchSplash:
                // Das Spiel hat sich nur neu gestartet: wieder auf sein Fenster warten.
                _policy = new SplashPolicy();
                _clock.Restart();
                _timer.Start();
                break;
        }
    }

    private void Open()
    {
        Log.Info($"Startanimation für {_viewModel.LaunchSplash?.Title}");
        _policy = new SplashPolicy();
        _placement = null;
        _placedBehind = IntPtr.Zero;
        _raises = 0;
        ReleaseGameProcess();
        _clock.Restart();
        _earlier.Clear();
        EnumWindows((window, _) =>
        {
            _earlier.Add(window);
            return true;
        }, IntPtr.Zero);

        new WindowInteropHelper(this).EnsureHandle();
        CoverHostScreen();
        Place(SplashPlacement.Cover, force: true);
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Start();
    }

    private void Conclude()
    {
        _timer.Stop();
        _gamepad.Stop();
        _clock.Reset();
        ReleaseGameProcess();
        Hide();
        Log.Info("Startanimation ausgeblendet");
    }

    private void Check()
    {
        if (_gameProcessId != 0 && (HasGameExited() || IsGameWindowGone()))
        {
            Log.Info($"Startanimation: Spiel {_gameProcessId} geschlossen");
            ReleaseGameProcess();
            _viewModel.NoteGameWindowClosed();
            return;
        }

        Place(_policy.Decide(_clock.Elapsed, Observe(), _viewModel.LaunchSplashReady));
        if (_policy.GameProcessId is { } id && id != _gameProcessId)
        {
            WatchGameProcess(id);
        }
    }

    /// <param name="force">Auch ohne Änderung neu einreihen, z. B. beim Öffnen und für die Schließanimation.</param>
    private void Place(SplashPlacement placement, bool force = false)
    {
        var handle = Handle;

        // Arbeitet der Nutzer mit etwas anderem, rutscht die Animation nur ganz nach unten. Am Fenster vorbei
        // ein- und ausblenden verwirrt WPF; danach zeichnete es das Fenster nicht mehr neu.
        if (placement == SplashPlacement.Hidden)
        {
            placement = SplashPlacement.Bottom;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (placement != _placement)
        {
            Log.Info($"Startanimation: {_placement?.ToString() ?? "neu"} -> {placement}");
        }

        // Nur bei einer Änderung neu einreihen. Ständiges Nach-oben-Holen ließe andere Fenster mit "immer oben",
        // etwa ein Overlay, flackern.
        var gameWindow = _policy.GameWindow;
        var move = force || placement != _placement
            || (placement == SplashPlacement.BehindGame && gameWindow != _placedBehind)
            || (placement == SplashPlacement.Cover && IsCoveredByLauncherWindow(handle));
        if (move)
        {
            var after = placement switch
            {
                SplashPlacement.Cover => TopMost,
                SplashPlacement.Front => IntPtr.Zero, // oben unter den normalen Fenstern, über dem Konsolenmodus
                SplashPlacement.BehindGame when gameWindow != IntPtr.Zero => gameWindow,
                _ => Bottom,
            };

            // Hinter das Spiel einreihen nimmt dem Fenster zugleich den Platz ganz oben.
            SetWindowPos(handle, after, 0, 0, 0, 0, NoMove | NoSize | NoActivateFlag | NoOwnerZOrder);
            _placedBehind = placement == SplashPlacement.BehindGame ? gameWindow : IntPtr.Zero;
        }

        if (placement != _placement)
        {
            // Solange das Spiel noch nicht da ist, blendet B die Animation aus; danach gehört der Controller dem Spiel.
            if (placement == SplashPlacement.Cover && !_viewModel.LaunchSplashClosing)
            {
                _gamepad.Start();
            }
            else
            {
                _gamepad.Stop();
            }

            // Hinter dem Spiel genügt ein ruhigerer Blick auf die Fenster.
            _timer.Interval = TimeSpan.FromMilliseconds(placement == SplashPlacement.Cover ? 250 : 500);
        }

        _placement = placement;
    }

    /// <summary>
    /// Ob sich ein Startfenster über die Animation geschoben hat, z. B. das Easy-Anti-Cheat-Fenster, das selbst
    /// "immer oben" ist. Das zählt nur für Anti-Cheat und Starter von Steam oder aus dem Spielordner. Fremde Fenster mit
    /// "immer oben", etwa ein Bildschirmzeit-Balken, bleiben unangetastet, sonst flackern beide im Wechsel. Weil sich
    /// manche Startfenster ständig selbst nach oben holen, hört die Animation nach einigen Versuchen damit auf.
    /// </summary>
    private bool IsCoveredByLauncherWindow(IntPtr handle)
    {
        if (_raises >= MaxRaises)
        {
            return false;
        }

        var steps = 0;
        for (var window = GetWindow(handle, PreviousWindow); window != IntPtr.Zero && steps++ < 64; window = GetWindow(window, PreviousWindow))
        {
            if (_earlier.Contains(window) || !IsWindowVisible(window) || IsIconic(window) || ScreenShare(window) <= 0)
            {
                continue;
            }

            GetWindowThreadProcessId(window, out var processId);
            if (processId == Environment.ProcessId)
            {
                continue;
            }

            var name = NameOf(processId);
            var starter = name is { Length: > 0 } && SplashPolicy.IsHelper(name)
                || (ScreenShare(window) < SplashPolicy.GameShare && IsInGameFolder(processId));
            if (starter)
            {
                _raises++;
                return true;
            }
        }

        return false;
    }

    /// <summary>Ob das Programm im Ordner des startenden Spiels liegt. Geschützte Programme verraten ihren Pfad nicht.</summary>
    private bool IsInGameFolder(uint processId, bool unknownCounts = false)
    {
        if (_viewModel.LaunchSplash?.Game is not { } game || string.IsNullOrEmpty(game.InstallDirectory))
        {
            return unknownCounts;
        }

        if (ProcessPath(processId) is not { } path)
        {
            return unknownCounts;
        }

        var folder = System.IO.Path.TrimEndingDirectorySeparator(game.InstallDirectory) + System.IO.Path.DirectorySeparatorChar;
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            || game.ProcessNames.Contains(System.IO.Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
    }

    private static string? ProcessPath(uint processId)
    {
        var process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new char[1024];
            var length = (uint)buffer.Length;
            return QueryFullProcessImageName(process, 0, buffer, ref length) ? new string(buffer, 0, (int)length) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private void Redraw() => RedrawAll();

    /// <summary>
    /// Zeichnet alle Fenster des Launchers neu. Nach einem Vollbildspiel zeigt WPF sonst manchmal ein altes Bild,
    /// bis man etwas anklickt, und die Animation bleibt unsichtbar.
    /// </summary>
    public static void RedrawAll()
    {
        foreach (Window window in Application.Current.Windows)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero || !window.IsVisible)
            {
                continue;
            }

            window.InvalidateVisual();
            (window.Content as UIElement)?.InvalidateVisual();
            RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, RedrawInvalidate | RedrawAllChildren | RedrawFrame | RedrawUpdateNow);
        }
    }

    /// <summary>Merkt sich den Spielprozess, um sein Ende sofort zu sehen und nicht erst bei der nächsten Prüfung.</summary>
    private void WatchGameProcess(int processId)
    {
        ReleaseGameProcess();
        _gameProcessId = processId;
        _gameProcess = OpenProcess(Synchronize, false, (uint)processId);
        Log.Info($"Startanimation: Spielfenster erkannt, Prozess {processId} ({NameOf((uint)processId) ?? "geschützt"})");
    }

    private bool HasGameExited()
    {
        if (_gameProcess != IntPtr.Zero)
        {
            return WaitForSingleObject(_gameProcess, 0) == 0;
        }

        // Geschützte Spiele geben kein Handle her; dann zählt, ob der Prozess noch in der Liste steht.
        try
        {
            using var process = Process.GetProcessById(_gameProcessId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Manche Spiele schließen ihr Fenster sofort, der Prozess läuft aber noch viele Sekunden weiter, z. B. Rocket
    /// League mit Easy Anti-Cheat. Für den Nutzer ist das Spiel dann schon zu. Ein minimiertes Spielfenster zählt als
    /// noch da, ebenso ein Fenster, das das Spiel nur kurz neu anlegt.
    /// </summary>
    private bool IsGameWindowGone()
    {
        var present = false;
        var processId = (uint)_gameProcessId;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == processId && IsWindowVisible(window) && (IsIconic(window) || ScreenShare(window) >= SplashPolicy.GameShare))
            {
                present = true;
                return false;
            }

            return true;
        }, IntPtr.Zero);

        if (present)
        {
            _windowGoneSince = null;
            return false;
        }

        _windowGoneSince ??= _clock.Elapsed;
        return _clock.Elapsed - _windowGoneSince >= WindowGoneTime;
    }

    private void ReleaseGameProcess()
    {
        _windowGoneSince = null;
        if (_gameProcess != IntPtr.Zero)
        {
            CloseHandle(_gameProcess);
        }

        _gameProcess = IntPtr.Zero;
        _gameProcessId = 0;
    }

    /// <summary>Das Fenster bedeckt den Bildschirm, auf dem der Launcher gerade ist.</summary>
    private void CoverHostScreen()
    {
        var host = _host() is { } window ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
        var monitor = host != IntPtr.Zero ? MonitorFromWindow(host, MonitorDefaultToNearest) : MonitorFromPoint(default, MonitorDefaultToPrimary);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfo(monitor, ref info))
        {
            var r = info.Monitor;
            SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, NoZOrder | NoActivateFlag);
        }
    }

    /// <summary>Beschreibt das vordere Fenster für <see cref="SplashPolicy"/>.</summary>
    private SplashObservation Observe()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || IsIconic(window) || !IsWindowVisible(window))
        {
            return new SplashObservation(IntPtr.Zero, 0, null, 0);
        }

        GetWindowThreadProcessId(window, out var processId);
        var own = processId == Environment.ProcessId;

        // Ist das Spiel gefunden, genügt die Prozessnummer; Name und Größe kosten dann nur Zeit.
        if (_policy.GameProcessId is not null)
        {
            return new SplashObservation(window, (int)processId, null, 0, own, window == Handle);
        }

        // Geschützte Spiele verraten Namen und Pfad nicht; dann entscheidet die Größe.
        var share = ScreenShare(window);
        var gameProcess = share < SplashPolicy.GameShare || own || IsInGameFolder(processId, unknownCounts: true);
        return new SplashObservation(window, (int)processId, NameOf(processId) ?? "", share, own, window == Handle, gameProcess);
    }

    private static string? NameOf(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static double ScreenShare(IntPtr window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(window, out var rect) || !GetMonitorInfo(MonitorFromWindow(window, MonitorDefaultToNearest), ref info))
        {
            return 0;
        }

        var screen = info.Monitor;
        double width = Math.Max(0, Math.Min(rect.Right, screen.Right) - Math.Max(rect.Left, screen.Left));
        double height = Math.Max(0, Math.Min(rect.Bottom, screen.Bottom) - Math.Max(rect.Top, screen.Top));
        double area = (screen.Right - screen.Left) * (double)(screen.Bottom - screen.Top);
        return area <= 0 ? 0 : width * height / area;
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        ReleaseGameProcess();
        _gamepad.Dispose();
        _viewModel.PropertyChanged -= OnModelChanged;
        base.OnClosed(e);
    }

    private const int ExStyle = -20;
    private const uint PreviousWindow = 3;
    private const uint Synchronize = 0x00100000;
    private const uint QueryLimitedInformation = 0x1000;
    private const int NoActivate = 0x08000000;
    private const int ToolWindow = 0x80;
    private const uint NoSize = 0x1;
    private const uint NoMove = 0x2;
    private const uint NoZOrder = 0x4;
    private const uint NoActivateFlag = 0x10;
    private const uint NoOwnerZOrder = 0x200;
    private const uint MonitorDefaultToPrimary = 1;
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    private const uint RedrawInvalidate = 0x1;
    private const uint RedrawUpdateNow = 0x100;
    private const uint RedrawAllChildren = 0x80;
    private const uint RedrawFrame = 0x400;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr window, IntPtr updateRect, IntPtr updateRegion, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] path, ref uint length);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point32 point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }
}
