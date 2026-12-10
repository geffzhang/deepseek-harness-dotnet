namespace Dsh.Infra.Tests;

public class MarkdownPlainTextProjectionTests
{
    private static MarkdownTextNode Text(string value) => new("text", Value: value);
    private static MarkdownTextNode Para(params MarkdownTextNode[] children) => new("paragraph", Children: children);
    private static MarkdownTextNode Block(string type, params MarkdownTextNode[] children) => new(type, Children: children);

    private static MarkdownTextNode Document() => Block("root",
        new MarkdownTextNode("heading", Children: [Text("Release notes")]),
        Para(Text("First "), Block("strong", Text("paragraph")), Text(" with "),
            new MarkdownTextNode("link", Children: [Text("a link")]), Text(" and "),
            new MarkdownTextNode("image", Alt: "diagram"), Text(".")),
        Block("list",
            Block("listItem", Para(Text("shipped"))),
            Block("listItem", Para(new MarkdownTextNode("inlineCode", Value: "verified")))),
        new MarkdownTextNode("code", Value: "const ready = true\n"));

    [Fact]
    public void T871ProjectsWholeDocumentWithoutPresentationMarkup()
    {
        var expected = string.Join("\n",
            "Release notes", "", "First paragraph with a link and diagram.", "",
            "shipped", "verified", "", "const ready = true");
        Assert.Equal(expected, MarkdownPlainTextProjection.Extract(Document()));
    }

    [Fact]
    public void T872SelectsFirstVisibleLineOrFirstSemanticParagraph()
    {
        Assert.Equal("Release notes", MarkdownPlainTextProjection.Extract(Document(), MarkdownPlainTextMode.FirstLine));
        Assert.Equal("First paragraph with a link and diagram.",
            MarkdownPlainTextProjection.Extract(Document(), MarkdownPlainTextMode.FirstParagraph));
    }

    [Fact]
    public void T873KeepsRawHtmlVerbatimWhileDroppingMarkup()
    {
        var html = new MarkdownTextNode("html", Value: "<background-job-complete id=\"trajectory-ui-watch\">\nCommand: pnpm test\n</background-job-complete>");
        var root = Block("root", html);
        Assert.Equal(html.Value, MarkdownPlainTextProjection.Extract(root));
        Assert.Equal("<background-job-complete id=\"trajectory-ui-watch\">",
            MarkdownPlainTextProjection.Extract(root, MarkdownPlainTextMode.FirstParagraph));

        var mixed = Block("root", Para(Block("strong", Text("Status:")), Text(" "),
            new MarkdownTextNode("html", Value: "<span data-state=\"ok\">ready</span>")));
        Assert.Equal("Status: <span data-state=\"ok\">ready</span>",
            MarkdownPlainTextProjection.Extract(mixed));
    }

    [Fact]
    public void T874ProjectsTablesBlockquotesBreaksAndDefinitions()
    {
        var asset = new MarkdownTextNode("definition", Value: "[asset]: diagram.png");
        var root = Block("root",
            Block("blockquote",
                Para(Text("first"), new MarkdownTextNode("break"), Text("second with "),
                    new MarkdownTextNode("imageReference", Alt: "diagram"), Text(" and "),
                    new MarkdownTextNode("html", Value: "<span>visible</span>"))),
            new MarkdownTextNode("thematicBreak"),
            Block("table",
                Block("tableRow", new MarkdownTextNode("tableCell", Children: [Text("Name")]),
                    new MarkdownTextNode("tableCell", Children: [Text("Value")])),
                Block("tableRow", new MarkdownTextNode("tableCell", Children: [Text("alpha")]),
                    new MarkdownTextNode("tableCell", Children: [new MarkdownTextNode("inlineCode", Value: "1")]))),
            asset);

        var expected = string.Join("\n",
            "first second with diagram and <span>visible</span>", "",
            "Name\tValue", "alpha\t1");
        Assert.Equal(expected, MarkdownPlainTextProjection.Extract(root));

        // listItem 的多个块必须用空格拼接，不能退化成逐行输出。
        var list = Block("root", Block("list",
            Block("listItem", Para(Text("alpha")), Para(Text("beta")))));
        Assert.Equal("alpha beta", MarkdownPlainTextProjection.Extract(list));
    }
}
