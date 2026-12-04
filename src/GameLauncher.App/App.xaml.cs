using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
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
    private LauncherDatabase? _database;
    private LauncherSettings? _settings;
    private MainViewModel? _viewModel;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private bool _isExiting;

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
        _tray = new TrayIcon("Game Launcher", CreateTrayMenu);
        _tray.Clicked += ShowWindow;
        _viewModel.StartMonitoring();

        if (startInTray)
        {
            _viewModel.RefreshCommand.Execute(null);
        }
        else
        {
            ShowWindow();
        }

        _showRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showRequest, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);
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
            new Desktop()));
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
            _window = new MainWindow(_viewModel!, _settings!);
            _window.Closed += OnWindowClosed;
            _window.Show();
            _ = _viewModel!.SetWindowVisibleAsync(true);
            _viewModel.RefreshCommand.Execute(null);
        }

        _window.BringToFront();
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

    private void Quit()
    {
        _isExiting = true;
        Shutdown();
    }

    private ContextMenu CreateTrayMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(CreateItem("Game Launcher öffnen", ShowWindow));
        menu.Items.Add(new Separator());
        var recent = _viewModel!.RecentGames;
        foreach (var tile in recent)
        {
            var item = CreateItem(tile.Title, () => _viewModel.PlayCommand.Execute(tile));
            item.IsEnabled = tile.CanPlay;
            menu.Items.Add(item);
        }

        if (recent.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(CreateItem("Beenden", Quit));
        return menu;
    }

    private static MenuItem CreateItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Ohne Fenster sind Fehlermeldungen nur über den Infobereich zu sehen.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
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
