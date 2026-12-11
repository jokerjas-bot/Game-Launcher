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

    /// <summary>Misst nur, solange die Anzeige sichtbar und das Fenster vorn ist; beim Spielen ruht sie.</summary>
    private readonly DispatcherTimer _performanceTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private SystemMonitor? _monitor;
    private readonly Random _random = new();
    private UiSounds? _sounds;
    private MainViewModel? _model;
    private MenuPage _menuPage;
    private DateTime _lastInput = DateTime.UtcNow;
    private bool _padConnected;
    private PadBattery _battery;

    public ConsoleView()
    {
        InitializeComponent();
        UpdateClock();
        _clockTimer.Tick += (_, _) => OnClockTick();
        _performanceTimer.Tick += (_, _) => UpdatePerformance();
        Loaded += (_, _) =>
        {
            _clockTimer.Start();
            _performanceTimer.Start();
            UpdatePerformance();
            FadeIn();
        };
        Unloaded += (_, _) =>
        {
            _clockTimer.Stop();
            _performanceTimer.Stop();
            _monitor?.Dispose();
            _monitor = null;
            _sounds?.Dispose();
            _sounds = null;
        };
        DataContextChanged += OnDataContextChanged;
    }

    private enum MenuPage
    {
        Main,
        Settings,
        Power,
    }

    /// <summary>Der Nutzer will den Launcher schließen; was dann passiert, entscheidet das Fenster.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>"Zum Windows-Desktop": das Fenster soll Platz machen und hinten bleiben.</summary>
    public event EventHandler? DesktopRequested;

    /// <summary>Der Controller soll vibrieren, passend zur gerade ausgelösten Aktion.</summary>
    public event EventHandler<Haptic>? RumbleRequested;

    public bool IsMenuOpen => MenuLayer.Visibility == Visibility.Visible;

    public bool IsIdle => IdleLayer.Visibility == Visibility.Visible;

    public void SetControllerConnected(bool connected)
    {
        _padConnected = connected;
        ShowPadStatus();
    }

    public void SetBattery(PadBattery battery)
    {
        _battery = battery;
        ShowPadStatus();
    }

    /// <summary>Jede Eingabe zählt, auch eine Mausbewegung. Weckt den Ruhebildschirm, ohne sonst etwas auszulösen.</summary>
    /// <returns>Ob die Eingabe nur zum Aufwecken diente.</returns>
    public bool NoteInput()
    {
        _lastInput = DateTime.UtcNow;
        if (!IsIdle)
        {
            return false;
        }

        HideIdle();
        return true;
    }

    /// <summary>Führt aus, was eine Taste in der gerade sichtbaren Ebene bedeutet.</summary>
    public void Handle(PadButton button)
    {
        if (NoteInput() || _model is not { } model)
        {
            return;
        }

        // Solange ein Spiel läuft, gibt es nur den Startbildschirm: B bricht ab oder beendet das Spiel, sonst nichts.
        if (model.HasLaunchSplash)
        {
            if (button is PadButton.B)
            {
                Play(UiSound.Close);
                model.SplashBackCommand.Execute(null);
            }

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

    public void OpenMenu() => ShowMenuPage(MenuPage.Main);

    /// <summary>Ton von außen, z. B. wenn ein Controller verbunden wird.</summary>
    public void PlayFeedback(UiSound sound) => Play(sound);

    private void ShowMenuPage(MenuPage page, int selected = 0)
    {
        _menuPage = page;
        MenuTitle.Text = page switch
        {
            MenuPage.Power => "Ein/Aus",
            MenuPage.Settings => "Einstellungen",
            _ => "Menü",
        };
        MenuList.ItemsSource = page switch
        {
            MenuPage.Power => CreatePowerMenu(),
            MenuPage.Settings => CreateSettingsMenu(),
            _ => CreateMenu(),
        };
        MenuList.SelectedIndex = Math.Clamp(selected, 0, MenuList.Items.Count - 1);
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
            Key.S or Key.X => PadButton.X,
            Key.Home => PadButton.LeftTrigger,
            Key.End => PadButton.RightTrigger,
            Key.Q or Key.PageUp => PadButton.LeftShoulder,
            Key.E or Key.PageDown => PadButton.RightShoulder,
            _ => null,
        };

        if (button is { } pressed)
        {
            Handle(pressed);
            e.Handled = true;
        }
        else if (e.Key == Key.F11 && !IsMenuOpen && _model?.HasDialog == false)
        {
            _model.ToggleConsoleModeCommand.Execute(null); // wie im Desktop-Modus: F11 wechselt die Ansicht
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
        new("Zurück zur Bibliothek", "\uE80F", CloseMenu),
        new("Überrasch mich", "\uE8B1", () => Run(m => m.PickRandomConsoleGame(_random))),
        new("Bibliothek neu einlesen", "\uE72C", () => Run(m => m.RefreshCommand.Execute(null))),
        new("Einstellungen …", "\uE713", () => ShowMenuPage(MenuPage.Settings)),
        new("Zum Windows-Desktop", "\uE8A7", () => Run(_ => DesktopRequested?.Invoke(this, EventArgs.Empty))),
        new("Zum Desktop-Modus", "\uE7F4", () => Run(m => m.ToggleConsoleModeCommand.Execute(null))),
        new("Ein/Aus …", "\uE7E8", () => ShowMenuPage(MenuPage.Power)),
    ];

    /// <summary>Jeder Eintrag zeigt seinen Wert; A schaltet weiter, das Menü bleibt dabei offen.</summary>
    private List<ConsoleMenuItem> CreateSettingsMenu()
    {
        if (_model is not { } model)
        {
            return [];
        }

        return
        [
            new("Zurück", "\uE72B", () => ShowMenuPage(MenuPage.Main, 3)),
            Toggle(1, "Töne", "\uE767", model.ConsoleSounds, m => m.ConsoleSounds = !m.ConsoleSounds),
            new($"Lautstärke: {model.SoundVolume} %", "\uE995", () => Change(2, m => m.SoundVolume = Next(VolumeSteps, m.SoundVolume))),
            Toggle(3, "Vibration", "\uE7FC", model.ConsoleRumble, m => m.ConsoleRumble = !m.ConsoleRumble),
            Toggle(4, "Leistungsanzeige", "\uE9D9", model.ConsolePerformance, m => m.ConsolePerformance = !m.ConsolePerformance),
            new(model.ConsoleIdleMinutes == 0 ? "Ruhebildschirm: aus" : $"Ruhebildschirm: nach {model.ConsoleIdleMinutes} Min.", "\uE708",
                () => Change(5, m => m.ConsoleIdleMinutes = Next(IdleSteps, m.ConsoleIdleMinutes))),
            Toggle(6, "Im Vordergrund halten", "\uE8A7", model.ConsoleKeepInFront, m => m.ConsoleKeepInFront = !m.ConsoleKeepInFront),
            Toggle(7, "Startanimation", "\uE768", model.LaunchAnimation, m => m.LaunchAnimation = !m.LaunchAnimation),
            Toggle(8, "Firewall-Abfragen abbrechen", "\uE83D", model.CancelFirewallPrompts, m => m.CancelFirewallPrompts = !m.CancelFirewallPrompts),
        ];

        ConsoleMenuItem Toggle(int index, string label, string glyph, bool on, Action<MainViewModel> flip) =>
            new($"{label}: {(on ? "an" : "aus")}", glyph, () => Change(index, flip));
    }

    private static readonly int[] VolumeSteps = [20, 40, 60, 80, 100];

    private static readonly int[] IdleSteps = [0, 2, 5, 15, 30];

    /// <summary>Nächster Wert der Reihe, nach dem letzten wieder der erste.</summary>
    private static int Next(int[] steps, int current) => steps.FirstOrDefault(s => s > current, steps[0]);

    private void Change(int index, Action<MainViewModel> change)
    {
        if (_model is { } model)
        {
            change(model);
            ShowMenuPage(MenuPage.Settings, index);
        }
    }

    private List<ConsoleMenuItem> CreatePowerMenu() =>
    [
        new("Zurück", "\uE72B", () => ShowMenuPage(MenuPage.Main, 6)),
        new("Energiesparmodus", "\uE708", () => Run(m => m.RequestPower(PowerAction.Sleep))),
        new("Neu starten", "\uE777", () => Run(m => m.RequestPower(PowerAction.Restart))),
        new("Herunterfahren", "\uE7E8", () => Run(m => m.RequestPower(PowerAction.Shutdown))),
        new("Launcher schließen", "\uE8BB", () => Run(_ => CloseRequested?.Invoke(this, EventArgs.Empty))),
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
                Play(index == 0 ? UiSound.MenuClose : UiSound.Confirm); // der erste Eintrag geht nur zurück
                item.Run();
                break;
            case PadButton.B when _menuPage != MenuPage.Main:
                Play(UiSound.MenuClose);
                ShowMenuPage(MenuPage.Main, _menuPage == MenuPage.Settings ? 3 : 6);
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

    /// <summary>
    /// Ton und, bei großen Aktionen, Vibration. Die Töne werden erst beim ersten Gebrauch berechnet,
    /// nicht schon beim Anlegen der Ansicht.
    /// </summary>
    private void Play(UiSound sound)
    {
        if (_model?.ConsoleRumble == true && Haptic.For(sound) is { } haptic)
        {
            RumbleRequested?.Invoke(this, haptic);
        }

        if (_model?.ConsoleSounds != true)
        {
            return;
        }

        _sounds ??= new UiSounds();
        _sounds.Volume = _model.SoundVolume / 100.0;
        _sounds.Play(sound);
    }

    private void ShowPadStatus()
    {
        PadText.Text = (_padConnected, _battery) switch
        {
            (false, _) => "Kein Controller",
            (_, PadBattery.Wired) => "Controller · Kabel",
            (_, PadBattery.Full) => "Controller · Akku voll",
            (_, PadBattery.Medium) => "Controller · Akku halb",
            (_, PadBattery.Low) => "Controller · Akku schwach",
            (_, PadBattery.Empty) => "Controller · Akku leer",
            _ => "Controller verbunden",
        };
        var warn = _padConnected && _battery is PadBattery.Low or PadBattery.Empty;
        PadIcon.Foreground = (Brush)FindResource(warn ? "Danger" : _padConnected ? "Text" : "TextMuted");
    }

    private void OnClockTick()
    {
        UpdateClock();
        if (!IsIdle && ShouldRest())
        {
            ShowIdle();
        }
    }

    /// <summary>Nur wenn wirklich niemand davorsitzt: kein Spiel, keine Rückfrage, Fenster vorn und lange keine Eingabe.</summary>
    private bool ShouldRest() =>
        _model is { ConsoleIdleMinutes: > 0 and var minutes, HasDialog: false, IsAnyGameActive: false, HasLaunchSplash: false }
        && DateTime.UtcNow - _lastInput >= TimeSpan.FromMinutes(minutes)
        && Window.GetWindow(this)?.IsActive == true;

    private void ShowIdle()
    {
        CloseMenu();
        IdleLayer.Visibility = Visibility.Visible;
        IdleLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.2)));
        if (SystemParameters.ClientAreaAnimation)
        {
            // Langsames Heranfahren an das Bild, damit sich nichts in den Bildschirm einbrennt.
            var drift = new DoubleAnimation(1, 1.12, TimeSpan.FromSeconds(40)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            IdleZoom.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
            IdleZoom.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
        }
    }

    private void HideIdle()
    {
        IdleZoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        IdleZoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        IdleLayer.BeginAnimation(OpacityProperty, null);
        IdleLayer.Visibility = Visibility.Collapsed;
        Play(UiSound.MenuOpen);
    }

    private void UpdatePerformance()
    {
        if (_model is not { ConsolePerformance: true, IsAnyGameActive: false } || Window.GetWindow(this)?.IsActive == false)
        {
            return;
        }

        _monitor ??= new SystemMonitor();
        PerformanceText.Text = _monitor.Sample().Text;
    }

    private void FadeIn()
    {
        if (SystemParameters.ClientAreaAnimation)
        {
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)));
        }
    }

    /// <summary>Großer Buchstabe in der Mitte nach einem Sprung mit LT/RT, wie in der Musikbibliothek eines Telefons.</summary>
    private void ShowJumpLetter(string letter)
    {
        JumpText.Text = letter;
        var flash = new DoubleAnimationUsingKeyFrames();
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520))));
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(820))));
        JumpBadge.BeginAnimation(OpacityProperty, flash);
    }

    private void OnConsoleJumped(object? sender, string letter) => ShowJumpLetter(letter);

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelChanged;
            _model.ConsoleJumped -= OnConsoleJumped;
        }

        _model = DataContext as MainViewModel;
        if (_model is not null)
        {
            _model.PropertyChanged += OnModelChanged;
            _model.ConsoleJumped += OnConsoleJumped;
            UpdateClock();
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
            case nameof(MainViewModel.ConsoleNowPlaying):
                UpdateClock();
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

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.GetCultureInfo("de-DE");
        Clock.Text = IdleClock.Text = now.ToString("HH:mm", culture);
        DateLabel.Text = now.ToString("ddd, d. MMM", culture);
        IdleDate.Text = now.ToString("dddd, d. MMMM", culture);
        var playing = _model?.NowPlayingText(DateTime.UtcNow);
        NowPlayingText.Text = playing ?? "";
        NowPlaying.Visibility = playing is null ? Visibility.Collapsed : Visibility.Visible;
    }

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

    private void OnIdleClick(object sender, MouseButtonEventArgs e) => NoteInput();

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
