namespace GameLauncher.Core.Services;

/// <summary>Sucht die Programmdateien eines Spiels, um später sein Laufen zu erkennen.</summary>
public static class GameExecutables
{
    private const int MaxDepth = 6;

    /// <summary>Hilfsprogramme, die auch ohne laufendes Spiel aktiv sein können.</summary>
    private static readonly string[] HelperMarkers =
        ["crash", "redist", "setup", "unins", "install", "dotnet", "prereq", "dxsetup", "createdump", "report"];

    public static IReadOnlyList<string> FindNames(string directory)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = MaxDepth,
            IgnoreInaccessible = true,
        };

        return Directory.EnumerateFiles(directory, "*.exe", options)
            .Select(path => Path.GetFileName(path))
            .Where(name => !HelperMarkers.Any(marker => name.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
