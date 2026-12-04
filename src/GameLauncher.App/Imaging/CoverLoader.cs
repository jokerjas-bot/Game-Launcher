using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameLauncher.Core.Services;

namespace GameLauncher.App.Imaging;

/// <param name="Image">Auf Kachelgröße verkleinertes Bild.</param>
/// <param name="OriginalWidth">Breite der Originaldatei in Pixeln.</param>
public sealed record LoadedCover(ImageSource Image, int OriginalWidth);

public static class CoverLoader
{
    /// <summary>Breiteste Kachel einschließlich der Vergrößerung unter dem Mauszeiger.</summary>
    private const int LargestTileWidth = 230;

    private static double _displayScale = 1;

    /// <summary>Passt die Bildgröße an die Bildschirmskalierung an. Größere Bilder kosten nur Speicher.</summary>
    public static void UseDisplayScale(double scale) => _displayScale = Math.Max(1, scale);

    /// <summary>Lädt ein Cover außerhalb des UI-Threads. Liefert null, wenn die Datei kein lesbares Bild ist.</summary>
    /// <param name="width">Größte Anzeigebreite auf einem Bildschirm ohne Skalierung.</param>
    public static Task<LoadedCover?> LoadAsync(string path, int width = LargestTileWidth) => Task.Run(() =>
    {
        try
        {
            using var stream = SharedFile.Open(path);
            return Load(stream, path, width);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Cover nicht lesbar: {path}", e);
            return null;
        }
    });

    public static Task<LoadedCover?> LoadAsync(byte[] data) => Task.Run(() => Load(new MemoryStream(data), "Vorschaubild", LargestTileWidth));

    private static LoadedCover? Load(Stream stream, string source, int width)
    {
        var decodeWidth = (int)Math.Ceiling(width * _displayScale);
        try
        {
            var originalWidth = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;

            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (originalWidth > decodeWidth)
            {
                image.DecodePixelWidth = decodeWidth;
            }

            image.EndInit();
            image.Freeze();
            return new LoadedCover(image, originalWidth);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException
                                      or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            Log.Error($"Cover nicht lesbar: {source}", e);
            return null;
        }
    }
}
