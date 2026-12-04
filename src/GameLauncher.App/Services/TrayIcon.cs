using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace GameLauncher.App.Services;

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

    private const int SmallIconWidth = 49; // SM_CXSMICON

    private readonly HwndSource _window;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Func<ContextMenu> _createMenu;
    private readonly string _tip;
    private readonly IntPtr _icon;

    public TrayIcon(string tip, Func<ContextMenu> createMenu)
    {
        _tip = tip;
        _createMenu = createMenu;
        _icon = LoadIcon();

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

    private void ShowMenu()
    {
        var menu = _createMenu();
        menu.Placement = PlacementMode.MousePoint;

        // Ohne Vordergrundfenster schlösse sich das Menü nicht, wenn man daneben klickt.
        SetForegroundWindow(_window.Handle);
        menu.IsOpen = true;
        if (PresentationSource.FromVisual(menu) is HwndSource source)
        {
            SetForegroundWindow(source.Handle);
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

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(
        string file, int index, int width, int height, [Out] IntPtr[] icons, [Out] uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
