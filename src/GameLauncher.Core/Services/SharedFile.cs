namespace GameLauncher.Core.Services;

/// <summary>Liest Dateien, in die ein laufender Store-Client gleichzeitig schreiben darf.</summary>
public static class SharedFile
{
    public static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static string ReadText(string path)
    {
        using var reader = new StreamReader(Open(path));
        return reader.ReadToEnd();
    }
}
