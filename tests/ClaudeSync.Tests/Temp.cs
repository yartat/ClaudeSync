namespace ClaudeSync.Tests;

/// <summary>A temporary directory that is removed after the test.</summary>
public sealed class Temp : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("claudesync-").FullName;

    public string At(params string[] parts) => Path.Combine([Dir, .. parts]);

    public string Write(string relative, string content)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        // git marks its objects read-only, which blocks a plain recursive delete.
        foreach (var file in Directory.EnumerateFiles(Dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(Dir, recursive: true);
    }
}
