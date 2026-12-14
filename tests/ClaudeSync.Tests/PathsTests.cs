namespace ClaudeSync.Tests;

public class PathsTests
{
    [Fact]
    public void ProjectDirNameReplacesEveryOtherCharacter() =>
        Assert.Equal("D--Work-My-Projects-MediaToolkit-NET",
            Paths.ProjectDirName(@"D:\Work\My\Projects\MediaToolkit.NET"));

    [Theory]
    [InlineData(@"c:\Work\Мій проект\src", @"C:\Work\Мій проект", "$PROJECT/src")]
    [InlineData(@"C:\Work\app", @"C:\Work\app\", "$PROJECT")]
    [InlineData(@"C:\Work\app2", @"C:\Work\app", null)]
    public void ToCanonicalMatchesWholeSegmentsIgnoringCase(string cwd, string root, string? expected) =>
        Assert.Equal(expected, Paths.ToCanonical(cwd, [root]));

    [Fact]
    public void LongestRootWins() =>
        Assert.Equal("$PROJECT", Paths.ToCanonical(@"C:\a\b", [@"C:\a", @"C:\a\b"]));

    [Fact]
    public void ToLocalJoinsUnderRoot()
    {
        Assert.Equal(@"D:\x y\src", Paths.ToLocal("$PROJECT/src", @"D:\x y"));
        Assert.Equal(@"D:\x y", Paths.ToLocal("$PROJECT", @"D:\x y"));
        Assert.Null(Paths.ToLocal(@"C:\elsewhere", @"D:\x y"));
    }
}
