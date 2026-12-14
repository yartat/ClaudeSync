using System.Diagnostics;

namespace ClaudeSync;

// The long timeout covers the first upload; hooks have their own, shorter one.
public record Git(string Dir)
{
    public static (int Code, string Out) CloneTo(string url, string dir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
        return new Git(Path.GetDirectoryName(dir)!).Run("clone", "-q", "-c", "core.autocrlf=false", url, dir);
    }

    public (int Code, string Out) Run(params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, // git writes UTF-8 paths
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; // never sit waiting for a password
        foreach (var arg in args) start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(30)))
        {
            process.Kill(entireProcessTree: true);
            return (-1, $"git {args[0]} timed out");
        }
        process.WaitForExit();
        return (process.ExitCode, process.ExitCode == 0 ? output.Result.Trim() : error.Result.Trim());
    }
}
