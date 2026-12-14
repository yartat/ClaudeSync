namespace ClaudeSync.Tests;

public sealed class ExtrasTests : IDisposable
{
    readonly Temp tmp = new();
    public void Dispose() => tmp.Dispose();

    static string Read(string path) => File.ReadAllText(path);

    [Fact]
    public void FilesCopyBothWaysAndAreNeverDeleted()
    {
        tmp.Write(@"local\tool-results\a.txt", "a");
        tmp.Write(@"repo\subagents\b.jsonl", "longer");
        tmp.Write(@"local\subagents\b.jsonl", "long");

        Extras.SyncFiles(tmp.At("local"), tmp.At("repo"));

        Assert.Equal("a", Read(tmp.At("repo", "tool-results", "a.txt")));
        Assert.Equal("longer", Read(tmp.At("local", "subagents", "b.jsonl")));
    }

    void Memory(Dictionary<string, string> hashes, DateTimeOffset repoTime) =>
        Extras.SyncMemory(tmp.At("local"), tmp.At("repo"), hashes, "app/", "B", _ => repoTime);

    [Fact]
    public void MemoryTakesTheSideThatChanged()
    {
        var hashes = new Dictionary<string, string>();
        var local = tmp.Write(@"local\m.md", "1");
        Memory(hashes, DateTimeOffset.UtcNow);
        var repo = tmp.At("repo", "m.md");
        Assert.Equal("1", Read(repo));

        File.WriteAllText(repo, "from repo");
        Memory(hashes, DateTimeOffset.UtcNow);
        Assert.Equal("from repo", Read(local));

        File.WriteAllText(local, "from local");
        Memory(hashes, DateTimeOffset.UtcNow);
        Assert.Equal("from local", Read(repo));

        File.Delete(local);
        Memory(hashes, DateTimeOffset.UtcNow);
        Assert.Equal("from local", Read(local));
    }

    [Fact]
    public void MemoryChangedOnBothSidesKeepsNewerAndSavesTheOther()
    {
        var hashes = new Dictionary<string, string>();
        var local = tmp.Write(@"local\m.md", "base");
        Memory(hashes, DateTimeOffset.UtcNow);
        File.WriteAllText(local, "mine");
        File.WriteAllText(tmp.At("repo", "m.md"), "theirs");

        Memory(hashes, DateTimeOffset.UtcNow.AddHours(1));

        Assert.Equal("theirs", Read(local));
        Assert.Equal("mine", Read(tmp.At("local", "m.B.md")));
        Assert.Equal("mine", Read(tmp.At("repo", "m.B.md")));
    }

    static string Entry(string project, string display) =>
        $$"""{"display":"{{display}}","timestamp":1,"project":"{{project.Replace(@"\", @"\\")}}","sessionId":"s"}""" + "\n";

    [Fact]
    public void HistoryTravelsOnceWithLocalPathsAndOnlyForLinkedProjects()
    {
        var historyA = tmp.Write(@"A\history.jsonl", Entry(@"C:\a\app", "hello ї") + Entry(@"C:\other", "private"));
        var historyB = tmp.Write(@"B\history.jsonl", Entry(@"E:\mine", "own").TrimEnd('\n'));
        var repo = tmp.At("repo");
        var a = new Config("u", "A", new() { ["app"] = new ProjectLink(@"C:\a\app", []) });
        var b = new Config("u", "B", new() { ["app"] = new ProjectLink(@"D:\b\app", []) });

        Extras.SyncHistory(historyA, repo, "A", a);
        Extras.SyncHistory(historyB, repo, "B", b);
        Extras.SyncHistory(historyB, repo, "B", b);

        var lines = File.ReadAllLines(historyB);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"own\"", lines[0]);
        Assert.Contains(@"D:\\b\\app", lines[1]);
        Assert.Contains("hello ї", lines[1]);
        Assert.DoesNotContain("projectKey", lines[1]);
        Assert.DoesNotContain("private", Read(Path.Combine(repo, "A.jsonl")));
    }
}
