namespace Dsh.Session.Tests;

/// <summary>上游 <c>session/session-title/src/normalize.ts</c> 的纯规范化判据。</summary>
public sealed class SessionTitleTextTests
{
    [Fact]
    public void T417NormalizeStripsTerminalControlsAndCollapsesWhitespace()
    {
        var input = "\u001B]0;leaked\u0007first\u001B[31m red \u001B[0m \u200Bline\n feed";

        Assert.Equal("first red line feed", SessionTitleText.Normalize(input, 100));
    }

    [Fact]
    public void T418TruncationNeverSplitsAUtf8CodePoint()
    {
        Assert.Equal("a", SessionTitleText.TruncateUtf8("a😀b", 4));
        Assert.Equal("a😀", SessionTitleText.TruncateUtf8("a😀b", 5));
        Assert.Equal("a😀b", SessionTitleText.TruncateUtf8("a😀b", 6));
    }

    [Fact]
    public void T419FallbackHonorsBothWordAndByteBudgets()
    {
        var input = "  first\t second   third  fourth ";

        Assert.Equal("first second third", SessionTitleText.Fallback(input, 3, 40));
        Assert.Equal("first sec", SessionTitleText.Fallback(input, 3, 9));
    }

    [Fact]
    public void T420NonPositiveBudgetsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleText.Normalize("x", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleText.TruncateUtf8("x", -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleText.Fallback("x", 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleText.Fallback("x", 1, 0));
    }
}
