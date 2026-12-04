namespace GameLauncher.Core.Services;

/// <summary>Einfaches Textprotokoll zur Fehlersuche. Darf selbst nie einen Fehler auslösen.</summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO  ", message);

    public static void Error(string message, Exception exception) => Write("FEHLER", $"{message}: {exception}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.Root);
                var file = new FileInfo(AppPaths.LogFile);
                if (file.Exists && file.Length > MaxBytes)
                {
                    File.Move(AppPaths.LogFile, AppPaths.LogFile + ".alt", overwrite: true);
                }

                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Ohne Protokoll weiterlaufen.
        }
    }
}
