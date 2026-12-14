namespace ClaudeSync.Tests;

public sealed class SessionsTests : IDisposable
{
    const string Id = "11111111-1111-1111-1111-111111111111";

    readonly Temp tmp = new();
    readonly ProjectLink a = new(@"C:\a\app", []);
    readonly ProjectLink b = new(@"D:\b\app", []);

    string RepoDir => tmp.At("repo", Id);
    string ProjectsA => tmp.At("A", "projects");
    string ProjectsB => tmp.At("B", "projects");
    string FileA => Path.Combine(ProjectsA, "C--a-app", Id + ".jsonl");
    string FileB => Path.Combine(ProjectsB, "D--b-app", Id + ".jsonl");

    public void Dispose() => tmp.Dispose();

    static string Msg(string root, string text) =>
        $$"""{"type":"user","cwd":"{{root.Replace(@"\", @"\\")}}","sessionId":"{{Id}}","message":"{{text}}"}""" + "\n";

    void Write(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    SessionResult SyncA(bool busy = false) =>
        Sessions.Sync(File.Exists(FileA) ? FileA : null, RepoDir, a, ProjectsA, "A", busy);

    SessionResult SyncB(bool busy = false) =>
        Sessions.Sync(File.Exists(FileB) ? FileB : null, RepoDir, b, ProjectsB, "B", busy);

    int Parts => Directory.GetFiles(RepoDir, "*.jsonl.gz").Length;

    [Fact]
    public void PushThenPullOnOtherMachineRewritesCwd()
    {
        Write(FileA, Msg(a.Root, "one"));

        Assert.Equal(SessionResult.Pushed, SyncA());
        Assert.Equal(SessionResult.Pulled, SyncB());

        Assert.Equal(Msg(b.Root, "one"), File.ReadAllText(FileB));
        Assert.Equal(SessionResult.Same, SyncB());
    }

    [Fact]
    public void AppendAddsOnlyOnePart()
    {
        Write(FileA, Msg(a.Root, "one"));
        SyncA();
        File.AppendAllText(FileA, Msg(a.Root, "two"));

        Assert.Equal(SessionResult.Pushed, SyncA());

        Assert.Equal(2, Parts);
        using var gz = new System.IO.Compression.GZipStream(File.OpenRead(Path.Combine(RepoDir, "0002.jsonl.gz")), System.IO.Compression.CompressionMode.Decompress);
        var part = new StreamReader(gz).ReadToEnd();
        Assert.Contains("two", part);
        Assert.DoesNotContain("one", part);
    }

    [Fact]
    public void PartialLastLineIsNotSynced()
    {
        Write(FileA, Msg(a.Root, "one") + """{"type":"user","mess""");

        SyncA();
        SyncB();

        Assert.Equal(Msg(b.Root, "one"), File.ReadAllText(FileB));
        Assert.Equal(SessionResult.Same, SyncA());
    }

    [Fact]
    public void CopiedSessionWithForeignPathsIsSame()
    {
        Write(FileA, Msg(a.Root, "one"));
        SyncA();
        Write(FileB, Msg(a.Root, "one")); // copied through OneDrive: still carries A's paths

        var result = Sessions.Sync(FileB, RepoDir, new ProjectLink(b.Root, [a.Root]), ProjectsB, "B", busy: false);

        Assert.Equal(SessionResult.Same, result);
    }

    [Fact]
    public void DivergedForksOnceAndSettles()
    {
        Write(FileA, Msg(a.Root, "one"));
        SyncA();
        SyncB();
        File.AppendAllText(FileA, Msg(a.Root, "from A"));
        SyncA();
        File.AppendAllText(FileB, Msg(b.Root, "from B"));
        Write(Path.Combine(ProjectsB, "D--b-app", Id, "tool-results", "x.txt"), "x");

        Assert.Equal(SessionResult.Forked, SyncB());

        Assert.Equal(Msg(b.Root, "one") + Msg(b.Root, "from A"), File.ReadAllText(FileB));
        var fork = Assert.Single(Directory.GetFiles(Path.Combine(ProjectsB, "D--b-app"), "*.jsonl"), f => f != FileB);
        var forkId = Path.GetFileNameWithoutExtension(fork);
        var text = File.ReadAllText(fork);
        Assert.Contains("from B", text);
        Assert.DoesNotContain(Id, text);
        Assert.Contains($"\"customTitle\":\"{Id[..8]} (B)\",\"sessionId\":\"{forkId}\"", text);
        Assert.True(File.Exists(Path.Combine(ProjectsB, "D--b-app", forkId, "tool-results", "x.txt")));

        Assert.Equal(SessionResult.Pushed, Sessions.Sync(fork, tmp.At("repo", forkId), b, ProjectsB, "B", false));
        Assert.Equal(SessionResult.Same, Sessions.Sync(fork, tmp.At("repo", forkId), b, ProjectsB, "B", false));
        Assert.Equal(SessionResult.Same, SyncB());
    }

    [Theory]
    [InlineData("from B")]   // diverged
    [InlineData(null)]       // simply behind
    public void BusyFileIsNeverOverwritten(string? localExtra)
    {
        Write(FileA, Msg(a.Root, "one"));
        SyncA();
        SyncB();
        File.AppendAllText(FileA, Msg(a.Root, "from A"));
        SyncA();
        if (localExtra is not null) File.AppendAllText(FileB, Msg(b.Root, localExtra));
        var before = File.ReadAllText(FileB);

        Assert.Equal(SessionResult.Skipped, SyncB(busy: true));

        Assert.Equal(before, File.ReadAllText(FileB));
        Assert.Single(Directory.GetFiles(Path.Combine(ProjectsB, "D--b-app"), "*.jsonl"));
    }
}
