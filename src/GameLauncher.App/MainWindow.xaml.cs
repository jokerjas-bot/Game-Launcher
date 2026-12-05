using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GameLauncher.App.Imaging;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;
using GameLauncher.App.Views;

namespace GameLauncher.App;

public partial class MainWindow : Window, ILauncherWindow
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const string MaximizeGlyph = "";
    private const string RestoreGlyph = "";

    private static readonly Duration GrowDuration = TimeSpan.FromMilliseconds(220);

    /// <summary>Deckkraft des Szenenbilds, wenn Kacheln oder Text darüber liegen.</summary>
    private const double FaintScene = 0.12;

    private readonly MainViewModel _viewModel;
    private readonly LauncherSettings _settings;
    private GameTileViewModel? _pressedTile;
    private bool _hadDialog;

    public MainWindow(MainViewModel viewModel, LauncherSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        if (settings.WindowLayout is { } layout)
        {
            Width = Math.Clamp(layout.Size.Width, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
            Height = Math.Clamp(layout.Size.Height, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
            WindowState = layout.Maximized ? WindowState.Maximized : WindowState.Normal;
        }

        DataContext = _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelChanged;
    }

    /// <summary>Das Suchfeld der gezeigten Ansicht.</summary>
    private SearchView Search => _viewModel.ShowAsList ? ListSearch : HeaderSearch;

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
        CoverLoader.UseDisplayScale(VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && !RestoreBounds.IsEmpty)
        {
            _settings.WindowLayout = (RestoreBounds.Size, WindowState == WindowState.Maximized);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        // Das Modell lebt im Infobereich weiter und soll dieses Fenster nicht im Speicher halten.
        _viewModel.PropertyChanged -= OnViewModelChanged;
        DataContext = null;
        base.OnClosed(e);
    }

    /// <summary>In hohen Fenstern bekommt das Bild des Spiels mehr Raum, in flachen bleibt der Startknopf ohne Blättern sichtbar.</summary>
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var gap = Math.Round(Math.Clamp((ActualHeight * 0.36) - 130, 24, 260));
        Resources["StageGap"] = new Thickness(0, gap, 0, 0);
        Resources["StageHeight"] = gap + 400;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? RestoreGlyph : MaximizeGlyph;

        // Windows schiebt den Rand eines maximierten Fensters über die Bildschirmkante hinaus.
        Root.Margin = maximized ? new Thickness(8) : new Thickness(0);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_viewModel.HasDialog)
        {
            if (e.Key == Key.Escape)
            {
                _viewModel.CloseDialogCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Search.Activate();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Search.IsKeyboardFocusWithin)
        {
            _viewModel.SearchText = "";
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Page))
        {
            PageScroller.ScrollToTop();
        }
        else if (e.PropertyName == nameof(MainViewModel.ShowAsList))
        {
            UpdateScene();
        }
        else if (e.PropertyName == nameof(MainViewModel.ShowSpotlight) && GameList.IsVisible)
        {
            GridScroller?.ScrollToTop();
            UpdateScene();
        }

        if (e.PropertyName == nameof(MainViewModel.Dialog))
        {
            if (_viewModel.Dialog is GameDetailsViewModel details && !_hadDialog)
            {
                // Erst nach der Anordnung steht fest, wie groß die Ansicht wird. Bis dahin bleibt sie unsichtbar,
                // sonst erschiene sie ein Bild lang in voller Größe, bevor sie aus der Kachel wächst.
                DialogFrame.BeginAnimation(OpacityProperty, null);
                DialogFrame.Opacity = 0;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => GrowFromTile(details.Tile));
            }

            _hadDialog = _viewModel.HasDialog;

            // Erst nach dem Aufbau des Dialogs gibt es etwas, das den Tastaturfokus bekommen kann.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_viewModel.HasDialog)
                {
                    DialogHost.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                }
                else
                {
                    (_viewModel.ShowAsList ? SideList : GameList).Focus();
                }
            });
        }
    }

    /// <summary>Lässt die große Ansicht sichtbar aus der angeklickten Kachel herauswachsen.</summary>
    private void GrowFromTile(GameTileViewModel tile)
    {
        DialogFrame.Opacity = 1;
        if (!SystemParameters.ClientAreaAnimation || DialogFrame.ActualWidth <= 0
            || GameList.ItemContainerGenerator.ContainerFromItem(tile) is not ListBoxItem { IsVisible: true } item)
        {
            return;
        }

        var start = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight / 2), Root);
        if (start.Y < 0 || start.Y > Root.ActualHeight)
        {
            return; // Über den Startbereich geöffnet, die Kachel selbst ist weggeblättert.
        }

        var end = DialogFrame.TranslatePoint(new Point(DialogFrame.ActualWidth / 2, DialogFrame.ActualHeight / 2), Root);
        var scale = new ScaleTransform();
        var move = new TranslateTransform();
        DialogFrame.RenderTransformOrigin = new Point(0.5, 0.5);
        DialogFrame.RenderTransform = new TransformGroup { Children = { scale, move } };

        Animate(scale, ScaleTransform.ScaleXProperty, item.ActualWidth / DialogFrame.ActualWidth, 1);
        Animate(scale, ScaleTransform.ScaleYProperty, item.ActualHeight / DialogFrame.ActualHeight, 1);
        Animate(move, TranslateTransform.XProperty, start.X - end.X, 0);
        Animate(move, TranslateTransform.YProperty, start.Y - end.Y, 0);

        // Während der Bewegung wird ein fertiges Bild skaliert, statt jeden Text in jeder Größe neu zu zeichnen.
        var cache = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX);
        DialogFrame.CacheMode = cache;
        var fade = new DoubleAnimation(0.2, 1, GrowDuration);
        fade.Completed += (_, _) =>
        {
            if (DialogFrame.CacheMode == cache)
            {
                DialogFrame.CacheMode = null;
            }
        };
        DialogFrame.BeginAnimation(OpacityProperty, fade);

        static void Animate(Animatable target, DependencyProperty property, double from, double to) => target.BeginAnimation(
            property, new DoubleAnimation(from, to, GrowDuration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void OnDialogBackgroundClick(object sender, MouseButtonEventArgs e)
    {
        // Der zweite Klick eines Doppelklicks auf eine Kachel landet schon hier und darf nichts schließen.
        if (e.ClickCount == 1 && !DialogFrame.IsMouseOver)
        {
            _viewModel.CloseDialogCommand.Execute(null);
        }
    }

    /// <summary>Die "…"-Knöpfe auf der Kachel und in der großen Ansicht öffnen dasselbe Menü wie ein Rechtsklick.</summary>
    private void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Tag: "Menu" } button
            && (button.ContextMenu ?? FindParent<ListBoxItem>(button)?.ContextMenu) is { } menu)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }
    }

    private void OnGameListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && GameList.SelectedItem is GameTileViewModel tile)
        {
            _viewModel.ShowDetailsCommand.Execute(tile);
            e.Handled = true;
        }
    }

    /// <summary>Beim Blättern tritt das Bild zurück, damit Text und Kacheln darüber lesbar bleiben.</summary>
    private void OnStageScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0)
        {
            UpdateScene();
        }
    }

    private void UpdateScene()
    {
        var scrolled = (_viewModel.ShowAsList ? PageScroller : GridScroller)?.VerticalOffset ?? 0;
        StageScene.Opacity = _viewModel.ShowAsList || _viewModel.ShowSpotlight ? Math.Clamp(1 - (scrolled / 380), FaintScene, 1) : FaintScene;
    }

    private ScrollViewer? GridScroller => GameList.Template.FindName("GridScroller", GameList) as ScrollViewer;

    private void OnSideListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.SelectedTile is { } tile)
        {
            _viewModel.PlayCommand.Execute(tile);
            e.Handled = true;
        }
    }

    private void OnSideListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && FindClickedTile(e) is { } tile)
        {
            _viewModel.PlayCommand.Execute(tile);
        }
    }

    private void OnSideListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SideList.SelectedItem is { } selected)
        {
            SideList.ScrollIntoView(selected);
        }
    }

    private void OnSideListVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (SideList.IsVisible)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => SideList.ScrollIntoView(SideList.SelectedItem));
        }
    }

    private void OnGameListMouseDown(object sender, MouseButtonEventArgs e) => _pressedTile = FindClickedTile(e);

    /// <summary>Wie bei einem Knopf zählt der Klick nur, wenn auf derselben Kachel gedrückt und losgelassen wurde.</summary>
    private void OnGameListMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedTile is { } tile && FindClickedTile(e) == tile)
        {
            _viewModel.ShowDetailsCommand.Execute(tile);
        }

        _pressedTile = null;
    }

    /// <summary>Die Knöpfe auf der Kachel haben ihre eigene Aufgabe und zählen nicht.</summary>
    private static GameTileViewModel? FindClickedTile(MouseButtonEventArgs e) =>
        e.OriginalSource is DependencyObject source && FindParent<Button>(source) is null
            ? FindParent<ListBoxItem>(source)?.DataContext as GameTileViewModel
            : null;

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
