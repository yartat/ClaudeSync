namespace ClaudeSync.Tests;

/// <summary>Cases found reviewing the whole branch.</summary>
public sealed class ReviewTests : IDisposable
{
    readonly TwoMachines m = new();
    public void Dispose() => m.Dispose();

    static string Cwd(string cwd) => $$"""{"cwd":"{{cwd.Replace(@"\", @"\\")}}"}""" + "\n";

    [Fact]
    public void ProjectIsFoundWhenNewestSessionCarriesAnotherMachinesPath()
    {
        using var tmp = new Temp();
        var old = tmp.Write(@"projects\X\1.jsonl", Cwd(@"D:\here\app"));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        tmp.Write(@"projects\X\2.jsonl", Cwd(@"C:\foreign\app"));

        var found = Projects.Discover(new ClaudePaths(tmp.Dir), new Config("u", "A", []),
            cwd => cwd == @"D:\here\app" ? "git@h:o/app.git" : null);

        Assert.Equal(new LocalProject("h__o__app", "X", @"D:\here\app"), Assert.Single(found));
    }

    [Fact]
    public void ForeignFolderWithTheSameNameBecomesAnAlias()
    {
        using var tmp = new Temp();
        var work = tmp.At("app");
        Directory.CreateDirectory(work);
        tmp.Write(@"claude\projects\X\1.jsonl", Cwd(@"C:\old\app"));
        tmp.Write(@"claude\projects\X\3.jsonl", Cwd(@"C:\old\other"));
        tmp.Write(@"claude\projects\X\2.jsonl", Cwd(work));
        var config = new Config("u", "A", new() { ["app"] = new ProjectLink(work, []) });

        var (_, foreign) = SyncEngine.LinkDiscovered(new ClaudePaths(tmp.At("claude")), config);

        Assert.Equal([@"C:\old\app"], config.Projects["app"].Aliases);
        Assert.Equal([@"C:\old\other"], foreign);
    }

    [Fact]
    public void GitPathsWithCyrillicSurvive()
    {
        using var tmp = new Temp();
        var repo = tmp.At("Мій проект");
        Directory.CreateDirectory(repo);
        var git = new Git(repo);
        git.Run("init", "-q");

        var (code, top) = git.Run("rev-parse", "--show-toplevel");

        Assert.Equal(0, code);
        Assert.EndsWith("Мій проект", top);
    }

    [Fact]
    public void UnchangedSessionIsNotReadAgain()
    {
        var file = TwoMachines.SessionFile(m.A, TwoMachines.RootA);
        TwoMachines.Append(file, TwoMachines.Msg(TwoMachines.RootA, "one"));
        Assert.Null(SyncEngine.Run(m.A, null).Error);
        var stamp = File.GetLastWriteTimeUtc(file);

        // Same length and time: only a pass that reads the content would notice.
        File.WriteAllText(file, TwoMachines.Msg(TwoMachines.RootA, "two"));
        File.SetLastWriteTimeUtc(file, stamp);
        Assert.Equal(0, SyncEngine.Run(m.A, null).Forked);

        File.WriteAllText(file, TwoMachines.Msg(TwoMachines.RootA, "one") + TwoMachines.Msg(TwoMachines.RootA, "three"));
        TwoMachines.Age(file);
        Assert.Equal(1, SyncEngine.Run(m.A, null).Pushed);
    }

    static void Dangle(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateDirectory(target);
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true })!;
        mklink.WaitForExit();
        Directory.Delete(target);
    }

    [Fact]
    public void BrokenJunctionDoesNotStopTheSync()
    {
        Dangle(Path.Combine(m.A.Projects, "C--broken"), m.Tmp.At("gone"));
        TwoMachines.Append(TwoMachines.SessionFile(m.A, TwoMachines.RootA), TwoMachines.Msg(TwoMachines.RootA, "one"));

        var report = SyncEngine.Run(m.A, null);

        Assert.Null(report.Error);
        Assert.Equal(1, report.Pushed);
    }

    [Fact]
    public void ProjectWhoseFolderIsABrokenJunctionIsSkipped()
    {
        TwoMachines.Append(TwoMachines.SessionFile(m.A, TwoMachines.RootA), TwoMachines.Msg(TwoMachines.RootA, "one"));
        Assert.Null(SyncEngine.Run(m.A, null).Error);
        Dangle(Path.Combine(m.B.Projects, Paths.ProjectDirName(TwoMachines.RootB)), m.Tmp.At("gone"));

        var report = SyncEngine.Run(m.B, null);

        Assert.Null(report.Error);
        Assert.Equal(0, report.Pulled);
    }

    [Fact]
    public void LinkToTheProjectFolderBecomesAnAlias()
    {
        using var tmp = new Temp();
        var root = tmp.At("real", "app");
        var shortcut = tmp.At("short", "other-name");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.GetDirectoryName(shortcut)!);
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", ["/c", "mklink", "/J", shortcut, root]) { RedirectStandardOutput = true })!)
            mklink.WaitForExit();
        tmp.Write(@"claude\projects\X\1.jsonl", Cwd(shortcut));
        tmp.Write(@"claude\projects\X\2.jsonl", Cwd(root));
        var config = new Config("u", "A", new() { ["app"] = new ProjectLink(root, []) });

        var (_, foreign) = SyncEngine.LinkDiscovered(new ClaudePaths(tmp.At("claude")), config);

        Assert.Equal([shortcut], config.Projects["app"].Aliases);
        Assert.Empty(foreign);
    }

    [Theory]
    [InlineData("hook", "start")]
    [InlineData("worker", null)]
    public void HooksWaitForTheFirstManualSync(string verb, string? sub)
    {
        TwoMachines.Append(TwoMachines.SessionFile(m.A, TwoMachines.RootA), TwoMachines.Msg(TwoMachines.RootA, "one"));
        string[] args = sub is null ? [verb] : [verb, sub];

        Assert.Equal(0, Commands.Run(args, m.A, new StringWriter()));

        Assert.False(Directory.Exists(Path.Combine(m.A.SyncDir, "repo", "projects")));
    }

    [Fact]
    public void ProjectStoredThroughALinkIsNotSynced()
    {
        var shared = m.Tmp.At("cloud", "project");
        var link = Path.Combine(m.A.Projects, Paths.ProjectDirName(TwoMachines.RootA));
        Directory.CreateDirectory(shared);
        Directory.CreateDirectory(m.A.Projects);
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, shared]) { RedirectStandardOutput = true })!)
            mklink.WaitForExit();
        TwoMachines.Append(TwoMachines.SessionFile(m.B, TwoMachines.RootB), TwoMachines.Msg(TwoMachines.RootB, "one"));
        Assert.Null(SyncEngine.Run(m.B, null).Error);

        var report = SyncEngine.Run(m.A, null);

        Assert.Null(report.Error);
        Assert.Equal(0, report.Pulled);
        Assert.Single(report.Shared);
        Assert.Empty(Directory.GetFiles(shared));
    }

    [Fact]
    public void PathStoredRawByAnotherMachineDoesNotFork()
    {
        // A does not know B's path, so it reaches the repo untranslated.
        TwoMachines.Append(TwoMachines.SessionFile(m.A, TwoMachines.RootA), TwoMachines.Msg(TwoMachines.RootB, "one"));
        Assert.Null(SyncEngine.Run(m.A, null).Error);
        var local = TwoMachines.SessionFile(m.B, TwoMachines.RootB);
        TwoMachines.Append(local, TwoMachines.Msg(TwoMachines.RootB, "one"));
        File.SetLastWriteTimeUtc(local, DateTime.UtcNow.AddHours(-1));

        var report = SyncEngine.Run(m.B, null);

        Assert.Null(report.Error);
        Assert.Equal(0, report.Forked);
    }
}
