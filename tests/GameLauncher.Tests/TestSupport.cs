using System.Runtime.CompilerServices;
using GameLauncher.Core.Services;

namespace GameLauncher.Tests;

internal static class TestSetup
{
    /// <summary>Verhindert, dass Tests in das echte Protokoll oder den echten Cover-Cache schreiben.</summary>
    [ModuleInitializer]
    internal static void UseIsolatedDataFolder() => Environment.SetEnvironmentVariable(
        AppPaths.OverrideVariable, Path.Combine(Path.GetTempPath(), "GameLauncherTests", "data"));
}

/// <summary>Ordner, der nach dem Test wieder verschwindet.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("GameLauncherTest_").FullName;

    public string Write(string relativePath, string content)
    {
        var file = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    public string CreateFolder(string relativePath) =>
        Directory.CreateDirectory(System.IO.Path.Combine(Path, relativePath)).FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
