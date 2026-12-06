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

    /// <summary>Linker Trigger, zählt ab halber Tiefe als Druck.</summary>
    LeftTrigger,

    RightTrigger,
}

/// <summary>Ladestand des Controllers, so grob, wie XInput ihn meldet.</summary>
public enum PadBattery
{
    Unknown,
    Wired,
    Empty,
    Low,
    Medium,
    Full,
}

/// <summary>
/// Macht aus dem Zustand eines Controllers einzelne Tastendrücke. Richtungen wiederholen sich beim Festhalten
/// wie die Pfeiltasten einer Tastatur, damit lange Listen schnell zu durchblättern sind.
/// </summary>
public sealed class PadReader
{
    /// <summary>Ab dieser Auslenkung zählt der linke Stick als Richtung.</summary>
    public const short StickThreshold = 16000;

    /// <summary>Ab dieser Tiefe (0 bis 255) zählt ein Trigger als gedrückt.</summary>
    public const byte TriggerThreshold = 128;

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
    public IReadOnlyList<PadButton> Read(ushort buttons, short stickX, short stickY, TimeSpan now, byte leftTrigger = 0, byte rightTrigger = 0)
    {
        var down = Buttons.Where(b => (buttons & b.Mask) != 0).Select(b => b.Button).ToHashSet();
        if (leftTrigger >= TriggerThreshold)
        {
            down.Add(PadButton.LeftTrigger);
        }

        if (rightTrigger >= TriggerThreshold)
        {
            down.Add(PadButton.RightTrigger);
        }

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

        if (pressed.Where(Repeats).Cast<PadButton?>().FirstOrDefault() is { } direction)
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

    /// <summary>Richtungen und Trigger wiederholen sich beim Festhalten, alle anderen Tasten nicht.</summary>
    private static bool Repeats(PadButton button) =>
        button is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right or PadButton.LeftTrigger or PadButton.RightTrigger;
}

/// <summary>
/// Fragt Xbox-kompatible Controller über XInput ab. Mit <see cref="Start"/> steuert der Controller die Oberfläche.
/// Mit <see cref="Watch"/> achtet der Launcher im Hintergrund nur auf das Zurückholen per View und Menü;
/// solange ein Spiel läuft, ist die Abfrage ganz aus und greift nie in Spiele ein.
/// </summary>
public sealed class Gamepad : IDisposable
{
    private const int SlotCount = 4;
    private const uint Connected = 0;

    /// <summary>View und Menü zusammen, die Tastenkombination zum Zurückholen.</summary>
    private const ushort WakeCombo = 0x0010 | 0x0020;

    /// <summary>Die Abfrage leerer Anschlüsse ist bei XInput langsam und wird deshalb seltener wiederholt.</summary>
    private static readonly TimeSpan EmptySlotInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan BatteryInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(16);

    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(100);

    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _rumbleTimer = new();
    private readonly PadReader _reader = new();
    private readonly bool[] _slotConnected = new bool[SlotCount];
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private TimeSpan _nextSlotScan;
    private TimeSpan _nextBatteryCheck;
    private bool _available = true;
    private bool _isConnected;
    private bool _watching;
    private bool _comboHeld;
    private PadBattery _battery;

    public Gamepad()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = ActiveInterval };
        _timer.Tick += (_, _) => Poll();
        _rumbleTimer.Tick += (_, _) => StopRumble();
    }

    public event EventHandler<PadButton>? Pressed;

    /// <summary>Meldet, wenn ein Controller angeschlossen oder getrennt wird.</summary>
    public event EventHandler? ConnectionChanged;

    /// <summary>Im Hintergrund wurden View und Menü zusammen gedrückt.</summary>
    public event EventHandler? WakeRequested;

    public event EventHandler? BatteryChanged;

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (_isConnected != value)
            {
                _isConnected = value;
                _nextBatteryCheck = TimeSpan.Zero;
                ConnectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Ladestand des ersten verbundenen Controllers.</summary>
    public PadBattery Battery
    {
        get => _battery;
        private set
        {
            if (_battery != value)
            {
                _battery = value;
                BatteryChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Der Controller bedient die Oberfläche.</summary>
    public void Start() => Run(watching: false);

    /// <summary>Nur noch auf View und Menü zum Zurückholen achten, und das seltener.</summary>
    public void Watch() => Run(watching: true);

    public void Stop()
    {
        _timer.Stop();
        _reader.Reset();
        StopRumble();
    }

    public void Dispose() => Stop();

    /// <summary>Lässt alle verbundenen Controller kurz vibrieren. Stärken von 0 bis 65535.</summary>
    public void Rumble(Haptic haptic)
    {
        if (!_available || !_isConnected)
        {
            return;
        }

        SetVibration(haptic.LeftMotor, haptic.RightMotor);
        _rumbleTimer.Stop();
        _rumbleTimer.Interval = haptic.Duration;
        _rumbleTimer.Start();
    }

    private void Run(bool watching)
    {
        if (!_available || (_timer.IsEnabled && _watching == watching))
        {
            return;
        }

        if (_watching != watching)
        {
            _reader.Reset();
            _comboHeld = true; // eine schon gehaltene Kombination zählt erst nach dem Loslassen
        }

        _watching = watching;
        _timer.Interval = watching ? WatchInterval : ActiveInterval;
        _nextSlotScan = TimeSpan.Zero;
        _timer.Start();
    }

    private void StopRumble()
    {
        if (_rumbleTimer.IsEnabled)
        {
            _rumbleTimer.Stop();
            SetVibration(0, 0);
        }
    }

    private void SetVibration(ushort left, ushort right)
    {
        var vibration = new XInputVibration { LeftMotorSpeed = left, RightMotorSpeed = right };
        try
        {
            for (uint slot = 0; slot < SlotCount; slot++)
            {
                if (_slotConnected[slot])
                {
                    _ = XInputSetState(slot, ref vibration);
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _available = false;
        }
    }

    private void Poll()
    {
        var now = _clock.Elapsed;
        var scanEmpty = now >= _nextSlotScan;
        if (scanEmpty)
        {
            _nextSlotScan = now + EmptySlotInterval;
        }

        var combined = default(XInputGamepad);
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
                    var pad = state.Gamepad;
                    combined.Buttons |= pad.Buttons;
                    combined.LeftTrigger = Math.Max(combined.LeftTrigger, pad.LeftTrigger);
                    combined.RightTrigger = Math.Max(combined.RightTrigger, pad.RightTrigger);
                    combined.ThumbLX = Math.Abs((int)pad.ThumbLX) > Math.Abs((int)combined.ThumbLX) ? pad.ThumbLX : combined.ThumbLX;
                    combined.ThumbLY = Math.Abs((int)pad.ThumbLY) > Math.Abs((int)combined.ThumbLY) ? pad.ThumbLY : combined.ThumbLY;
                }
            }

            IsConnected = _slotConnected.Any(c => c);
            if (now >= _nextBatteryCheck)
            {
                _nextBatteryCheck = now + BatteryInterval;
                Battery = ReadBattery();
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            GameLauncher.Core.Services.Log.Error("XInput fehlt, der Konsolenmodus ist nur mit der Tastatur bedienbar", e);
            _available = false;
            Stop();
            return;
        }

        if (_watching)
        {
            var combo = (combined.Buttons & WakeCombo) == WakeCombo;
            if (combo && !_comboHeld)
            {
                WakeRequested?.Invoke(this, EventArgs.Empty);
            }

            _comboHeld = combo;
            return;
        }

        foreach (var button in _reader.Read(combined.Buttons, combined.ThumbLX, combined.ThumbLY, now, combined.LeftTrigger, combined.RightTrigger))
        {
            Pressed?.Invoke(this, button);
        }
    }

    private PadBattery ReadBattery()
    {
        var slot = Array.IndexOf(_slotConnected, true);
        if (slot < 0)
        {
            return PadBattery.Unknown;
        }

        try
        {
            if (XInputGetBatteryInformation((uint)slot, 0, out var info) != Connected)
            {
                return PadBattery.Unknown;
            }

            return ToBattery(info.BatteryType, info.BatteryLevel);
        }
        catch (EntryPointNotFoundException)
        {
            return PadBattery.Unknown;
        }
    }

    /// <summary>Übersetzt die Angaben von XInputGetBatteryInformation.</summary>
    public static PadBattery ToBattery(byte type, byte level) => type switch
    {
        0x01 => PadBattery.Wired,
        0x02 or 0x03 => level switch
        {
            0 => PadBattery.Empty,
            1 => PadBattery.Low,
            2 => PadBattery.Medium,
            _ => PadBattery.Full,
        },
        _ => PadBattery.Unknown,
    };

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

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputVibration
    {
        public ushort LeftMotorSpeed;
        public ushort RightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputBatteryInformation
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint userIndex, out XInputState state);

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputSetState(uint userIndex, ref XInputVibration vibration);

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetBatteryInformation(uint userIndex, byte deviceType, out XInputBatteryInformation information);
}

/// <summary>Ein kurzes Vibrieren. Der linke Motor brummt tief, der rechte surrt fein.</summary>
public readonly record struct Haptic(TimeSpan Duration, ushort LeftMotor, ushort RightMotor)
{
    /// <summary>Passendes Vibrieren zu einem Ton, oder null für die vielen kleinen Schritte ohne Vibration.</summary>
    public static Haptic? For(UiSound sound) => sound switch
    {
        UiSound.Launch => new(TimeSpan.FromMilliseconds(320), 26000, 18000),
        UiSound.FavoriteOn => new(TimeSpan.FromMilliseconds(70), 0, 16000),
        UiSound.Confirm => new(TimeSpan.FromMilliseconds(60), 0, 12000),
        _ => null,
    };
}
