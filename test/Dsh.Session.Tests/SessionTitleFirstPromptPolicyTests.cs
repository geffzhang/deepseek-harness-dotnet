namespace Dsh.Session.Tests;

public sealed class SessionTitleFirstPromptPolicyTests
{
    private static SessionTitleFirstPromptConfig Config() => new(6, 12, 4096, 64, 1000, null, null);

    [Fact]
    public void T453SystemPromptUsesBothTitleTargets()
    {
        var prompt = SessionTitleFirstPromptPolicy.SystemPrompt(Config());

        Assert.Equal(
            "Create a concise title for an AI coding-assistant session from the supplied human messages.\n"
            + "Return only the title on one line, **in plain text of natural language**, with no quotes, prefix, explanation, Markdown, XML, or terminal control codes. No code is allowed.\n"
            + "Use the language of the messages.\n"
            + "Aim for about 6 words in non-CJK languages or 12 CJK characters.\n"
            + "If the messages give little to name, still return a short best-effort title, such as Greeting, instead of explaining.",
            prompt);
    }

    [Fact]
    public void T454ReasoningEffortUsesTheFirstDeclaredEffort()
    {
        var model = new SessionTitleModelInfo(new SessionTitleModelReasoning(
            [new SessionTitleReasoningEffort("minimal"), new SessionTitleReasoningEffort("high")]));

        Assert.Equal("minimal", SessionTitleFirstPromptPolicy.SelectReasoningEffort(model));
        Assert.Null(SessionTitleFirstPromptPolicy.SelectReasoningEffort(new SessionTitleModelInfo(null)));
    }

    [Fact]
    public void T455EmptyProviderRequestIsRejectedBeforeAnyFrame()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SessionTitleFirstPromptPolicy.RequireFirstMessage([]));

        Assert.Contains("requires one human message", error.Message);
    }

    [Fact]
    public void T456OnlyTheFirstSelectedMessageIsUsed()
    {
        var first = new SessionTitleUserMessage(new SessionSeq(1), "first");
        var second = new SessionTitleUserMessage(new SessionSeq(2), "second");

        Assert.Same(first, SessionTitleFirstPromptPolicy.RequireFirstMessage([first, second]));
    }
}
