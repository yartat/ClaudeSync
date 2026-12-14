namespace ClaudeSync.Tests;

public class ProjectsTests
{
    [Theory]
    [InlineData("git@github.com:Owner/Repo.git")]
    [InlineData("https://github.com/owner/repo")]
    [InlineData("https://github.com/owner/repo.git/")]
    [InlineData("ssh://git@github.com:22/owner/repo.git")]
    public void KeyFromRemoteIsTheSameForEverySpelling(string url) =>
        Assert.Equal("github.com__owner__repo", Projects.KeyFromRemote(url));

    [Fact]
    public void DiscoverMatchesAliasThenRemoteAndSkipsScratch()
    {
        using var tmp = new Temp();
        var paths = new ClaudePaths(tmp.Dir);
        tmp.Write(@"projects\C--old-app\1.jsonl", """{"type":"mode"}""" + "\n" + """{"cwd":"C:\\old\\app"}""" + "\n");
        tmp.Write(@"projects\D--lib\1.jsonl", """{"cwd":"D:\\lib"}""" + "\n");
        tmp.Write(@"projects\D--plain\1.jsonl", """{"cwd":"D:\\plain"}""" + "\n");
        tmp.Write(@"projects\C--x-scratch-workspaces-y\1.jsonl", """{"cwd":"D:\\lib"}""" + "\n");
        var config = new Config("url", "A", new() { ["app"] = new ProjectLink(@"D:\new\app", [@"C:\old\app"]) });

        var found = Projects.Discover(paths, config, cwd => cwd == @"D:\lib" ? "git@h:o/lib.git" : null);

        Assert.Equal(
            [new LocalProject("app", "C--old-app", @"C:\old\app"), new LocalProject("h__o__lib", "D--lib", @"D:\lib")],
            found.OrderBy(p => p.Key));
    }

    [Fact]
    public void ConfigRoundTrips()
    {
        using var tmp = new Temp();
        var paths = new ClaudePaths(tmp.Dir);
        Assert.Null(Config.Load(paths));
        new Config("url", "A", new() { ["app"] = new ProjectLink(@"D:\a", []) }).Save(paths);

        var loaded = Config.Load(paths)!;

        Assert.Equal(("url", "A", @"D:\a"), (loaded.RepoUrl, loaded.Machine, loaded.Projects["app"].Root));
        Assert.Equal([@"D:\a"], loaded.Projects["app"].Roots);
    }
}
