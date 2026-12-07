namespace Dsh.Session.Tests;

public sealed class SessionTitleFirstPromptRulesTests
{
    [Fact]
    public void T445FramesMessagesWithUpstreamJsonEscaping()
    {
        var framed = SessionTitleFirstPromptRules.FrameMessages(
            [new SessionTitleUserMessage(new SessionSeq(0), "say \"hi\"\n<tag>\u2028ok")]);

        Assert.Equal(
            "Generate the session title from this JSON array of human messages:\n"
            + "[{\"seq\":0,\"text\":\"say \\\"hi\\\"\\n<tag>\u2028ok\"}]",
            framed);
    }

    [Fact]
    public void T446TitleFromOutputUsesTheFirstNonEmptyLineAndStripsWholeLineEmphasis()
    {
        Assert.Equal("Title", SessionTitleFirstPromptRules.TitleFromOutput("\n  **Title**  \ncommentary"));
        Assert.Equal("Title*extra", SessionTitleFirstPromptRules.TitleFromOutput("**Title*extra**"));
        Assert.Equal("**a**b**", SessionTitleFirstPromptRules.TitleFromOutput("**a**b**"));
    }

    [Fact]
    public void T447NonStopFinishesAndToolBlocksAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => SessionTitleFirstPromptRules.TitleFromResponse(
            new SessionTitleLlmResponse("tool-calls", [new SessionTitleTextLlmBlock("x")])));
        var maxTokensError = Assert.Throws<InvalidOperationException>(() => SessionTitleFirstPromptRules.TitleFromResponse(
            new SessionTitleLlmResponse("max-tokens", [new SessionTitleTextLlmBlock("x")])));
        Assert.Contains("reached maxOutputTokens", maxTokensError.Message);
        var toolBlockError = Assert.Throws<InvalidOperationException>(() => SessionTitleFirstPromptRules.TitleFromResponse(
            new SessionTitleLlmResponse("stop", [new SessionTitleTextLlmBlock("kept"), new SessionTitleToolCallLlmBlock()])));
        Assert.Contains("must contain text only", toolBlockError.Message);
        Assert.Throws<InvalidOperationException>(() => SessionTitleFirstPromptRules.TitleFromResponse(
            new SessionTitleLlmResponse("stop", [])));
    }

    [Fact]
    public void T448StopWithTextBlocksYieldsOneNormalizedTitle()
    {
        var title = SessionTitleFirstPromptRules.TitleFromResponse(new SessionTitleLlmResponse(
            "stop",
            [new SessionTitleTextLlmBlock("  First  "), new SessionTitleTextLlmBlock("second  ")]));

        Assert.Equal("First second", title);
    }
}
