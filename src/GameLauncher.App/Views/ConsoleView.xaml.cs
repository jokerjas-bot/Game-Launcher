using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GameLauncher.App.Services;
using GameLauncher.App.ViewModels;

namespace GameLauncher.App.Views;

/// <summary>Eintrag im Menü des Konsolenmodus.</summary>
public sealed record ConsoleMenuItem(string Label, string Glyph, Action Run);

/// <summary>
/// Oberfläche des Konsolenmodus. Bedient wird sie mit dem Controller über <see cref="Handle"/>,
/// mit der Tastatur oder notfalls mit der Maus.
/// </summary>
public partial class ConsoleView : UserControl
{
    /// <summary>Die Oberfläche ist für diese Höhe gestaltet und wird auf jedem Bildschirm entsprechend vergrößert.</summary>
    private const double DesignHeight = 1080;

    /// <summary>Schmaler darf die gestaltete Fläche nicht werden, sonst überlappen Kopfzeile und Tastenhilfe.</summary>
    private const double DesignMinWidth = 1600;

    /// <summary>Breite eines Covers plus Abstand in der Reihe.</summary>
    private const double ShelfStep = 248;

    /// <summary>So weit rückt die Reihe in der Detailansicht nach unten; oben schauen die Cover noch heraus.</summary>
    private const double ShelfDropDistance = 290;

    /// <summary>
    /// Die Angaben stehen für die Detailansicht angeordnet, ihr unterer Rand 140 Pixel über der Tastenhilfe.
    /// Über der Reihe müssen sie 430 Pixel darüber enden, also 290 höher, und der dann unsichtbare Teil
    /// mit Knöpfen und Spielzeit fällt weg. Daraus ergibt sich, wie weit sie in der Reihe nach unten rücken.
    /// </summary>
    private const double InfoRaiseOverShelf = 290;

    private static readonly Duration ShelfDuration = TimeSpan.FromMilliseconds(240);

    private static readonly Duration DetailsDuration = TimeSpan.FromMilliseconds(340);

    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private UiSounds? _sounds;
    private MainViewModel? _model;

    public ConsoleView()
    {
        InitializeComponent();
        UpdateClock();
        _clockTimer.Tick += (_, _) => UpdateClock();
        Loaded += (_, _) => _clockTimer.Start();
        Unloaded += (_, _) =>
        {
            _clockTimer.Stop();
            _sounds?.Dispose();
            _sounds = null;
        };
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>Der Nutzer will den Launcher schließen; was dann passiert, entscheidet das Fenster.</summary>
    public event EventHandler? CloseRequested;

    public bool IsMenuOpen => MenuLayer.Visibility == Visibility.Visible;

    public void SetControllerConnected(bool connected)
    {
        PadText.Text = connected ? "Controller verbunden" : "Kein Controller";
        PadIcon.Foreground = (Brush)FindResource(connected ? "Text" : "TextMuted");
    }

    /// <summary>Führt aus, was eine Taste in der gerade sichtbaren Ebene bedeutet.</summary>
    public void Handle(PadButton button)
    {
        if (_model is not { } model)
        {
            return;
        }

        if (model.HasDialog)
        {
            if (button == PadButton.A && model.ConfirmDialog is { } confirm)
            {
                Play(UiSound.Confirm);
                confirm.ConfirmCommand.Execute(null);
            }
            else if (button is PadButton.B or PadButton.Menu)
            {
                Play(UiSound.Close);
                model.CloseDialogCommand.Execute(null);
            }

            return;
        }

        if (IsMenuOpen)
        {
            HandleInMenu(button);
            return;
        }

        if (button is PadButton.Menu or PadButton.View)
        {
            Play(UiSound.MenuOpen);
            OpenMenu();
        }
        else if (model.PressInConsole(button) is { } sound)
        {
            Play(sound);
        }
    }

    public void OpenMenu()
    {
        MenuList.ItemsSource = CreateMenu();
        MenuList.SelectedIndex = 0;
        MenuLayer.Visibility = Visibility.Visible;
    }

    public void CloseMenu() => MenuLayer.Visibility = Visibility.Collapsed;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift))
        {
            return; // Alt+F4 und Ähnliches bleiben beim Fenster.
        }

        var canGoBack = IsMenuOpen || _model?.HasDialog == true || _model?.ConsoleShowsDetails == true;
        PadButton? button = e.Key switch
        {
            Key.Left => PadButton.Left,
            Key.Right => PadButton.Right,
            Key.Up => PadButton.Up,
            Key.Down => PadButton.Down,
            Key.Enter or Key.Space => PadButton.A,
            Key.Back => PadButton.B,
            Key.Escape => canGoBack ? PadButton.B : PadButton.Menu,
            Key.F => PadButton.Y,
            Key.Q or Key.PageUp => PadButton.LeftShoulder,
            Key.E or Key.PageDown => PadButton.RightShoulder,
            _ => null,
        };

        if (button is { } pressed)
        {
            Handle(pressed);
            e.Handled = true;
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var scale = Math.Min(ActualHeight / DesignHeight, ActualWidth / DesignMinWidth);
        if (scale <= 0 || !double.IsFinite(scale))
        {
            return;
        }

        var transform = new ScaleTransform(scale, scale);
        transform.Freeze();
        Root.LayoutTransform = transform;
        MenuRoot.LayoutTransform = transform;
        ConfirmCard.LayoutTransform = transform;
    }

    private List<ConsoleMenuItem> CreateMenu() =>
    [
        new("Zurück zur Bibliothek", "", CloseMenu),
        new("Bibliothek neu einlesen", "", () => Run(m => m.RefreshCommand.Execute(null))),
        _model?.ConsoleSounds == false
            ? new("Töne einschalten", "", () => Run(m => m.ConsoleSounds = true))
            : new("Töne ausschalten", "", () => Run(m => m.ConsoleSounds = false)),
        new("Zum Desktop-Modus", "", () => Run(m => m.ToggleConsoleModeCommand.Execute(null))),
        new("Launcher schließen", "", () => Run(_ => CloseRequested?.Invoke(this, EventArgs.Empty))),
    ];

    private void HandleInMenu(PadButton button)
    {
        var count = MenuList.Items.Count;
        var index = MenuList.SelectedIndex;
        switch (button)
        {
            case PadButton.Up or PadButton.Down:
                var next = Math.Clamp(index + (button == PadButton.Up ? -1 : 1), 0, count - 1);
                MenuList.SelectedIndex = next;
                Play(next == index ? UiSound.Bump : button == PadButton.Up ? UiSound.MenuUp : UiSound.MenuDown);
                break;
            case PadButton.A when MenuList.SelectedItem is ConsoleMenuItem item:
                Play(index == 0 ? UiSound.MenuClose : UiSound.Confirm); // der erste Eintrag schließt nur das Menü
                item.Run();
                break;
            case PadButton.B or PadButton.Menu or PadButton.View:
                Play(UiSound.MenuClose);
                CloseMenu();
                break;
        }
    }

    private void Run(Action<MainViewModel> action)
    {
        CloseMenu();
        if (_model is { } model)
        {
            action(model);
        }
    }

    /// <summary>Die Töne werden erst beim ersten Gebrauch berechnet, nicht schon beim Anlegen der Ansicht.</summary>
    private void Play(UiSound sound)
    {
        if (_model?.ConsoleSounds != true)
        {
            return;
        }

        _sounds ??= new UiSounds();
        _sounds.Play(sound);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelChanged;
        }

        _model = DataContext as MainViewModel;
        if (_model is not null)
        {
            _model.PropertyChanged += OnModelChanged;
            MoveShelf(animate: false);
            ShowDetails(animate: false);
            ShowButtonFocus();
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ConsoleSelectionIndex):
                MoveShelf(animate: true);
                break;
            case nameof(MainViewModel.ConsoleShowsDetails):
                ShowDetails(animate: true);
                ShowButtonFocus();
                break;
            case nameof(MainViewModel.ConsoleFocusedButton):
                ShowButtonFocus();
                break;
        }
    }

    /// <summary>Schiebt die Reihe so, dass das gewählte Cover immer an derselben Stelle steht.</summary>
    private void MoveShelf(bool animate)
    {
        var target = -Math.Max(0, _model?.ConsoleSelectionIndex ?? 0) * ShelfStep;
        if (!animate || !SystemParameters.ClientAreaAnimation)
        {
            ShelfShift.BeginAnimation(TranslateTransform.XProperty, null);
            ShelfShift.X = target;
            return;
        }

        ShelfShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(target, ShelfDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    /// <summary>
    /// In der Detailansicht rückt die Reihe nach unten, die Angaben rücken nach oben, Knöpfe und Spielzeit blenden ein.
    /// Alles läuft über Verschiebungen mit fester Größe. So bleibt die Bewegung gleichmäßig, ohne zwischendurch zurückzuspringen.
    /// </summary>
    private void ShowDetails(bool animate)
    {
        var details = _model?.ConsoleShowsDetails == true;
        var infoShift = details ? 0 : DetailsExtra.Height - InfoRaiseOverShelf;
        var drop = details ? ShelfDropDistance : 0;
        var extraOpacity = details ? 1.0 : 0.0;
        var shelfOpacity = details ? 0.55 : 1.0;
        DetailsExtra.IsHitTestVisible = details;
        CountLabel.Opacity = details ? 0 : 1; // läge sonst über dem herausschauenden Cover
        if (!animate || !SystemParameters.ClientAreaAnimation)
        {
            InfoShift.BeginAnimation(TranslateTransform.YProperty, null);
            ShelfDrop.BeginAnimation(TranslateTransform.YProperty, null);
            ShelfArea.BeginAnimation(OpacityProperty, null);
            DetailsExtra.BeginAnimation(OpacityProperty, null);
            InfoShift.Y = infoShift;
            ShelfDrop.Y = drop;
            ShelfArea.Opacity = shelfOpacity;
            DetailsExtra.Opacity = extraOpacity;
            return;
        }

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        InfoShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(infoShift, DetailsDuration) { EasingFunction = ease });
        ShelfDrop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(drop, DetailsDuration) { EasingFunction = ease });
        ShelfArea.BeginAnimation(OpacityProperty, new DoubleAnimation(shelfOpacity, DetailsDuration));

        // Beim Öffnen erscheinen die Knöpfe kurz nach dem Start der Bewegung, beim Schließen verschwinden sie sofort.
        DetailsExtra.BeginAnimation(OpacityProperty, details
            ? new DoubleAnimation(extraOpacity, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(70) }
            : new DoubleAnimation(extraOpacity, TimeSpan.FromMilliseconds(140)));
    }

    /// <summary>Der gewählte Knopf bekommt denselben leuchtenden Rahmen wie das gewählte Cover.</summary>
    private void ShowButtonFocus()
    {
        var details = _model?.ConsoleShowsDetails == true;
        var focused = _model?.ConsoleFocusedButton ?? MainViewModel.ConsolePlayButton;
        Highlight(PlayButton, PlayRing, details && focused == MainViewModel.ConsolePlayButton);
        Highlight(FavoriteButton, FavoriteRing, details && focused == MainViewModel.ConsoleFavoriteButton);

        static void Highlight(FrameworkElement button, UIElement ring, bool on)
        {
            ring.Opacity = on ? 1 : 0;
            var scale = (ScaleTransform)button.RenderTransform;
            var size = on ? 1.06 : 1;
            if (SystemParameters.ClientAreaAnimation)
            {
                var grow = new DoubleAnimation(size, TimeSpan.FromMilliseconds(160));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            }
            else
            {
                scale.ScaleX = scale.ScaleY = size;
            }
        }
    }

    private void UpdateClock() => Clock.Text = DateTime.Now.ToString("HH:mm");

    private void OnPlayClick(object sender, MouseButtonEventArgs e) => Click(MainViewModel.ConsolePlayButton);

    private void OnFavoriteClick(object sender, MouseButtonEventArgs e) => Click(MainViewModel.ConsoleFavoriteButton);

    /// <summary>Ein Mausklick auf einen Knopf der Detailansicht wirkt sofort.</summary>
    private void Click(int button)
    {
        if (_model is { } model && !model.HasDialog && !IsMenuOpen)
        {
            model.ConsoleFocusedButton = button;
            Play(model.ActivateConsoleButton(button));
        }
    }

    /// <summary>Wie A: öffnet die Detailansicht, startet aber nichts.</summary>
    private void OnShelfDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && _model?.ConsoleShowsDetails == false)
        {
            Handle(PadButton.A);
        }
    }

    private void OnAllTabClick(object sender, MouseButtonEventArgs e) => Handle(PadButton.LeftShoulder);

    private void OnFavoritesTabClick(object sender, MouseButtonEventArgs e) => Handle(PadButton.RightShoulder);

    private void OnMenuBackgroundClick(object sender, MouseButtonEventArgs e)
    {
        if (!MenuPanel.IsMouseOver)
        {
            CloseMenu();
        }
    }

    private void OnMenuListClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: ConsoleMenuItem item })
        {
            Play(UiSound.Confirm);
            item.Run();
        }
    }

    private void OnConfirmClick(object sender, MouseButtonEventArgs e) => Handle(PadButton.A);

    private void OnCancelClick(object sender, MouseButtonEventArgs e) => Handle(PadButton.B);
}

/// <summary>Blendet ein Element aus, solange der gebundene Wert fehlt, z. B. ohne gewähltes Spiel.</summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
