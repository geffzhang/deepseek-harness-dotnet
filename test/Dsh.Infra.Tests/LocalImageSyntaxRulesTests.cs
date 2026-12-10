namespace Dsh.Infra.Tests;

public class LocalImageSyntaxRulesTests
{
    [Fact]
    public void T861RecoversSingleTextParagraphWithBareSpace()
    {
        const string source = "![图](/work/test workspace/测试文件/图.png)";
        var entry = LocalImageSyntaxRules.Recover(source, source);
        Assert.NotNull(entry);
        Assert.Equal("图", entry.Alt);
        Assert.Equal("/work/test workspace/测试文件/图.png", entry.Url);

        Assert.Null(LocalImageSyntaxRules.Recover("![图](/work/test/图.png)", "![图](/work/test/图.png)"));
    }

    [Fact]
    public void T862RejectsRemoteParenthesizedAndQuotedDestinations()
    {
        string[] rejected =
        [
            "![图](https://example.com/test image.png)",
            "![图](ftp://host/test image.png)",
            "![图](//host/test dir/图.png)",
            "![图](/work/test (image).png)",
            "![图](/work/test \"quoted\".png)",
            "![图](/work/test.png?q=1)",
            "![图](/work/test dir/图.png) extra",
        ];
        foreach (var text in rejected)
        {
            Assert.Null(LocalImageSyntaxRules.Recover(text, text));
        }
    }

    [Fact]
    public void T863AcceptsRelativeAndDrivePathsRegardlessOfCase()
    {
        foreach (var url in new[]
                 {
                     "./test dir/图.PNG", "../test dir/图.avif", "C:\\test dir\\图.png",
                 })
        {
            var text = $"![图]({url})";
            var entry = LocalImageSyntaxRules.Recover(text, text);
            Assert.NotNull(entry);
            Assert.Equal(url, entry.Url);
        }
    }

    [Fact]
    public void T864UsesOnlySharedImageExtensions()
    {
        foreach (var extension in new[] { "png", "avif", "tif", "tiff", "heic", "heif", "webp" })
        {
            var text = $"![图](/work/test dir/图.{extension})";
            Assert.NotNull(LocalImageSyntaxRules.Recover(text, text));
        }
        Assert.Null(LocalImageSyntaxRules.Recover("![report](/work/test dir/report.pdf)", "![report](/work/test dir/report.pdf)"));
        Assert.Null(LocalImageSyntaxRules.Recover("![clip](/work/test dir/clip.mp4)", "![clip](/work/test dir/clip.mp4)"));
    }

    [Fact]
    public void T865RequiresSourceSliceToMatchTextAndHonorsInjectedClassifier()
    {
        const string text = "![图](/work/test dir/图.png)";
        // 转义示例：text 节点值与原始 source 切片不同，即使形状吻合也不提升。
        Assert.Null(LocalImageSyntaxRules.Recover(text, "\\" + text));
        // 注入分类器可拒绝本规则默认认可的扩展名。
        Assert.Null(LocalImageSyntaxRules.Recover(text, text, _ => false));
        Assert.NotNull(LocalImageSyntaxRules.Recover(text, text, _ => true));
    }
}
