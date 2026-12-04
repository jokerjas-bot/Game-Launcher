using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace GameLauncher.App.Services;

/// <summary>Eintrag im Menü des Symbols. Ohne Aktion ist es eine Trennlinie.</summary>
public sealed record TrayMenuItem(string Text, Action? Action, bool IsEnabled = true)
{
    public static TrayMenuItem Separator { get; } = new("", null);
}

/// <summary>Symbol im Infobereich der Taskleiste.</summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8001; // WM_APP + 1
    private const int LeftButtonUp = 0x0202;
    private const int RightButtonUp = 0x0205;
    private const int BalloonClicked = 0x0405;

    private const uint Add = 0;
    private const uint Modify = 1;
    private const uint Delete = 2;

    private const uint HasMessage = 0x1;
    private const uint HasIcon = 0x2;
    private const uint HasTip = 0x4;
    private const uint HasInfo = 0x10;

    private const uint MenuSeparator = 0x800; // MF_SEPARATOR
    private const uint MenuGrayed = 0x1; // MF_GRAYED
    private const uint ReturnChoice = 0x0182; // TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON

    private const int SmallIconWidth = 49; // SM_CXSMICON

    private readonly HwndSource _window;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Func<IReadOnlyList<TrayMenuItem>> _createMenu;
    private readonly string _tip;
    private readonly IntPtr _icon;

    public TrayIcon(string tip, Func<IReadOnlyList<TrayMenuItem>> createMenu)
    {
        _tip = tip;
        _createMenu = createMenu;
        _icon = LoadIcon();
        UseDarkMenus();

        // Unsichtbares Hilfsfenster, das die Klicks auf das Symbol empfängt.
        _window = new HwndSource(new HwndSourceParameters("GameLauncherTray") { WindowStyle = 0, Width = 0, Height = 0 });
        _window.AddHook(OnMessage);
        AddIcon();
    }

    public event Action? Clicked;

    public void ShowBalloon(string title, string text)
    {
        var data = CreateData(HasInfo);
        data.InfoTitle = Shorten(title, 63);
        data.Info = Shorten(text, 255);
        ShellNotifyIcon(Modify, ref data);
    }

    public void Dispose()
    {
        var data = CreateData(0);
        ShellNotifyIcon(Delete, ref data);
        _window.Dispose();
        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
        }
    }

    private void AddIcon()
    {
        var data = CreateData(HasMessage | HasIcon | HasTip);
        data.CallbackMessage = CallbackMessage;
        data.Icon = _icon;
        data.Tip = _tip;
        ShellNotifyIcon(Add, ref data);
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == (int)_taskbarCreated)
        {
            AddIcon(); // Der Explorer wurde neu gestartet und kennt das Symbol nicht mehr.
        }
        else if (message == CallbackMessage)
        {
            handled = true;
            switch ((int)lParam)
            {
                case LeftButtonUp or BalloonClicked:
                    Clicked?.Invoke();
                    break;
                case RightButtonUp:
                    ShowMenu();
                    break;
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// Zeigt ein echtes Windows-Menü. Ein WPF-Menü verliert die Maus und schließt sich sofort wieder,
    /// sobald Windows das Feld mit den ausgeblendeten Symbolen zuklappt.
    /// </summary>
    private void ShowMenu()
    {
        var items = _createMenu();
        var menu = CreatePopupMenu();
        for (var i = 0; i < items.Count; i++)
        {
            var flags = items[i].Action is null ? MenuSeparator : items[i].IsEnabled ? 0 : MenuGrayed;
            AppendMenu(menu, flags, (nuint)(i + 1), items[i].Text.Replace("&", "&&"));
        }

        // Ohne Vordergrundfenster schlösse sich das Menü nicht, wenn man daneben klickt.
        SetForegroundWindow(_window.Handle);
        GetCursorPos(out var position);
        var choice = TrackPopupMenuEx(menu, ReturnChoice, position.X, position.Y, _window.Handle, IntPtr.Zero);
        PostMessage(_window.Handle, 0, IntPtr.Zero, IntPtr.Zero); // Von Microsoft so vorgesehen, sonst klemmt das nächste Öffnen.
        DestroyMenu(menu);

        if (choice > 0 && items[choice - 1].Action is { } action)
        {
            _window.Dispatcher.BeginInvoke(action);
        }
    }

    /// <summary>Dunkle Menüs wie im Explorer. Kennt Windows die Funktion nicht, bleiben sie hell.</summary>
    private static void UseDarkMenus()
    {
        try
        {
            _ = SetPreferredAppMode(2); // immer dunkel
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
        }
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Window = _window.Handle,
        Id = 1,
        Flags = flags,
        Tip = "",
        Info = "",
        InfoTitle = "",
    };

    private static IntPtr LoadIcon()
    {
        var size = GetSystemMetrics(SmallIconWidth);
        var icons = new IntPtr[1];
        _ = PrivateExtractIcons(Environment.ProcessPath!, 0, size, size, icons, null, 1, 0);
        return icons[0];
    }

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;

        public uint State;
        public uint StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;

        public uint Version;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;

        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point position);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(
        string file, int index, int width, int height, [Out] IntPtr[] icons, [Out] uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
