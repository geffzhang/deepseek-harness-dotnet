namespace Dsh.Ai.DeepSeek.Tests;

/// <summary>端点根的解析：不重复版本段、不吃掉查询串。</summary>
public sealed class MessagesApiTests
{
    [Theory]
    [InlineData("https://api.example.com", "https://api.example.com/v1")]
    [InlineData("https://api.example.com/", "https://api.example.com/v1")]
    [InlineData("https://api.example.com/v1", "https://api.example.com/v1")]
    [InlineData("https://api.example.com/v1/", "https://api.example.com/v1")]
    [InlineData("https://api.example.com/v1///", "https://api.example.com/v1")]
    [InlineData("https://api.example.com/custom", "https://api.example.com/custom/v1")]
    [InlineData("https://api.example.com/v1?x=y", "https://api.example.com/v1?x=y")]
    public void MessagesApiRoot_Normalizes(string baseUrl, string expected)
    {
        Assert.Equal(expected, MessagesApi.MessagesApiRoot(baseUrl));
    }

    [Fact]
    public void MessagesUrl_AppendsMessages()
    {
        Assert.Equal(
            "https://api.example.com/v1/messages",
            MessagesApi.MessagesUrl("https://api.example.com"));
    }

    [Fact]
    public void MessagesApiRoot_RejectsRelativeUrl()
    {
        Assert.ThrowsAny<UriFormatException>(() => MessagesApi.MessagesApiRoot("/v1"));
    }

    [Fact]
    public void ToolChangesBeta_IsTheDocumentedValue()
    {
        Assert.Equal("mid-conversation-tool-changes-2026-07-01", MessagesApi.ToolChangesBeta);
    }
}
