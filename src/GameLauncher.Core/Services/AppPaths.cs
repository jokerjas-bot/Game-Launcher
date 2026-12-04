namespace GameLauncher.Core.Services;

/// <summary>Speicherorte der App. Alles liegt im lokalen Benutzerprofil.</summary>
public static class AppPaths
{
    /// <summary>Über diese Umgebungsvariable nutzen Tests einen eigenen Ordner statt der echten Daten.</summary>
    public const string OverrideVariable = "GAMELAUNCHER_DATA";

    public static string Root { get; } =
        Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLauncher");

    public static string Covers { get; } = Path.Combine(Root, "Covers");

    public static string Updates { get; } = Path.Combine(Root, "Updates");

    public static string Database { get; } = Path.Combine(Root, "library.db");

    public static string LogFile { get; } = Path.Combine(Root, "log.txt");
}
