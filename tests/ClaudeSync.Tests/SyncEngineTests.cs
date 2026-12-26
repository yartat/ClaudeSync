namespace ClaudeSync.Tests;

/// <summary>Two machines and a bare remote, all inside one temp folder.</summary>
public sealed class TwoMachines : IDisposable
{
    public const string Id = "22222222-2222-2222-2222-222222222222";
    public readonly Temp Tmp = new();
    public readonly string Remote;
    public readonly ClaudePaths A, B;
    public const string RootA = @"C:\work\a\app", RootB = @"D:\work\b\app";

    public TwoMachines()
    {
        Remote = Tmp.At("remote.git");
        Assert.Equal(0, new Git(Tmp.Dir).Run("init", "--bare", "-q", Remote).Code);
        A = Machine("A", RootA);
        B = Machine("B", RootB);
    }

    ClaudePaths Machine(string name, string root)
    {
        var paths = new ClaudePaths(Tmp.At(name));
        Assert.Equal(0, Git.CloneTo(Remote, Path.Combine(paths.SyncDir, "repo")).Code);
        new Config(Remote, name, new() { ["app"] = new ProjectLink(root, []) }).Save(paths);
        return paths;
    }

    public static string SessionFile(ClaudePaths paths, string root, string id = Id) =>
        Path.Combine(paths.Projects, Paths.ProjectDirName(root), id + ".jsonl");

    public static string Msg(string root, string text) =>
        $$"""{"type":"user","cwd":"{{root.Replace(@"\", @"\\")}}","sessionId":"{{Id}}","message":{"content":"{{text}}"} }""" + "\n";

    public static void Append(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, content);
        Age(file);
    }

    /// <summary>Makes a file look idle: recently written ones are never overwritten.</summary>
    public static void Age(string file) => File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));

    public void Dispose() => Tmp.Dispose();
}

public sealed class SyncEngineTests : IDisposable
{
    readonly TwoMachines m = new();
    public void Dispose() => m.Dispose();

    static SyncReport Run(ClaudePaths paths, Action? beforePush = null)
    {
        var report = SyncEngine.Run(paths, null, beforePush);
        Assert.Null(report.Error);
        return report;
    }

    [Fact]
    public void SessionTravelsAToBAndBack()
    {
        var fileA = TwoMachines.SessionFile(m.A, TwoMachines.RootA);
        var fileB = TwoMachines.SessionFile(m.B, TwoMachines.RootB);
        TwoMachines.Append(fileA, TwoMachines.Msg(TwoMachines.RootA, "one"));
        TwoMachines.Append(Path.Combine(Path.GetDirectoryName(fileA)!, "memory", "MEMORY.md"), "fact");

        Assert.Equal(1, Run(m.A).Pushed);
        Assert.Equal(1, Run(m.B).Pulled);
        Assert.Equal(TwoMachines.Msg(TwoMachines.RootB, "one"), File.ReadAllText(fileB));
        Assert.Equal("fact", File.ReadAllText(Path.Combine(Path.GetDirectoryName(fileB)!, "memory", "MEMORY.md")));
        Assert.Equal(TwoMachines.Id, Assert.Single(SyncState.Load(m.B).Arrived).Id);

        TwoMachines.Append(fileB, TwoMachines.Msg(TwoMachines.RootB, "two"));
        Run(m.B);
        TwoMachines.Age(fileA);
        Run(m.A);

        Assert.Equal(TwoMachines.Msg(TwoMachines.RootA, "one") + TwoMachines.Msg(TwoMachines.RootA, "two"),
            File.ReadAllText(fileA));
    }

    [Fact]
    public void ConcurrentPushRetries()
    {
        const string other = "33333333-3333-3333-3333-333333333333";
        TwoMachines.Append(TwoMachines.SessionFile(m.A, TwoMachines.RootA), TwoMachines.Msg(TwoMachines.RootA, "a"));
        TwoMachines.Append(TwoMachines.SessionFile(m.B, TwoMachines.RootB, other), TwoMachines.Msg(TwoMachines.RootB, "b"));
        TwoMachines.Append(Path.Combine(m.A.Projects, Paths.ProjectDirName(TwoMachines.RootA), "memory", "n.md"), "kept");
        var raced = false;

        Run(m.A, beforePush: () =>
        {
            if (raced) return;
            raced = true;
            Run(m.B);
        });

        Assert.True(raced);
        TwoMachines.Age(TwoMachines.SessionFile(m.B, TwoMachines.RootB, other));
        Run(m.B);
        Assert.True(File.Exists(TwoMachines.SessionFile(m.B, TwoMachines.RootB)));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(m.B.Projects, Paths.ProjectDirName(TwoMachines.RootB), "memory", "n.md")));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(m.A.Projects, Paths.ProjectDirName(TwoMachines.RootA), "memory", "n.md")));
    }

    [Fact]
    public void OfflineLeavesLocalUntouched()
    {
        var file = TwoMachines.SessionFile(m.A, TwoMachines.RootA);
        TwoMachines.Append(file, TwoMachines.Msg(TwoMachines.RootA, "one"));
        Directory.Move(m.Remote, m.Remote + ".gone");

        var report = SyncEngine.Run(m.A, null);

        Assert.NotNull(report.Error);
        Assert.Equal(TwoMachines.Msg(TwoMachines.RootA, "one"), File.ReadAllText(file));
        Assert.Equal(report.Error, SyncState.Load(m.A).LastError);
    }

    [Fact]
    public void UnlinkedProjectIsReported()
    {
        TwoMachines.Append(TwoMachines.SessionFile(m.A, TwoMachines.RootA), TwoMachines.Msg(TwoMachines.RootA, "one"));
        Run(m.A);
        new Config(m.Remote, "B", []).Save(m.B);

        var report = Run(m.B);

        Assert.Equal(["app"], report.Unlinked);
        Assert.False(Directory.Exists(m.B.Projects));
    }

    [Fact]
    public void ExcludedSessionLeavesTheRepoAndStaysLocal()
    {
        var fileA = TwoMachines.SessionFile(m.A, TwoMachines.RootA);
        var fileB = TwoMachines.SessionFile(m.B, TwoMachines.RootB);
        TwoMachines.Append(fileA, TwoMachines.Msg(TwoMachines.RootA, "one"));
        Run(m.A);
        Run(m.B);
        var repoDir = Path.Combine(m.A.SyncDir, "repo", "projects", "app", "sessions", TwoMachines.Id);

        Assert.Equal(0, Commands.Run(["exclude", TwoMachines.Id], m.A, TextWriter.Null));

        Assert.False(Directory.Exists(repoDir));
        Assert.True(File.Exists(fileA));

        // B still has its copy and more to say: neither goes back to the repo.
        TwoMachines.Append(fileB, TwoMachines.Msg(TwoMachines.RootB, "two"));
        Assert.Equal(0, Run(m.B).Pushed);
        Run(m.A);
        Assert.False(Directory.Exists(repoDir));
        Assert.Equal(TwoMachines.Msg(TwoMachines.RootA, "one"), File.ReadAllText(fileA));
    }

    [Fact]
    public void SessionArchivedInTheDesktopAppIsExcluded()
    {
        const string twice = "33333333-3333-3333-3333-333333333333";
        var fileA = TwoMachines.SessionFile(m.A, TwoMachines.RootA);
        var other = TwoMachines.SessionFile(m.A, TwoMachines.RootA, twice);
        TwoMachines.Append(fileA, TwoMachines.Msg(TwoMachines.RootA, "one"));
        TwoMachines.Append(other, TwoMachines.Msg(TwoMachines.RootA, "kept"));
        Run(m.A);
        var sessions = Path.Combine(m.A.SyncDir, "repo", "projects", "app", "sessions");
        var index = m.Tmp.At("desktop");
        Directory.CreateDirectory(Path.Combine(index, "account", "org"));
        void Entry(string name, string id, bool archived) => File.WriteAllText(
            Path.Combine(index, "account", "org", $"local_{name}.json"),
            $$"""{"cliSessionId":"{{id}}","isArchived":{{(archived ? "true" : "false")}}}""");
        Entry("a", TwoMachines.Id, true);
        // An old entry of a session that is open under another one does not count.
        Entry("b", twice, true);
        Entry("c", twice, false);
        File.WriteAllText(Path.Combine(index, "account", "org", "local_broken.json"), "{");

        Run(m.A with { DesktopSessions = [index] });

        Assert.False(Directory.Exists(Path.Combine(sessions, TwoMachines.Id)));
        Assert.True(Directory.Exists(Path.Combine(sessions, twice)));
        Assert.True(File.Exists(fileA));
    }

    [Fact]
    public void ExcludeWantsAFullSessionId() =>
        Assert.Equal(2, Commands.Run(["exclude", "22222222"], m.A, TextWriter.Null));

    [Fact]
    public void CredentialsNeverReachTheRepo()
    {
        File.WriteAllText(Path.Combine(m.A.Root, ".credentials.json"), "secret-token");
        TwoMachines.Append(TwoMachines.SessionFile(m.A, TwoMachines.RootA), TwoMachines.Msg(TwoMachines.RootA, "one"));

        Run(m.A);

        var repo = Path.Combine(m.A.SyncDir, "repo");
        Assert.DoesNotContain(Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories),
            f => f.Contains("credentials"));
    }
}
