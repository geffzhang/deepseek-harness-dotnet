namespace Dsh.Infra.Tests;

public class FileTypeIconRulesTests
{
    private static void AssertTokens(FileTypeIconProjection projection, params string[] expected)
    {
        Assert.Equal(expected, projection.ClassTokens);
    }

    private static void AssertSame(FileTypeIconProjection expected, FileTypeIconProjection actual)
    {
        Assert.Equal(expected.ResolvedType, actual.ResolvedType);
        Assert.Equal(expected.Glyph, actual.Glyph);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.ViewBox, actual.ViewBox);
        Assert.Equal(expected.ClassTokens, actual.ClassTokens);
        Assert.Equal(expected.HasMark, actual.HasMark);
        Assert.Equal(expected.MarkTransform, actual.MarkTransform);
        Assert.Equal(expected.FoldFill, actual.FoldFill);
        Assert.Equal(expected.AriaHidden, actual.AriaHidden);
    }

    [Fact]
    public void T1229FileTypeIconConstantsUseUpstreamLiterals()
    {
        Assert.Equal(28, FileTypeIconRules.DefaultSize);
        Assert.Equal("icon", FileTypeIconRules.IconClass);
        Assert.Equal("0 0 28 28", FileTypeIconRules.TraditionalViewBox);
        Assert.Equal("0 0 20 20", FileTypeIconRules.CodeArtworkViewBox);
        Assert.Equal(
            "translate(14 16) scale(1.12) translate(-14 -16)",
            FileTypeIconRules.StandardMarkTransform);
        Assert.Equal(
            "translate(14 16) scale(1.22) translate(-14 -16)",
            FileTypeIconRules.LargeMarkTransform);
        Assert.Equal(
            "translate(14 13.0693) scale(1.12) translate(-14 -13.0693)",
            FileTypeIconRules.FolderMarkTransform);
        Assert.Equal("var(--dsw-static-neutral-00)", FileTypeIconRules.DefaultFoldFill);
        Assert.Equal("var(--dsw-static-neutral-400)", FileTypeIconRules.MutedFoldFill);
    }

    [Fact]
    public void T1230PathBranchClassifiesBeforeChoosingGlyph()
    {
        var pdf = FileTypeIconRules.ProjectPath("docs/REPORT.PDF");
        Assert.Equal("pdf", pdf.ResolvedType);
        Assert.Equal(FileGlyphKind.Pdf, pdf.Glyph);

        var react = FileTypeIconRules.ProjectPath("src/index.TSX");
        Assert.Equal("react", react.ResolvedType);
        Assert.Equal(FileGlyphKind.CodeArtwork, react.Glyph);
    }

    [Fact]
    public void T1231PathAndKindProduceTheSameProjection()
    {
        AssertSame(FileTypeIconRules.ProjectKind("pdf"), FileTypeIconRules.ProjectPath("report.pdf"));
        AssertSame(FileTypeIconRules.ProjectKind("react"), FileTypeIconRules.ProjectPath("file.tsx"));
    }

    [Fact]
    public void T1232PathBranchPassesFlutterProjectContext()
    {
        var plain = FileTypeIconRules.ProjectPath("lib/main.dart");
        Assert.Equal("dart", plain.ResolvedType);
        Assert.Equal(FileGlyphKind.CodeArtwork, plain.Glyph);

        var context = new Dictionary<string, string?>
        {
            ["config/pubspec.yaml"] = "name: demo\nflutter: sdk",
        };
        var flutter = FileTypeIconRules.ProjectPath("lib/main.dart", context: context);
        Assert.Equal("flutter", flutter.ResolvedType);
        Assert.Equal(FileGlyphKind.CodeArtwork, flutter.Glyph);
        AssertSame(FileTypeIconRules.ProjectKind("flutter"), flutter);
    }

    [Fact]
    public void T1233DetailedCodeTypesUseCodeArtworkStructure()
    {
        var code = FileTypeIconRules.ProjectKind("typescript");
        Assert.Equal("typescript", code.ResolvedType);
        Assert.Equal(FileGlyphKind.CodeArtwork, code.Glyph);
        Assert.Equal(28, code.Width);
        Assert.Equal(28, code.Height);
        Assert.Equal("0 0 20 20", code.ViewBox);
        AssertTokens(code);
        Assert.False(code.HasMark);
        Assert.Null(code.MarkTransform);
        Assert.Null(code.FoldFill);
        Assert.True(code.AriaHidden);
    }

    [Fact]
    public void T1234DefaultSizeIsTwentyEightAndExplicitSizeOverridesBothAxes()
    {
        var byPath = FileTypeIconRules.ProjectPath("report.pdf");
        Assert.Equal(28, byPath.Width);
        Assert.Equal(28, byPath.Height);

        var byKind = FileTypeIconRules.ProjectKind("pdf", size: 20);
        Assert.Equal(20, byKind.Width);
        Assert.Equal(20, byKind.Height);

        var sizedPath = FileTypeIconRules.ProjectPath("photo.png", size: 16, className: "x");
        Assert.Equal(16, sizedPath.Width);
        Assert.Equal(16, sizedPath.Height);
    }

    [Fact]
    public void T1235ClassNameIsForwardedWithoutReplacingGeneratedTokens()
    {
        var traditional = FileTypeIconRules.ProjectPath("report.pdf", className: "x");
        AssertTokens(traditional, "icon", "pdf", "x");

        var code = FileTypeIconRules.ProjectKind("python", className: "x");
        AssertTokens(code, "x");

        var emptyClass = FileTypeIconRules.ProjectPath("report.pdf", className: "");
        AssertTokens(emptyClass, "icon", "pdf");
    }

    [Fact]
    public void T1236EveryTraditionalKindSelectsItsOwnGlyph()
    {
        (string Type, FileGlyphKind Glyph)[] cases =
        [
            ("code", FileGlyphKind.Code),
            ("excel", FileGlyphKind.Spreadsheet),
            ("folder", FileGlyphKind.Folder),
            ("html", FileGlyphKind.Html),
            ("image", FileGlyphKind.Image),
            ("markdown", FileGlyphKind.Markdown),
            ("other", FileGlyphKind.Other),
            ("pdf", FileGlyphKind.Pdf),
            ("ppt", FileGlyphKind.Presentation),
            ("video", FileGlyphKind.Video),
            ("word", FileGlyphKind.Word),
        ];

        foreach (var (type, glyph) in cases)
        {
            var projection = FileTypeIconRules.ProjectKind(type);
            Assert.Equal(type, projection.ResolvedType);
            Assert.Equal(glyph, projection.Glyph);
        }
    }

    [Fact]
    public void T1237OnlyTraditionalGlyphsExceptOtherCarryAMark()
    {
        foreach (var type in new[] { "code", "excel", "folder", "html", "image", "markdown", "pdf", "ppt", "video", "word" })
        {
            Assert.True(FileTypeIconRules.ProjectKind(type).HasMark, type);
        }

        var other = FileTypeIconRules.ProjectKind("other");
        Assert.False(other.HasMark);
        Assert.Null(other.MarkTransform);

        var excel = FileTypeIconRules.ProjectKind("excel");
        Assert.True(excel.HasMark);
        Assert.Null(excel.MarkTransform);

        var code = FileTypeIconRules.ProjectKind("python");
        Assert.False(code.HasMark);
        Assert.Null(code.MarkTransform);
    }

    [Fact]
    public void T1238MarkTransformsUseTheirLiteralPerGlyphGroup()
    {
        Assert.Equal(
            "translate(14 13.0693) scale(1.12) translate(-14 -13.0693)",
            FileTypeIconRules.ProjectKind("folder").MarkTransform);

        foreach (var type in new[] { "html", "image", "video" })
        {
            Assert.True(
                FileTypeIconRules.ProjectKind(type).MarkTransform
                    == "translate(14 16) scale(1.12) translate(-14 -16)",
                type);
        }

        foreach (var type in new[] { "markdown", "pdf", "ppt", "word" })
        {
            Assert.True(
                FileTypeIconRules.ProjectKind(type).MarkTransform
                    == "translate(14 16) scale(1.22) translate(-14 -16)",
                type);
        }

        Assert.Null(FileTypeIconRules.ProjectKind("code").MarkTransform);
        Assert.Null(FileTypeIconRules.ProjectKind("excel").MarkTransform);
    }

    [Fact]
    public void T1239OnlyOtherUsesTheMutedFoldPaint()
    {
        Assert.Null(FileTypeIconRules.ProjectKind("go").FoldFill);

        Assert.Equal(
            "var(--dsw-static-neutral-400)",
            FileTypeIconRules.ProjectKind("other").FoldFill);

        foreach (var type in new[] { "code", "excel", "folder", "html", "image", "markdown", "pdf", "ppt", "video", "word" })
        {
            Assert.True(
                FileTypeIconRules.ProjectKind(type).FoldFill == "var(--dsw-static-neutral-00)",
                type);
        }
    }

    [Fact]
    public void T1240BothBranchesKeepTheirViewBoxAndAriaHiddenFlag()
    {
        var code = FileTypeIconRules.ProjectKind("elixir");
        Assert.Equal("0 0 20 20", code.ViewBox);
        Assert.True(code.AriaHidden);

        foreach (var type in new[] { "code", "excel", "folder", "html", "image", "markdown", "other", "pdf", "ppt", "video", "word" })
        {
            var projection = FileTypeIconRules.ProjectKind(type);
            Assert.True(projection.ViewBox == "0 0 28 28", type);
            Assert.True(projection.AriaHidden, type);
        }
    }
}
