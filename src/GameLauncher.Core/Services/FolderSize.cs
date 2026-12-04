namespace GameLauncher.Core.Services;

public static class FolderSize
{
    /// <summary>Summe aller Dateigrößen. Liest nur das Dateiverzeichnis, keine Inhalte.</summary>
    public static long Measure(string directory, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var total = 0L;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += file.Length;
        }

        return total;
    }
}
