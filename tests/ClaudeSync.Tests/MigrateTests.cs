using System.Diagnostics;

namespace ClaudeSync.Tests;

public sealed class MigrateTests : IDisposable
{
    readonly Temp tmp = new();
    public void Dispose() => tmp.Dispose();

    ClaudePaths Claude => new(tmp.At("claude"));

    string Junction(string name, string target)
    {
        var link = Path.Combine(Claude.Projects, name);
        Directory.CreateDirectory(Claude.Projects);
        using var mklink = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
        return link;
    }

    [Fact]
    public void MigrateReplacesJunctionAndKeepsTarget()
    {
        var target = tmp.At("shared", "app");
        tmp.Write(@"shared\app\s.jsonl", "line");
        tmp.Write(@"shared\app\memory\m.md", "fact");
        var link = Junction("D--app", target);
        var output = new StringWriter();

        Commands.Run(["migrate"], Claude, output);
        Assert.NotNull(new DirectoryInfo(link).LinkTarget); // listing changes nothing

        Assert.Equal(0, Commands.Run(["migrate", "--apply"], Claude, output));

        Assert.Null(new DirectoryInfo(link).LinkTarget);
        Assert.Equal("fact", File.ReadAllText(Path.Combine(link, "memory", "m.md")));
        Assert.Equal("line", File.ReadAllText(Path.Combine(target, "s.jsonl")));
        Assert.Single(Directory.GetDirectories(Claude.Projects));
    }

    [Fact]
    public void BrokenJunctionIsLeft()
    {
        var target = tmp.At("gone");
        Directory.CreateDirectory(target);
        var link = Junction("D--gone", target);
        Directory.Delete(target);
        var output = new StringWriter();

        Commands.Run(["migrate", "--apply"], Claude, output);

        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
        Assert.Contains("missing", output.ToString());
    }
}
