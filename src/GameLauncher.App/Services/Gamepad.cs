using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace GameLauncher.App.Services;

/// <summary>Tasten, auf die der Konsolenmodus reagiert. Die Namen folgen dem Xbox-Controller.</summary>
public enum PadButton
{
    Up,
    Down,
    Left,
    Right,
    A,
    B,
    X,
    Y,
    LeftShoulder,
    RightShoulder,
    Menu,
    View,
}

/// <summary>
/// Macht aus dem Zustand eines Controllers einzelne Tastendrücke. Richtungen wiederholen sich beim Festhalten
/// wie die Pfeiltasten einer Tastatur, damit lange Listen schnell zu durchblättern sind.
/// </summary>
public sealed class PadReader
{
    /// <summary>Ab dieser Auslenkung zählt der linke Stick als Richtung.</summary>
    public const short StickThreshold = 16000;

    public static readonly TimeSpan FirstRepeat = TimeSpan.FromMilliseconds(400);

    public static readonly TimeSpan NextRepeat = TimeSpan.FromMilliseconds(110);

    private static readonly (ushort Mask, PadButton Button)[] Buttons =
    [
        (0x0001, PadButton.Up), (0x0002, PadButton.Down), (0x0004, PadButton.Left), (0x0008, PadButton.Right),
        (0x0010, PadButton.Menu), (0x0020, PadButton.View), (0x0100, PadButton.LeftShoulder), (0x0200, PadButton.RightShoulder),
        (0x1000, PadButton.A), (0x2000, PadButton.B), (0x4000, PadButton.X), (0x8000, PadButton.Y),
    ];

    private readonly HashSet<PadButton> _held = [];
    private PadButton? _repeating;
    private TimeSpan _nextRepeatAt;

    /// <summary>Liefert die seit dem letzten Aufruf neu gedrückten oder wiederholten Tasten.</summary>
    /// <param name="buttons">Tastenmaske im Format von XInput.</param>
    public IReadOnlyList<PadButton> Read(ushort buttons, short stickX, short stickY, TimeSpan now)
    {
        var down = Buttons.Where(b => (buttons & b.Mask) != 0).Select(b => b.Button).ToHashSet();
        if (stickX <= -StickThreshold)
        {
            down.Add(PadButton.Left);
        }
        else if (stickX >= StickThreshold)
        {
            down.Add(PadButton.Right);
        }

        if (stickY >= StickThreshold)
        {
            down.Add(PadButton.Up);
        }
        else if (stickY <= -StickThreshold)
        {
            down.Add(PadButton.Down);
        }

        var pressed = down.Where(b => !_held.Contains(b)).OrderBy(b => b).ToList();
        _held.Clear();
        _held.UnionWith(down);

        if (pressed.Where(IsDirection).Cast<PadButton?>().FirstOrDefault() is { } direction)
        {
            _repeating = direction;
            _nextRepeatAt = now + FirstRepeat;
        }
        else if (_repeating is { } held && down.Contains(held))
        {
            if (now >= _nextRepeatAt)
            {
                pressed.Add(held);
                _nextRepeatAt = now + NextRepeat;
            }
        }
        else
        {
            _repeating = null;
        }

        return pressed;
    }

    /// <summary>Vergisst gehaltene Tasten, z. B. wenn das Fenster den Fokus verloren hat.</summary>
    public void Reset()
    {
        _held.Clear();
        _repeating = null;
    }

    private static bool IsDirection(PadButton button) => button is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right;
}

/// <summary>
/// Fragt Xbox-kompatible Controller über XInput ab. Läuft nur, solange <see cref="Start"/> gilt;
/// der Konsolenmodus hält die Abfrage an, sobald ein Spiel im Vordergrund ist, und greift nie in Spiele ein.
/// </summary>
public sealed class Gamepad : IDisposable
{
    private const int SlotCount = 4;
    private const uint Connected = 0;

    /// <summary>Die Abfrage leerer Anschlüsse ist bei XInput langsam und wird deshalb seltener wiederholt.</summary>
    private static readonly TimeSpan EmptySlotInterval = TimeSpan.FromSeconds(2);

    private readonly DispatcherTimer _timer;
    private readonly PadReader _reader = new();
    private readonly bool[] _slotConnected = new bool[SlotCount];
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private TimeSpan _nextSlotScan;
    private bool _available = true;
    private bool _isConnected;

    public Gamepad()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Poll();
    }

    public event EventHandler<PadButton>? Pressed;

    /// <summary>Meldet, wenn ein Controller angeschlossen oder getrennt wird.</summary>
    public event EventHandler? ConnectionChanged;

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (_isConnected != value)
            {
                _isConnected = value;
                ConnectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Start()
    {
        if (_available)
        {
            _nextSlotScan = TimeSpan.Zero;
            _timer.Start();
        }
    }

    public void Stop()
    {
        _timer.Stop();
        _reader.Reset();
    }

    public void Dispose() => Stop();

    private void Poll()
    {
        var now = _clock.Elapsed;
        var scanEmpty = now >= _nextSlotScan;
        if (scanEmpty)
        {
            _nextSlotScan = now + EmptySlotInterval;
        }

        ushort buttons = 0;
        short stickX = 0, stickY = 0;
        try
        {
            for (uint slot = 0; slot < SlotCount; slot++)
            {
                if (!_slotConnected[slot] && !scanEmpty)
                {
                    continue;
                }

                _slotConnected[slot] = XInputGetState(slot, out var state) == Connected;
                if (_slotConnected[slot])
                {
                    // Mehrere Controller bedienen gemeinsam, wie auf einer Konsole im Hauptmenü.
                    buttons |= state.Gamepad.Buttons;
                    stickX = Math.Abs((int)state.Gamepad.ThumbLX) > Math.Abs((int)stickX) ? state.Gamepad.ThumbLX : stickX;
                    stickY = Math.Abs((int)state.Gamepad.ThumbLY) > Math.Abs((int)stickY) ? state.Gamepad.ThumbLY : stickY;
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            GameLauncher.Core.Services.Log.Error("XInput fehlt, der Konsolenmodus ist nur mit der Tastatur bedienbar", e);
            _available = false;
            Stop();
            return;
        }

        IsConnected = _slotConnected.Any(c => c);
        foreach (var button in _reader.Read(buttons, stickX, stickY, now))
        {
            Pressed?.Invoke(this, button);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint userIndex, out XInputState state);
}
