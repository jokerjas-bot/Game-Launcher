using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.App.Views;

namespace GameLauncher.App;

/// <summary>
/// Vollbildfenster des Konsolenmodus. Wie eine Konsole bleibt es vorn: Schiebt sich ein anderes Programm davor,
/// holt es sich den Vordergrund zurück, außer der Nutzer hat selbst gewechselt oder ein Spiel läuft.
/// Der Controller steuert es nur, solange es vorn ist; im Hintergrund holen View und Menü zusammen es zurück.
/// </summary>
public sealed class ConsoleWindow : Window, ILauncherWindow
{
    /// <summary>Erst eine echte Bewegung der Maus holt den Zeiger zurück, kein Zittern auf dem Tisch.</summary>
    private const double MouseWakeDistance = 6;

    private readonly MainViewModel _viewModel;
    private readonly ConsoleView _view;
    private readonly Gamepad _gamepad = new();
    private readonly ForegroundGuard _guard;
    private Point? _hiddenAt;
    private bool _announceController;

    public ConsoleWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        Title = "Game Launcher";
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        Background = (Brush)FindResource("Background");

        _view = new ConsoleView { DataContext = viewModel };
        Content = _view;
        _view.CloseRequested += (_, _) => Close();
        _view.DesktopRequested += (_, _) => GoToDesktop();
        _view.RumbleRequested += (_, haptic) => _gamepad.Rumble(haptic);
        _view.SetControllerConnected(false);

        _guard = new ForegroundGuard(this, () => _viewModel.IsAnyGameActive, () => _viewModel.ConsoleKeepInFront);
        _guard.Checked += (_, _) =>
        {
            _announceController = true; // Der erste Fund beim Start ist keine Meldung wert.
            UpdateBackgroundPad();
        };

        _gamepad.Pressed += OnPadPressed;
        _gamepad.ConnectionChanged += (_, _) => OnConnectionChanged();
        _gamepad.BatteryChanged += (_, _) => OnBatteryChanged();
        _gamepad.WakeRequested += (_, _) =>
        {
            if (!_viewModel.IsAnyGameActive)
            {
                BringToFront();
            }
        };
        _viewModel.GameEnded += OnGameEnded;
        Activated += (_, _) => _gamepad.Start();
        Deactivated += (_, _) => UpdateBackgroundPad();
        Loaded += (_, _) =>
        {
            _view.Focus();
            _guard.Start();
        };
    }

    public void BringToFront()
    {
        ForegroundGuard.ForceToFront(this);
        _view.Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        HideCursor();
        if (_view.NoteInput())
        {
            e.Handled = true; // Die Taste weckt nur den Ruhebildschirm.
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_hiddenAt is null)
        {
            _view.NoteInput();
        }
        else if ((e.GetPosition(this) - _hiddenAt.Value).Length > MouseWakeDistance)
        {
            _hiddenAt = null;
            Cursor = null;
            _view.NoteInput();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _guard.Dispose();
        _gamepad.Dispose();
        _viewModel.GameEnded -= OnGameEnded;
        _view.DataContext = null;
        base.OnClosed(e);
    }

    /// <summary>Macht Platz für den Windows-Desktop und bleibt hinten, bis der Nutzer zurückkommt.</summary>
    private void GoToDesktop()
    {
        _guard.LeaveByUser();
        WindowState = WindowState.Minimized;
    }

    /// <summary>
    /// Im Hintergrund achtet der Controller nur noch auf View und Menü zum Zurückholen. Während eines Spiels
    /// ruht er ganz, damit das Spiel ihn ungestört hat.
    /// </summary>
    private void UpdateBackgroundPad()
    {
        if (IsActive)
        {
            return;
        }

        if (_viewModel.IsAnyGameActive)
        {
            _gamepad.Stop();
        }
        else
        {
            _gamepad.Watch();
        }
    }

    private void OnPadPressed(object? sender, PadButton button)
    {
        HideCursor();
        _view.Handle(button);
    }

    private void OnConnectionChanged()
    {
        _view.SetControllerConnected(_gamepad.IsConnected);
        if (_announceController && IsActive)
        {
            _view.PlayFeedback(_gamepad.IsConnected ? UiSound.Confirm : UiSound.Close);
            _viewModel.Notify(_gamepad.IsConnected ? "Controller verbunden" : "Controller getrennt");
        }
    }

    private void OnBatteryChanged()
    {
        _view.SetBattery(_gamepad.Battery);
        if (_gamepad.Battery is PadBattery.Low or PadBattery.Empty && IsActive)
        {
            _viewModel.Notify("Der Akku des Controllers ist fast leer.");
        }
    }

    /// <summary>Wie auf einer Konsole verschwindet der Mauszeiger, sobald mit Controller oder Tastatur bedient wird.</summary>
    private void HideCursor()
    {
        if (_hiddenAt is null)
        {
            _hiddenAt = Mouse.GetPosition(this);
            Cursor = Cursors.None;
        }
    }

    /// <summary>Nach dem Spielen geht es direkt zurück in die Bibliothek.</summary>
    private void OnGameEnded(object? sender, EventArgs e)
    {
        if (!IsActive && _viewModel.IsConsoleMode && !_viewModel.IsAnyGameActive && _viewModel.ReturnAfterPlaying)
        {
            BringToFront();
        }
    }
}
