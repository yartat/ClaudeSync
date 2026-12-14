namespace ClaudeSync.Tests;

public sealed class CommandsTests : IDisposable
{
    readonly Temp tmp = new();
    public void Dispose() => tmp.Dispose();

    ClaudePaths Paths_ => new(tmp.Dir);
    static readonly SyncReport Ok = new(0, 0, 0, [], null);

    static void TouchPending(ClaudePaths paths) =>
        File.SetLastWriteTimeUtc(Path.Combine(paths.SyncDir, "pending"), DateTime.UtcNow.AddSeconds(1));

    [Fact]
    public void WorkerSyncsTrailingTurn()
    {
        var calls = 0;
        Commands.Worker(Paths_, () =>
        {
            if (++calls == 1) TouchPending(Paths_); // a reply finished while we were syncing
            else File.SetLastWriteTimeUtc(Path.Combine(Paths_.SyncDir, "pending"), DateTime.UtcNow.AddHours(-1));
            return Ok;
        }, _ => { });

        Assert.Equal(2, calls);
    }

    [Fact]
    public void WorkerRetriesWhileAnotherSyncRuns()
    {
        var calls = 0;
        Commands.Worker(Paths_, () => ++calls == 1 ? Ok with { Error = SyncEngine.Busy } : Ok, _ => { });

        Assert.Equal(2, calls);
    }

    [Fact]
    public void SetupRefusesPublicRepo()
    {
        var output = new StringWriter();

        var code = Commands.Setup(Paths_, "git@github.com:o/r.git", "A", _ => "PUBLIC", output);

        Assert.NotEqual(0, code);
        Assert.Contains("public", output.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Null(Config.Load(Paths_));
        Assert.False(Directory.Exists(Path.Combine(Paths_.SyncDir, "repo")));
    }

    [Fact]
    public void HookStartIsSilentWhenNotConfigured()
    {
        var output = new StringWriter();

        Assert.Equal(0, Commands.Run(["hook", "start", "--current", "x"], Paths_, output));
        Assert.Equal("", output.ToString());
    }

    [Fact]
    public void OpenBuildsCommandInProjectFolder()
    {
        var work = tmp.At("work");
        Directory.CreateDirectory(work);
        tmp.Write(@"projects\P\abc.jsonl", $$"""{"cwd":"{{work.Replace(@"\", @"\\")}}"}""" + "\n");

        var start = Commands.OpenCommand(Paths_, "abc")!;

        Assert.Equal(("claude", work), (start.FileName, start.WorkingDirectory));
        Assert.Equal(["--desktop", "--resume", "abc"], start.ArgumentList);
        Assert.True(start.UseShellExecute);
        Assert.Null(Commands.OpenCommand(Paths_, "missing"));
    }
}
