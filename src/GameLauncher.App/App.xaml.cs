using System.ComponentModel;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Data;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Epic;
using GameLauncher.Providers.Manual;
using GameLauncher.Providers.Riot;
using GameLauncher.Providers.Steam;

namespace GameLauncher.App;

public partial class App : Application
{
    private const string InstanceName = "GameLauncher.SingleInstance";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showRequest;
    private RegisteredWaitHandle? _showRegistration;
    private EventWaitHandle? _quitRequest;
    private RegisteredWaitHandle? _quitRegistration;
    private LauncherDatabase? _database;
    private LauncherSettings? _settings;
    private MainViewModel? _viewModel;
    private TrayIcon? _tray;
    private Window? _window;
    private LaunchSplashWindow? _splash;
    private FirewallPromptCloser? _firewallPrompts;
    private bool _isExiting;

    /// <summary>Die Bibliothek ist wegen eines Spielstarts verschwunden und kommt danach wieder.</summary>
    private bool _hiddenForGame;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var startInTray = e.Args.Contains(Desktop.TrayArgument);
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceName, out var isFirst);
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        if (!isFirst)
        {
            // Die App läuft schon: nur ihr Fenster nach vorn holen.
            if (!startInTray)
            {
                _showRequest.Set();
            }

            Shutdown();
            return;
        }

        _viewModel = CreateViewModel();
        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.GameStarted += (_, _) => OnGameStarted();
        _viewModel.GameEnded += (_, _) => OnGameEnded();
        _viewModel.ReturnToLibrary += (_, _) => OnReturnToLibrary();
        _splash = new LaunchSplashWindow(_viewModel, () => _window);
        _firewallPrompts = new FirewallPromptCloser(() => _settings!.CancelFirewallPrompts && _viewModel.IsAnyGameActive);
        _firewallPrompts.Start();

        // Spiele mit eigener Auflösung schalten den Bildschirm um; danach zeichnet WPF nicht immer von selbst neu.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(LaunchSplashWindow.RedrawAll);
        _tray = new TrayIcon("Game Launcher", CreateTrayMenu);
        _tray.Clicked += ShowWindow;
        _viewModel.StartMonitoring();

        if (startInTray && _settings!.AutostartConsole)
        {
            // Wie eine Konsole: der PC startet direkt in die Spielebibliothek im Vollbild.
            _viewModel.IsConsoleMode = true;
            ShowWindow();
        }
        else if (startInTray)
        {
            _viewModel.RefreshCommand.Execute(null);
        }
        else
        {
            ShowWindow();
        }

        _showRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showRequest, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        // Damit beendet der Installer die App sauber, bevor er ihre Dateien ersetzt (installer/GameLauncher.iss).
        _quitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Quit");
        _quitRegistration = ThreadPool.RegisterWaitForSingleObject(
            _quitRequest, (_, _) => Dispatcher.BeginInvoke(Quit), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _isExiting = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showRegistration?.Unregister(null);
        _showRequest?.Dispose();
        _quitRegistration?.Unregister(null);
        _quitRequest?.Dispose();
        _tray?.Dispose();
        _viewModel?.StopMonitoring();
        _database?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private MainViewModel CreateViewModel()
    {
        _database = LauncherDatabase.Open(AppPaths.Database, out var databaseWasReset);
        var settings = _settings = new LauncherSettings(_database);
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        // Weitere Stores werden hier eingetragen.
        var library = new LibraryService([new SteamProvider(), new EpicProvider(), new RiotProvider(), new ManualProvider(_database)]);

        var viewModel = new MainViewModel(new LauncherServices(
            library,
            new CoverService(http, AppPaths.Covers),
            new SteamGridDbClient(http, () => settings.SteamGridDbKey),
            _database,
            new PlaytimeTracker(_database),
            settings,
            new Desktop(),
            new UpdateService(http, Assembly.GetExecutingAssembly().GetName().Version!, AppPaths.Updates)));
        if (databaseWasReset)
        {
            viewModel.ShowError("Die Datenbank war beschädigt und wurde neu angelegt. Favoriten und Spielzeit beginnen von vorn.");
        }

        return viewModel;
    }

    private void ShowWindow()
    {
        if (_isExiting)
        {
            return;
        }

        if (_window is null)
        {
            _window = CreateWindow();
            _window.Show();
            _ = _viewModel!.SetWindowVisibleAsync(true);
            _viewModel.RefreshCommand.Execute(null);
        }

        ((ILauncherWindow)_window).BringToFront();
    }

    private Window CreateWindow()
    {
        Window window = _viewModel!.IsConsoleMode ? new ConsoleWindow(_viewModel) : new MainWindow(_viewModel, _settings!);
        window.Closed += OnWindowClosed;
        return window;
    }

    /// <summary>Wechselt zwischen Bibliothek und Konsolenmodus, ohne dass der Launcher in den Infobereich geht.</summary>
    private void SwitchWindow()
    {
        if (_window is not { } previous || _isExiting)
        {
            return;
        }

        previous.Closed -= OnWindowClosed;
        _window = CreateWindow();
        _window.Show();
        ((ILauncherWindow)_window).BringToFront();
        previous.Close();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _window = null;
        if (_isExiting)
        {
            return;
        }

        if (!_settings!.KeepRunningInTray)
        {
            Quit();
            return;
        }

        _ = _viewModel!.SetWindowVisibleAsync(false);
        if (!_settings.TrayHintShown)
        {
            _settings.TrayHintShown = true;
            _tray!.ShowBalloon("Game Launcher läuft weiter", "So wird deine Spielzeit erfasst. In den Einstellungen kannst du das ändern.");
        }

        // Fenster und Cover sind jetzt überflüssig. Neben einem Spiel soll der Launcher möglichst wenig belegen.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        });
    }

    /// <summary>"Nach dem Start" aus den Einstellungen; der Konsolenmodus geht ohnehin in den Hintergrund.</summary>
    private void OnGameStarted()
    {
        if (_window is not MainWindow window)
        {
            return;
        }

        switch (_settings!.AfterLaunch)
        {
            case LaunchBehavior.Minimize:
                window.WindowState = WindowState.Minimized;
                _hiddenForGame = true;
                break;
            case LaunchBehavior.Tray when _settings.KeepRunningInTray:
                window.Close();
                _hiddenForGame = true;
                break;
            case LaunchBehavior.Tray:
                window.WindowState = WindowState.Minimized; // ohne Infobereich würde Schließen den Launcher beenden
                _hiddenForGame = true;
                break;
        }
    }

    private void OnGameEnded()
    {
        // Ein Vollbildspiel kann WPF beim Zeichnen durcheinanderbringen; ein frisches Bild für alle Fenster.
        LaunchSplashWindow.RedrawAll();
        if (_hiddenForGame && !_viewModel!.IsAnyGameActive)
        {
            _hiddenForGame = false;
            if (_settings!.ReturnAfterPlaying)
            {
                ShowWindow();
            }
        }
    }

    /// <summary>Unter der Schließanimation kommt die Bibliothek nach vorn, ohne auf das Prozessende zu warten.</summary>
    private void OnReturnToLibrary()
    {
        _hiddenForGame = false;
        LaunchSplashWindow.RedrawAll();
        ShowWindow();
    }

    private void Quit()
    {
        _isExiting = true;
        Shutdown();
    }

    private List<TrayMenuItem> CreateTrayMenu()
    {
        var items = new List<TrayMenuItem> { new("Game Launcher öffnen", ShowWindow), TrayMenuItem.Separator };
        var recent = _viewModel!.RecentGames;
        items.AddRange(recent.Select(tile => new TrayMenuItem(tile.Title, () => _viewModel.PlayCommand.Execute(tile), tile.CanPlay)));
        if (recent.Count > 0)
        {
            items.Add(TrayMenuItem.Separator);
        }

        items.Add(new("Beenden", Quit));
        return items;
    }

    /// <summary>Ohne Fenster sind Fehlermeldungen nur über den Infobereich zu sehen.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsConsoleMode))
        {
            // Erst nach dem Befehl, der den Wechsel ausgelöst hat, damit kein Fenster mitten in seinem Klick verschwindet.
            Dispatcher.BeginInvoke(SwitchWindow);
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.Message) && _window is null
            && _viewModel is { MessageIsError: true, Message: { } message })
        {
            _tray?.ShowBalloon("Game Launcher", message);
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unerwarteter Fehler", e.Exception);
        MessageBox.Show(
            $"Es ist ein unerwarteter Fehler aufgetreten:\n\n{e.Exception.Message}\n\nDetails stehen in:\n{AppPaths.LogFile}",
            "Game Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;

        // Scheitert schon der Start, liefe die App sonst unsichtbar und unbedienbar weiter.
        if (_tray is null)
        {
            Shutdown(1);
        }
    }
}
