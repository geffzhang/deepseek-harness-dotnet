namespace Dsh.Infra.Tests;

public class FileTypeRulesTests
{
    [Theory]
    [InlineData("src/README.md", "md")]
    [InlineData("C:\\work\\REPORT.PDF", "PDF")]
    [InlineData(".env", "env")]
    [InlineData("settings.env", "env")]
    [InlineData("archive.tar.gz", "gz")]
    [InlineData("Makefile", "")]
    [InlineData("trailing.", "")]
    public void T904FileExtensionUsesFinalSuffixAndPreservesCase(string path, string extension)
    {
        Assert.Equal(extension, FileTypeRules.FileExtension(path));
    }

    [Theory]
    [InlineData("src/index.TSX", "react")]
    [InlineData("C:\\work\\Makefile", "makefile")]
    [InlineData("README", "markdown")]
    [InlineData(".env", "env")]
    [InlineData("settings.env", "env")]
    public void T905CodeFileRulesTakePriorityOverTraditionalMapping(string path, string type)
    {
        Assert.Equal(type, FileTypeRules.ClassifyFileType(path));
    }

    [Theory]
    [InlineData("site/index.html", "html")]
    [InlineData("data/export.CSV", "excel")]
    [InlineData("data/export.tsv", "excel")]
    [InlineData("notes/README.MDX", "markdown")]
    [InlineData("report.xlsm", "excel")]
    [InlineData("report.xlsb", "excel")]
    [InlineData("template.xltx", "excel")]
    [InlineData("sheet.ods", "excel")]
    [InlineData("template.ots", "excel")]
    [InlineData("budget.numbers", "excel")]
    [InlineData("deck.key", "ppt")]
    [InlineData("letter.rtf", "word")]
    [InlineData("letter.odt", "word")]
    [InlineData("letter.pages", "word")]
    [InlineData("report.pdf", "pdf")]
    [InlineData("deck.pptx", "ppt")]
    [InlineData("letter.docx", "word")]
    [InlineData("budget.xlsx", "excel")]
    public void T906ClassifiesTraditionalDocumentAndSheetTypes(string path, string type)
    {
        Assert.Equal(type, FileTypeRules.ClassifyFileType(path));
    }

    [Theory]
    [InlineData("shots/hero.png", "image")]
    [InlineData("clip.webm", "video")]
    [InlineData(".hidden", "other")]
    [InlineData("notes.unknownext", "other")]
    [InlineData("extensionless", "other")]
    [InlineData("archive.tar/.hidden", "other")]
    public void T907ClassifiesImageVideoAndUnknownFallback(string path, string type)
    {
        Assert.Equal(type, FileTypeRules.ClassifyFileType(path));
    }

    [Theory]
    [InlineData("a.scss", "code")]
    [InlineData("a.sass", "code")]
    [InlineData("a.less", "code")]
    [InlineData("a.vue", "vue")]
    [InlineData("a.svelte", "svelte")]
    [InlineData("a.astro", "code")]
    [InlineData("a.bat", "code")]
    [InlineData("a.cmd", "code")]
    [InlineData("a.htm", "html")]
    [InlineData("a.jpg", "image")]
    [InlineData("a.jpeg", "image")]
    [InlineData("a.gif", "image")]
    [InlineData("a.svg", "image")]
    [InlineData("a.webp", "image")]
    [InlineData("a.avif", "image")]
    [InlineData("a.bmp", "image")]
    [InlineData("a.ico", "image")]
    [InlineData("a.tif", "image")]
    [InlineData("a.tiff", "image")]
    [InlineData("a.heic", "image")]
    [InlineData("a.heif", "image")]
    [InlineData("a.md", "markdown")]
    [InlineData("a.markdown", "markdown")]
    [InlineData("a.ppt", "ppt")]
    [InlineData("a.mp4", "video")]
    [InlineData("a.mov", "video")]
    [InlineData("a.m4v", "video")]
    [InlineData("a.mkv", "video")]
    [InlineData("a.avi", "video")]
    [InlineData("a.mpg", "video")]
    [InlineData("a.mpeg", "video")]
    [InlineData("a.doc", "word")]
    [InlineData("a.xls", "excel")]
    [InlineData("a.xlt", "excel")]
    [InlineData("a.xltm", "excel")]
    [InlineData("a.fods", "excel")]
    public void T908CoversRemainingTraditionalExtensionTable(string path, string type)
    {
        Assert.Equal(type, FileTypeRules.ClassifyFileType(path));
    }

    [Fact]
    public void T909ProjectContextIsForwardedToCodeRules()
    {
        var withFlutter = new Dictionary<string, string?>
        {
            ["C:\\proj\\pubspec.yaml"] = "name: app\nflutter:\n  sdk: flutter",
        };
        Assert.Equal("flutter", FileTypeRules.ClassifyFileType("lib/main.dart", withFlutter));

        var withoutFlutter = new Dictionary<string, string?>
        {
            ["pubspec.yaml"] = "name: app",
        };
        Assert.Equal("dart", FileTypeRules.ClassifyFileType("lib/main.dart", withoutFlutter));
    }
}
