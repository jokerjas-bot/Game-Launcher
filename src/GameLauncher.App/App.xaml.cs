using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using GameLauncher.App.ViewModels;
using GameLauncher.Core.Services;
using GameLauncher.Providers.Epic;
using GameLauncher.Providers.Riot;
using GameLauncher.Providers.Steam;

namespace GameLauncher.App;

public partial class App : Application
{
    private const string InstanceName = "GameLauncher.SingleInstance";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showRequest;
    private RegisteredWaitHandle? _showRegistration;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        _instanceMutex = new Mutex(initiallyOwned: true, InstanceName, out var isFirst);
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        if (!isFirst)
        {
            // Die App läuft schon: nur ihr Fenster nach vorn holen.
            _showRequest.Set();
            Shutdown();
            return;
        }

        // Weitere Stores werden hier eingetragen.
        var library = new LibraryService([new SteamProvider(), new EpicProvider(), new RiotProvider()]);
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var covers = new CoverService(http, AppPaths.Covers);

        var window = new MainWindow(new MainViewModel(library, covers));
        MainWindow = window;
        window.Show();

        _showRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showRequest, (_, _) => Dispatcher.BeginInvoke(window.BringToFront), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showRegistration?.Unregister(null);
        _showRequest?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unerwarteter Fehler", e.Exception);
        MessageBox.Show(
            $"Es ist ein unerwarteter Fehler aufgetreten:\n\n{e.Exception.Message}\n\nDetails stehen in:\n{AppPaths.LogFile}",
            "Game Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;

        // Ohne sichtbares Fenster liefe die App sonst unbemerkt weiter.
        if (Current.MainWindow is not { IsLoaded: true })
        {
            Current.Shutdown(1);
        }
    }
}
