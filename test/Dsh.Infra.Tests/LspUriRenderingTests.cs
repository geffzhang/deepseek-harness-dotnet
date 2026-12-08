namespace Dsh.Infra.Tests;

public sealed class LspUriRenderingTests
{
    private const string PosixWorkspace = "file:///home/u/proj";

    [Fact]
    public void T677RelativizesPosixFileUrisAndKeepsBackslashesAsCharacters()
    {
        Assert.Equal("src/a.ts", LspUriRendering.RenderUri("file:///home/u/proj/src/a.ts", PosixWorkspace));
        Assert.Equal(".", LspUriRendering.RenderUri(PosixWorkspace, PosixWorkspace));
        Assert.Equal("..generated/a.ts", LspUriRendering.RenderUri("file:///home/u/proj/..generated/a.ts", PosixWorkspace));
        Assert.Equal("dir\\name/a.ts", LspUriRendering.RenderUri("file:///home/u/proj/dir%5Cname/a.ts", PosixWorkspace));
        Assert.Equal("/home/u/other/lib/b.ts", LspUriRendering.RenderUri("file:///home/u/other/lib/b.ts", PosixWorkspace));
        Assert.Equal("/short", LspUriRendering.RenderUri("file:///short", "file:///short/deeper"));
        Assert.Equal("a.ts", LspUriRendering.RenderUri("file:///a.ts", "file:///"));
    }

    [Fact]
    public void T678RendersWindowsDrivesAndRemoteAuthorities()
    {
        Assert.Equal("src/a.ts", LspUriRendering.RenderUri("file:///C:/WORKSPACE/src/a.ts", "file:///c:/workspace"));
        Assert.Equal("D:/lib/b.ts", LspUriRendering.RenderUri("file:///D:/lib/b.ts", "file:///C:/workspace"));
        Assert.Equal("a.ts", LspUriRendering.RenderUri("file://server/share/workspace/a.ts", "file://server/share/workspace"));
        Assert.Equal("src/A.ts", LspUriRendering.RenderUri("file://SERVER/share/workspace/src/A.ts", "file://server/Share/Workspace"));
        Assert.Equal("//other/share/b.ts", LspUriRendering.RenderUri("file://other/share/b.ts", "file://server/share/workspace"));
        Assert.Equal("D:/lib/a.ts", LspUriRendering.RenderUri("file:///D:/lib/a.ts", "file://server/share/workspace"));
        Assert.Equal("/a.ts", LspUriRendering.RenderUri("file:///a.ts", "file://server/"));
        Assert.Equal("a.ts", LspUriRendering.RenderUri("file:///a.ts", "file:///"));
    }

    [Fact]
    public void T679KeepsMalformedOrNonFileUrisVerbatim()
    {
        Assert.Equal("untitled:Untitled-1", LspUriRendering.RenderUri("untitled:Untitled-1", PosixWorkspace));
        Assert.Equal("jdt://contents/Foo.class", LspUriRendering.RenderUri("jdt://contents/Foo.class", PosixWorkspace));
        Assert.Equal("file://[", LspUriRendering.RenderUri("file://[", PosixWorkspace));
        Assert.Equal("file:///a.ts", LspUriRendering.RenderUri("file:///a.ts", "https://example.com/workspace"));
        Assert.Equal("file:///bad%ZZ", LspUriRendering.RenderUri("file:///bad%ZZ", PosixWorkspace));
        Assert.Equal("file:///bad%2Fpath", LspUriRendering.RenderUri("file:///bad%2Fpath", PosixWorkspace));
        Assert.Equal("file:///bad%00path", LspUriRendering.RenderUri("file:///bad%00path", PosixWorkspace));
        Assert.Equal("file:///C:/workspace/bad%5Cpath",
            LspUriRendering.RenderUri("file:///C:/workspace/bad%5Cpath", "file:///C:/workspace"));
    }

    [Fact]
    public void T680FormatLocationsUsesTheFileUriRenderer()
    {
        var locations = new[] { new LspLocationInput("file:///home/u/proj/src/a.ts", 0, 0) };

        var text = LspToolFormatting.FormatLocations(locations, 100, 16000, PosixWorkspace);

        Assert.Equal("src/a.ts:1:1", text);
    }
}
