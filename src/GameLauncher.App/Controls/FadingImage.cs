using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GameLauncher.App.Controls;

/// <summary>Füllt seine Fläche mit einem Bild und blendet beim Wechsel weich zum nächsten über.</summary>
public sealed class FadingImage : Grid
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(FadingImage), new PropertyMetadata(null, (d, _) => ((FadingImage)d).OnSourceChanged()));

    private static readonly Duration FadeDuration = TimeSpan.FromMilliseconds(320);

    /// <summary>
    /// Beim Blättern ist kurz kein Bild gesetzt, bis das nächste geladen ist. So lange bleibt das alte stehen,
    /// damit die Fläche nicht zwischendurch schwarz wird.
    /// </summary>
    private readonly DispatcherTimer _clearTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };

    public FadingImage()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        _clearTimer.Tick += (_, _) =>
        {
            _clearTimer.Stop();
            FadeTo(null);
        };
        Unloaded += (_, _) => _clearTimer.Stop();
    }

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private void OnSourceChanged()
    {
        _clearTimer.Stop();
        if (Source is { } source)
        {
            FadeTo(source);
        }
        else
        {
            _clearTimer.Start();
        }
    }

    private void FadeTo(ImageSource? source)
    {
        var previous = Children.Cast<UIElement>().ToList();
        var next = new Border();
        if (source is not null)
        {
            next.Background = new ImageBrush(source) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            RenderOptions.SetBitmapScalingMode(next, BitmapScalingMode.HighQuality);
            Children.Add(next);
        }

        if (!SystemParameters.ClientAreaAnimation)
        {
            previous.ForEach(Children.Remove);
            return;
        }

        // Das neue Bild wird über das alte geblendet. Gibt es kein neues, blendet das alte selbst aus.
        var fade = source is null ? new DoubleAnimation(0, FadeDuration) : new DoubleAnimation(0, 1, FadeDuration);
        fade.Completed += (_, _) => previous.ForEach(Children.Remove);
        foreach (var element in source is null ? previous : [next])
        {
            element.BeginAnimation(OpacityProperty, fade);
        }
    }
}
