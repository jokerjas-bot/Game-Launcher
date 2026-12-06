using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using GameLauncher.App.ViewModels;

namespace GameLauncher.App.Views;

/// <summary>
/// Inhalt der Startanimation im <see cref="LaunchSplashWindow"/>, für Bibliothek und Konsolenmodus gleich. Sie zeigt
/// sich, solange <see cref="MainViewModel.LaunchSplash"/> gesetzt ist; B oder ein Klick blenden sie aus.
/// </summary>
public partial class LaunchSplash : UserControl
{
    private MainViewModel? _model;

    public LaunchSplash()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Play();
                Focus();
            }
            else
            {
                Stop();
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (_model is not null)
            {
                _model.PropertyChanged -= OnModelChanged;
            }

            _model = DataContext as MainViewModel;
            if (_model is not null)
            {
                _model.PropertyChanged += OnModelChanged;
            }
        };
        MouseLeftButtonUp += (_, _) => _model?.DismissLaunchSplashCommand.Execute(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Escape or Key.Back or Key.Enter or Key.Space)
        {
            _model?.DismissLaunchSplashCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static bool Animates => SystemParameters.ClientAreaAnimation;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.LaunchSplashReady) && _model?.LaunchSplashReady == true)
        {
            Celebrate();
        }
        else if (e.PropertyName == nameof(MainViewModel.LaunchSplashClosing) && _model is { HasLaunchSplash: true } model)
        {
            if (model.LaunchSplashClosing)
            {
                Close();
            }
            else
            {
                Rest(); // Das Spiel hat sich nur neu gestartet.
            }
        }
        else if (e.PropertyName == nameof(MainViewModel.LaunchSplashFinishing) && _model?.LaunchSplashFinishing == true)
        {
            Finish();
        }
    }

    /// <summary>Szene, Cover und Titel kommen gestaffelt herein; danach pulsiert das Licht, bis das Spiel läuft.</summary>
    private void Play()
    {
        Stop();
        if (!Animates)
        {
            Scene.Opacity = 0.6;
            Cover.Opacity = Caption.Opacity = 1;
            CoverScale.ScaleX = CoverScale.ScaleY = 1;
            CaptionShift.Y = 0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Scene.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.6, TimeSpan.FromSeconds(1.2)));
        var drift = new DoubleAnimation(1.18, 1.0, TimeSpan.FromSeconds(9)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } };
        SceneZoom.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
        SceneZoom.BeginAnimation(ScaleTransform.ScaleYProperty, drift);

        Cover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { BeginTime = TimeSpan.FromMilliseconds(120) });
        var grow = new DoubleAnimation(0.82, 1, TimeSpan.FromMilliseconds(700))
        {
            BeginTime = TimeSpan.FromMilliseconds(120),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 },
        };
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        CoverGlow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0.25, 0.6, TimeSpan.FromSeconds(1.6))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });

        Caption.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(500)) { BeginTime = TimeSpan.FromMilliseconds(380) });
        CaptionShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(600))
        {
            BeginTime = TimeSpan.FromMilliseconds(380),
            EasingFunction = ease,
        });

        Pulse(Pulse1, Pulse1Scale, TimeSpan.FromMilliseconds(700));
        Pulse(Pulse2, Pulse2Scale, TimeSpan.FromMilliseconds(1700));
        SweepShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-140, 420, TimeSpan.FromSeconds(1.3))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
    }

    private static void Pulse(UIElement ring, ScaleTransform scale, TimeSpan delay)
    {
        var period = TimeSpan.FromSeconds(2);
        var widen = new DoubleAnimation(1, 1.35, TimeSpan.FromSeconds(1.8)) { BeginTime = delay, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        var fade = new DoubleAnimationUsingKeyFrames { BeginTime = delay };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.8))));
        foreach (var timeline in new Timeline[] { widen, fade })
        {
            timeline.RepeatBehavior = RepeatBehavior.Forever;
        }

        // Gleicher Takt für beide Teile, damit Ring und Ausblenden zusammenbleiben.
        widen.Duration = fade.Duration = period;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, widen);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, widen);
        ring.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Das Spiel läuft: ein kräftiger Lichtring, das Cover nickt kurz, das Lichtband füllt sich.</summary>
    private void Celebrate()
    {
        SweepShift.BeginAnimation(TranslateTransform.XProperty, null);
        Sweep.Width = Track.Width;
        SweepShift.X = 0;
        if (!Animates)
        {
            return;
        }

        var pop = new DoubleAnimation(1.06, 1, TimeSpan.FromMilliseconds(500)) { EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 4 } };
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        Pulse1Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.8, TimeSpan.FromMilliseconds(900)));
        Pulse1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.8, TimeSpan.FromMilliseconds(900)));
        Pulse1.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(900)));
        Pulse2.BeginAnimation(OpacityProperty, null);
        Pulse2.Opacity = 0;

        // Hinter dem Spiel läuft nichts mehr weiter, damit die Animation beim Spielen keine Leistung kostet.
        CoverGlow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0.45, TimeSpan.FromMilliseconds(600)) { FillBehavior = FillBehavior.HoldEnd });
        var settle = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(800)) { EasingFunction = new SineEase() };
        SceneZoom.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
        SceneZoom.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
    }

    /// <summary>Ruhiges Standbild wie nach dem Start, ohne laufende Animationen.</summary>
    private void Rest()
    {
        Stop();
        Scene.Opacity = 0.6;
        Cover.Opacity = Caption.Opacity = 1;
        CoverScale.ScaleX = CoverScale.ScaleY = 1;
        SceneZoom.ScaleX = SceneZoom.ScaleY = 1;
        CaptionShift.Y = 0;
        Sweep.Width = Track.Width;
        SweepShift.X = 0;
    }

    /// <summary>
    /// Das Spielfenster ist zu: Das Cover leuchtet noch einmal auf, ein letzter Lichtring, das Lichtband leert sich.
    /// Danach atmet das Licht ruhig, bis die Bibliothek bereit ist.
    /// </summary>
    private void Close()
    {
        Rest();
        Hint.Opacity = 0;
        if (!Animates)
        {
            return;
        }

        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        Pulse1Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.6, TimeSpan.FromMilliseconds(800)));
        Pulse1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.6, TimeSpan.FromMilliseconds(800)));
        Pulse1.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, 0, TimeSpan.FromMilliseconds(800)));
        var nod = new DoubleAnimationUsingKeyFrames();
        nod.KeyFrames.Add(new EasingDoubleKeyFrame(1.05, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)), new SineEase()));
        nod.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(600)), new SineEase()));
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, nod);
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, nod);
        Sweep.BeginAnimation(WidthProperty, new DoubleAnimation(Track.Width, 0, TimeSpan.FromMilliseconds(700)) { EasingFunction = easeIn });

        var breathe = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        breathe.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        breathe.KeyFrames.Add(new EasingDoubleKeyFrame(0.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900)), new SineEase()));
        breathe.KeyFrames.Add(new EasingDoubleKeyFrame(0.6, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1800)), new SineEase()));
        breathe.KeyFrames.Add(new EasingDoubleKeyFrame(0.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2700)), new SineEase()));
        CoverGlow.BeginAnimation(DropShadowEffect.OpacityProperty, breathe);
    }

    /// <summary>Die Bibliothek ist vorn: Das Cover zieht sich zusammen, der Titel sinkt ab, alles blendet aus.</summary>
    private void Finish()
    {
        var duration = MainViewModel.SplashFinishDuration;
        if (!Animates)
        {
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration));
            return;
        }

        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        var shrink = new DoubleAnimation(0.55, duration) { EasingFunction = easeIn };
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        CaptionShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(40, duration) { EasingFunction = easeIn });
        var zoomOut = new DoubleAnimation(1.25, duration) { EasingFunction = easeIn };
        SceneZoom.BeginAnimation(ScaleTransform.ScaleXProperty, zoomOut);
        SceneZoom.BeginAnimation(ScaleTransform.ScaleYProperty, zoomOut);
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn } });
    }

    private void Stop()
    {
        foreach (var (element, property) in new (IAnimatable, DependencyProperty)[]
        {
            (Scene, OpacityProperty), (SceneZoom, ScaleTransform.ScaleXProperty), (SceneZoom, ScaleTransform.ScaleYProperty),
            (Cover, OpacityProperty), (CoverScale, ScaleTransform.ScaleXProperty), (CoverScale, ScaleTransform.ScaleYProperty),
            (CoverGlow, DropShadowEffect.OpacityProperty), (Caption, OpacityProperty), (CaptionShift, TranslateTransform.YProperty),
            (Pulse1, OpacityProperty), (Pulse1Scale, ScaleTransform.ScaleXProperty), (Pulse1Scale, ScaleTransform.ScaleYProperty),
            (Pulse2, OpacityProperty), (Pulse2Scale, ScaleTransform.ScaleXProperty), (Pulse2Scale, ScaleTransform.ScaleYProperty),
            (SweepShift, TranslateTransform.XProperty), (Root, OpacityProperty), (Sweep, WidthProperty),
        })
        {
            element.BeginAnimation(property, null);
        }

        Root.Opacity = 1;
        Hint.Opacity = 0.75;
        Scene.Opacity = Cover.Opacity = Caption.Opacity = Pulse1.Opacity = Pulse2.Opacity = 0;
        SceneZoom.ScaleX = SceneZoom.ScaleY = 1.18;
        CoverScale.ScaleX = CoverScale.ScaleY = 0.82;
        CaptionShift.Y = 24;
        Sweep.Width = 140;
        SweepShift.X = -140;
    }
}
