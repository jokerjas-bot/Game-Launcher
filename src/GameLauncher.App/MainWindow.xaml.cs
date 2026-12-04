using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GameLauncher.App.ViewModels;

namespace GameLauncher.App;

public partial class MainWindow : Window
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const string MaximizeGlyph = "";
    private const string RestoreGlyph = "";

    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += (_, _) =>
        {
            _viewModel.IsWindowVisible = true;
            _viewModel.RefreshCommand.Execute(null);
        };
    }

    /// <summary>Holt das Fenster nach vorn, auch wenn es minimiert ist.</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            SystemCommands.RestoreWindow(this);
        }

        Activate();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var dark = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? RestoreGlyph : MaximizeGlyph;

        // Windows schiebt den Rand eines maximierten Fensters über die Bildschirmkante hinaus.
        Root.Margin = maximized ? new Thickness(8) : new Thickness(0);
        _viewModel.IsWindowVisible = WindowState != WindowState.Minimized;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused)
        {
            _viewModel.SearchText = "";
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnGameListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && GameList.SelectedItem is GameTileViewModel tile)
        {
            _viewModel.PlayCommand.Execute(tile);
            e.Handled = true;
        }
    }

    private void OnGameListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Doppelklicks auf leere Flächen oder auf den Startknopf dürfen kein (weiteres) Spiel starten.
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source
            && FindParent<Button>(source) is null
            && FindParent<ListBoxItem>(source) is { DataContext: GameTileViewModel tile })
        {
            _viewModel.PlayCommand.Execute(tile);
        }
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnToggleMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private static T? FindParent<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null and not T)
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return element as T;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
