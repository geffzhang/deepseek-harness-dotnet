namespace Dsh.TestSupport.Tests.Normalization;

using Dsh.TestSupport.Normalization;

/// <summary>会话头代次校验。</summary>
/// <remarks>
/// 代次读错一位，夹具就会走错迁移链——而错链往往仍然"能解析"，产出一份看起来合理的日志。
/// 这类错误极难追，所以宁可把围栏设紧、错误信息说清。
/// </remarks>
public sealed class SessionHeaderTests
{
    [Fact]
    public void SessionHeaderVersion_WhenHeaderIsWellFormed_ShouldReturnDeclaredVersion()
    {
        const string Content = """{"type":"session","version":4,"id":"x","cwd":"/w"}""" + "\n";

        Assert.Equal(4, SessionHeader.SessionHeaderVersion(Content, "fixture"));
    }

    [Fact]
    public void SessionHeaderVersion_WhenBlankLinesLead_ShouldSkipThem()
    {
        const string Content = "\n \n" + """{"type":"session","version":3}""" + "\n";

        Assert.Equal(3, SessionHeader.SessionHeaderVersion(Content, "fixture"));
    }

    [Theory]
    [InlineData("", "fixture: session fixture is empty")]
    [InlineData("\n\n", "fixture: session fixture is empty")]
    [InlineData("{\"type\":\"session\",\"version\":", "fixture: session header contains invalid JSON")]
    [InlineData("""{"type":"turn/start","version":4}""", "fixture: first record must be a Session header")]
    [InlineData("""{"type":"session"}""", "fixture: Session header version must be a non-negative safe integer")]
    [InlineData("""{"type":"session","version":-1}""", "fixture: Session header version must be a non-negative safe integer")]
    [InlineData("""{"type":"session","version":"4"}""", "fixture: Session header version must be a non-negative safe integer")]
    [InlineData("""{"type":"session","version":-0}""", "fixture: Session header version must be a non-negative safe integer")]
    public void SessionHeaderVersion_WhenHeaderIsRejected_ShouldExplainWhy(string content, string expected)
    {
        var error = Assert.Throws<SessionLogFixtureException>(
            () => SessionHeader.SessionHeaderVersion(content, "fixture"));

        Assert.Equal(expected, error.Message);
    }
}
