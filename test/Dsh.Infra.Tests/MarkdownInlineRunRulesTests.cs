namespace Dsh.Infra.Tests;

public sealed class MarkdownInlineRunRulesTests
{
    [Fact]
    public void T1422TextAndStrongMapToOrderedRuns()
    {
        var runs = MarkdownInlineRunRules.Project(MarkdownSourceRules.ParseInline("plain **bold**"));

        Assert.Equal(
            [
                new MarkdownInlineRun("plain ", MarkdownInlineRunStyle.None),
                new MarkdownInlineRun("bold", MarkdownInlineRunStyle.Bold),
            ],
            runs);
    }

    [Fact]
    public void T1423NestedDeleteAndEmphasisAccumulateStyleBits()
    {
        var node = new MarkdownTextNode(
            "delete",
            Children:
            [
                new MarkdownTextNode("text", Value: "gone "),
                new MarkdownTextNode(
                    "emphasis",
                    Children: [new MarkdownTextNode("text", Value: "soft")]),
            ]);

        var runs = MarkdownInlineRunRules.Project(node);

        Assert.Equal(
            [
                new MarkdownInlineRun("gone ", MarkdownInlineRunStyle.Strikethrough),
                new MarkdownInlineRun(
                    "soft",
                    MarkdownInlineRunStyle.Italic | MarkdownInlineRunStyle.Strikethrough),
            ],
            runs);
    }

    [Fact]
    public void T1424InlineCodeNormalizesEveryLineEnding()
    {
        var runs = MarkdownInlineRunRules.Project(
            new MarkdownTextNode("inlineCode", Value: "a\r\nb\rc\nd"));

        Assert.Equal(
            [new MarkdownInlineRun("a b c d", MarkdownInlineRunStyle.Monospace)],
            runs);
    }

    [Fact]
    public void T1425LinkImageMathBreakAndUnknownMapToVisibleRuns()
    {
        var node = new MarkdownTextNode(
            "inline",
            Children:
            [
                new MarkdownTextNode("image", Alt: "alt", Value: "https://x.test/a.png"),
                new MarkdownTextNode("text", Value: " "),
                new MarkdownTextNode(
                    "link",
                    Alt: "https://x.test",
                    Children: [new MarkdownTextNode("text", Value: "label")]),
                new MarkdownTextNode("inlineMath", Value: "x^2"),
                new MarkdownTextNode("break"),
                new MarkdownTextNode(
                    "futureNode",
                    Children: [new MarkdownTextNode("text", Value: "ignored")]),
            ]);

        var runs = MarkdownInlineRunRules.Project(node);

        Assert.Equal(
            [
                new MarkdownInlineRun("alt", MarkdownInlineRunStyle.None),
                new MarkdownInlineRun(" ", MarkdownInlineRunStyle.None),
                new MarkdownInlineRun("label", MarkdownInlineRunStyle.Link),
                new MarkdownInlineRun("x^2", MarkdownInlineRunStyle.None),
                new MarkdownInlineRun("\n", MarkdownInlineRunStyle.None),
            ],
            runs);
    }
}
