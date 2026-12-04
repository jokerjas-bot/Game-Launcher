using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameLauncher.App.Imaging;

/// <summary>Liest das große Programmsymbol aus einer EXE-Datei.</summary>
public static class ExecutableIcon
{
    private const int Size = 256;

    public static Task<ImageSource?> LoadAsync(string path) => Task.Run(() => Load(path));

    private static ImageSource? Load(string path)
    {
        var icons = new IntPtr[1];
        if (PrivateExtractIcons(path, 0, Size, Size, icons, null, 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DestroyIcon(icons[0]);
        }
    }

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(
        string file, int index, int width, int height, [Out] IntPtr[] icons, [Out] uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
