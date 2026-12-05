using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.App.Views;

namespace GameLauncher.App;

/// <summary>
/// Vollbildfenster des Konsolenmodus. Der Controller wird nur abgefragt, solange dieses Fenster vorn ist,
/// damit Eingaben in einem laufenden Spiel nie den Launcher steuern.
/// </summary>
public sealed class ConsoleWindow : Window, ILauncherWindow
{
    /// <summary>Erst eine echte Bewegung der Maus holt den Zeiger zurück, kein Zittern auf dem Tisch.</summary>
    private const double MouseWakeDistance = 6;

    private readonly MainViewModel _viewModel;
    private readonly ConsoleView _view;
    private readonly Gamepad _gamepad = new();
    private Point? _hiddenAt;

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
        _view.SetControllerConnected(false);

        _gamepad.Pressed += OnPadPressed;
        _gamepad.ConnectionChanged += (_, _) => _view.SetControllerConnected(_gamepad.IsConnected);
        _viewModel.GameEnded += OnGameEnded;
        Activated += (_, _) => _gamepad.Start();
        Deactivated += (_, _) => _gamepad.Stop();
        Loaded += (_, _) => _view.Focus();
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Maximized;
        }

        // Windows lässt ein Fenster im Hintergrund sonst nur in der Taskleiste blinken.
        Topmost = true;
        Topmost = false;
        Activate();
        _view.Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        HideCursor();
        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_hiddenAt is { } hiddenAt && (e.GetPosition(this) - hiddenAt).Length > MouseWakeDistance)
        {
            _hiddenAt = null;
            Cursor = null;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _gamepad.Dispose();
        _viewModel.GameEnded -= OnGameEnded;
        _view.DataContext = null;
        base.OnClosed(e);
    }

    private void OnPadPressed(object? sender, PadButton button)
    {
        HideCursor();
        _view.Handle(button);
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
        if (!IsActive && _viewModel.IsConsoleMode)
        {
            BringToFront();
        }
    }
}
