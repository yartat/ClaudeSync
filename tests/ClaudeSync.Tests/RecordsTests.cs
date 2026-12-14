using System.Text;

namespace ClaudeSync.Tests;

public class RecordsTests
{
    static readonly byte[] Line =
        """{"type":"user","message":{"cwd":"C:\\a","content":"C:\\a <b> ї \u003c"},"cwd":"C:\\a\\Мій","sessionId":"s1"}"""u8.ToArray();

    [Fact]
    public void RewritesOnlyTopLevelValuesAndRoundTripsByteExact()
    {
        var canon = Records.Rewrite(Line, c => Paths.ToCanonical(c, [@"C:\a"]));
        var text = Encoding.UTF8.GetString(canon);

        Assert.Contains("\"cwd\":\"$PROJECT/Мій\"", text);
        Assert.Contains("""{"cwd":"C:\\a","content":"C:\\a <b> ї \u003c"}""", text);
        Assert.Equal(Line, Records.Rewrite(canon, c => Paths.ToLocal(c, @"C:\a")));
    }

    [Fact]
    public void RewritesSessionIdAndReadsValues()
    {
        var changed = Records.Rewrite(Line, sessionId: _ => "s2");
        Assert.Equal("s2", Records.Get(changed, "sessionId"));
        Assert.Equal(@"C:\a\Мій", Records.Get(changed, "cwd"));
        Assert.Null(Records.Get(changed, "content"));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""["cwd","C:\\a"]""")]
    [InlineData("""{"cwd": "C:\\a", "broken""")]
    public void LeavesAnythingElseUnchanged(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(bytes, Records.Rewrite(bytes, _ => "x", _ => "y"));
    }
}
