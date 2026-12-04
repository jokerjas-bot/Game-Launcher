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
    /// <summary>Reicht für die größte Kachel auch bei hoher Bildschirmskalierung und spart Arbeitsspeicher.</summary>
    private const int DecodeWidth = 420;

    /// <summary>Lädt ein Cover außerhalb des UI-Threads. Liefert null, wenn die Datei kein lesbares Bild ist.</summary>
    public static Task<LoadedCover?> LoadAsync(string path) => Task.Run(() => Load(path));

    private static LoadedCover? Load(string path)
    {
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            var originalWidth = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;

            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (originalWidth > DecodeWidth)
            {
                image.DecodePixelWidth = DecodeWidth;
            }

            image.EndInit();
            image.Freeze();
            return new LoadedCover(image, originalWidth);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
                                      or FileFormatException or ArgumentException or OverflowException)
        {
            Log.Error($"Cover nicht lesbar: {path}", e);
            return null;
        }
    }
}
