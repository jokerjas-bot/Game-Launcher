using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameLauncher.App.Imaging;

/// <summary>Farbstimmung eines Spiels, gewonnen aus seinem Bild.</summary>
/// <param name="Backdrop">Stark weichgezeichnetes, winziges Bild. Vergrößert füllt es das Fenster, ohne Rechenzeit für einen Effekt.</param>
/// <param name="Accent">Kräftigste Farbe, hell genug für dunkle Schrift. Null bei farblosen Bildern.</param>
public sealed record Ambience(ImageSource Backdrop, Color? Accent)
{
    private const int Width = 160;
    private const int HueBins = 24;

    /// <summary>Anteil farbiger Bildpunkte, ab dem ein Bild eine eigene Farbe hat.</summary>
    private const double MinColorShare = 0.02;

    /// <summary>Damit hebt sich dunkle Schrift auf dem Startknopf mindestens im Verhältnis 6 zu 1 ab.</summary>
    public const double MinLuminance = 0.3;

    public static async Task<Ambience?> LoadAsync(string path) =>
        await CoverLoader.LoadAsync(path, Width) is { Image: BitmapSource image } ? await Task.Run(() => Create(image)) : null;

    public static Ambience Create(BitmapSource image)
    {
        var source = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        var (width, height) = (source.PixelWidth, source.PixelHeight);
        var pixels = new byte[width * height * 4];
        source.CopyPixels(pixels, width * 4, 0);
        var accent = FindAccent(pixels);

        var radius = Math.Max(2, width / 10);
        for (var pass = 0; pass < 3; pass++)
        {
            pixels = Blur(pixels, width, height, radius, 4, width * 4);
            pixels = Blur(pixels, height, width, radius, width * 4, 4);
        }

        var backdrop = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        backdrop.Freeze();
        return new Ambience(backdrop, accent);
    }

    /// <summary>Gleitender Mittelwert entlang einer Richtung; dreimal angewendet kommt er einem Gaußfilter nahe.</summary>
    private static byte[] Blur(byte[] pixels, int length, int lines, int radius, int step, int lineStep)
    {
        var result = new byte[pixels.Length];
        for (var line = 0; line < lines; line++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                var start = (line * lineStep) + channel;
                var sum = 0;
                for (var i = -radius; i <= radius; i++)
                {
                    sum += pixels[start + (Math.Clamp(i, 0, length - 1) * step)];
                }

                for (var i = 0; i < length; i++)
                {
                    result[start + (i * step)] = (byte)(sum / ((2 * radius) + 1));
                    sum += pixels[start + (Math.Min(i + radius + 1, length - 1) * step)]
                           - pixels[start + (Math.Max(i - radius, 0) * step)];
                }
            }
        }

        return result;
    }

    private static Color? FindAccent(byte[] pixels)
    {
        var weights = new double[HueBins];
        var saturations = new double[HueBins];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var (hue, saturation, value) = ToHsv(pixels[i + 2], pixels[i + 1], pixels[i]);
            if (saturation < 0.35 || value < 0.3)
            {
                continue; // Grau, Schwarz und Weiß haben keinen verlässlichen Farbton.
            }

            var bin = (int)(hue / 360 * HueBins) % HueBins;
            var weight = saturation * value;
            weights[bin] += weight;
            saturations[bin] += weight * saturation;
        }

        var best = Enumerable.Range(0, HueBins).MaxBy(i => weights[i] + (0.5 * (weights[(i + 1) % HueBins] + weights[(i + HueBins - 1) % HueBins])));
        if (weights[best] < pixels.Length / 4 * MinColorShare)
        {
            return null;
        }

        // Der Farbton kommt vom Bild, die Helligkeit nicht: Dunkle Schrift muss auf jeder Farbe gut lesbar sein.
        var vividness = Math.Clamp(saturations[best] / weights[best], 0.45, 0.82);
        var color = FromHsv((best + 0.5) * 360 / HueBins, vividness, 1);
        while (Luminance(color) < MinLuminance)
        {
            vividness -= 0.03;
            color = FromHsv((best + 0.5) * 360 / HueBins, vividness, 1);
        }

        return color;
    }

    /// <summary>Relative Leuchtdichte nach WCAG.</summary>
    public static double Luminance(Color color)
    {
        return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    private static (double Hue, double Saturation, double Value) ToHsv(byte red, byte green, byte blue)
    {
        double max = Math.Max(red, Math.Max(green, blue));
        double range = max - Math.Min(red, Math.Min(green, blue));
        if (range == 0)
        {
            return (0, 0, max / 255);
        }

        var hue = max == red ? (green - blue) / range : max == green ? 2 + ((blue - red) / range) : 4 + ((red - green) / range);
        return (((hue * 60) + 360) % 360, range / max, max / 255);
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        return Color.FromRgb(Channel(5), Channel(3), Channel(1));

        byte Channel(int offset)
        {
            var position = (offset + (hue / 60)) % 6;
            return (byte)Math.Round(255 * value * (1 - (saturation * Math.Max(0, Math.Min(1, Math.Min(position, 4 - position))))));
        }
    }
}
