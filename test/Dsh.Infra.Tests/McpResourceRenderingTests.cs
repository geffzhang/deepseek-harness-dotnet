namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class McpResourceRenderingTests
{
    [Fact]
    public void T669RendersAttributionAndKeepsTextPayload()
    {
        var value = JsonNode.Parse("""{"contents":[{"uri":"docs://text","mimeType":"text/plain","text":"Read this guide."}]}""");
        var text = McpResourceRendering.RenderResourceResult("docs", value);

        Assert.StartsWith("MCP server: docs\n", text, StringComparison.Ordinal);
        Assert.Contains("\"uri\":\"docs://text\"", text, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"Read this guide.\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void T670ReplacesOnlyStringBlobAndUsesUtf16Length()
    {
        var value = JsonNode.Parse("""{"contents":[{"blob":"AQIDBA==","nested":{"blob":"😀😀"},"keep":7}]}""");
        var text = McpResourceRendering.RenderResourceResult("docs", value);

        Assert.Contains("\"blob\":\"[binary resource: 8 base64 characters; available to programmatic callers]\"", text, StringComparison.Ordinal);
        Assert.Contains("\"blob\":\"[binary resource: 4 base64 characters; available to programmatic callers]\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AQIDBA", text, StringComparison.Ordinal);
        Assert.DoesNotContain("😀", text, StringComparison.Ordinal);
        Assert.Contains("\"keep\":7", text, StringComparison.Ordinal);
    }

    [Fact]
    public void T671DoesNotTouchNonStringBlobOrLookalikeKeys()
    {
        var value = JsonNode.Parse("""{"blob":12,"Blob":"AQID","blobUrl":"AQID"}""");
        var text = McpResourceRendering.RenderResourceResult("s", value);

        Assert.Contains("\"blob\":12", text, StringComparison.Ordinal);
        Assert.Contains("\"Blob\":\"AQID\"", text, StringComparison.Ordinal);
        Assert.Contains("\"blobUrl\":\"AQID\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void T672KeepsJsonCompactAndDoesNotHtmlEscape()
    {
        var value = JsonNode.Parse("""{"text":"a<b>&\"q\"\nnext"}""");
        var text = McpResourceRendering.RenderResourceResult("s", value);

        Assert.Contains("{\"text\":\"a<b>&\\\"q\\\"\\nnext\"}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u003C", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u0026", text, StringComparison.Ordinal);
        var source = JsonNode.Parse("""{"text":"a<b>&\"q\"\nnext"}""")!;
        Assert.NotNull(source["text"]);
    }
}
