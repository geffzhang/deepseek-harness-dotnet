namespace Dsh.Infra.Tests;

public class FileLinkRulesTests
{
    [Fact]
    public void T797ParsesLocalPathsAndLineRanges()
    {
        Assert.Equal(new LocalFileLink("src/index.ts", null), FileLinkRules.Parse("src/index.ts"));
        Assert.Equal(new LocalFileLink("/workspace/src/index.ts", 24), FileLinkRules.Parse("/workspace/src/index.ts#L24"));
        Assert.Equal(new LocalFileLink("../docs/My Notes.md", 24), FileLinkRules.Parse("../docs/My%20Notes.md#L24-L30"));
        Assert.Equal(new LocalFileLink("C:/work/file.ts", 2), FileLinkRules.Parse("C:/work/file.ts#L2"));
        Assert.Equal(new LocalFileLink("C:\\work\\file.ts", null), FileLinkRules.Parse("C:%5Cwork%5Cfile.ts"));
        Assert.Equal(new LocalFileLink("docs/中文.md", null), FileLinkRules.Parse("docs/%E4%B8%AD%E6%96%87.md"));
        Assert.Equal(new LocalFileLink("file#name?.txt", null), FileLinkRules.Parse("file%23name%3F.txt"));
    }

    [Fact]
    public void T798RejectsUnsupportedDestinations()
    {
        string[] unsupported =
        [
            "//example.com/file", "%2F%2Fexample.com/file", "%5C%5Cserver%5Cfile",
            "javascript:alert", "data:text/plain,hi", "file:///etc/passwd", "vscode:open",
            "%6Aavascript:alert", "#L2", "file.ts?raw=1", "file%ZZ.ts", "file%00.ts",
            "file.ts#heading", "file.ts#L0", "file.ts#L3-L2",
            "file.ts#L9007199254740992", "file.ts#L1-L9007199254740992",
        ];
        foreach (var target in unsupported)
        {
            Assert.Null(FileLinkRules.Parse(target));
        }
    }

    [Fact]
    public void T799LocksFragmentGrammarAndSafeIntegerBounds()
    {
        Assert.Equal(new LocalFileLink("a.ts", 1), FileLinkRules.Parse("a.ts#L1-L1"));
        Assert.Equal(new LocalFileLink("a.ts", 1), FileLinkRules.Parse("a.ts#L1-L9007199254740991"));
        Assert.Equal(new LocalFileLink("a.ts", 9_007_199_254_740_991), FileLinkRules.Parse("a.ts#L9007199254740991"));
        foreach (var fragment in new[] { "#L01", "#L1-L01", "#l2", "#L2x", "#L-1", "#L999999999999999999999" })
        {
            Assert.Null(FileLinkRules.Parse("a.ts" + fragment));
        }
    }

    [Fact]
    public void T800SplitsQueryBeforeDecodingButChecksSchemeAfter()
    {
        // 字面 ? 是查询串，编码后的 ? 只是文件名字符。
        Assert.Null(FileLinkRules.Parse("file.ts?raw=1"));
        Assert.Equal(new LocalFileLink("file.ts?raw=1", null), FileLinkRules.Parse("file.ts%3Fraw=1"));
        // 协议头判断在解码之后，编码写法不能绕过。
        Assert.Null(FileLinkRules.Parse("%6Aavascript:alert"));
        Assert.Null(FileLinkRules.Parse("a+b:c"));
        Assert.Equal(new LocalFileLink("a+b", null), FileLinkRules.Parse("a+b"));
    }
}
