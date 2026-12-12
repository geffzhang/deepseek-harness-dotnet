namespace Dsh.Infra.Tests;

public class CodeBlockRulesTests
{
    [Fact]
    public void T1348ConstantsUseUpstreamLiterals()
    {
        Assert.Equal(32, CodeBlockRules.StreamingLineGroupSize);
        Assert.Equal(2, CodeBlockRules.MinimumLineNumberDigits);
        Assert.Equal("block", CodeBlockRules.RootClass);
        Assert.Equal("md-code-block", CodeBlockRules.SemanticClass);
        Assert.Equal("numbered", CodeBlockRules.NumberedClass);
        Assert.Equal("card", CodeBlockRules.CardClass);
        Assert.Equal("content", CodeBlockRules.ContentClass);
        Assert.Equal("plain", CodeBlockRules.PlainClass);
        Assert.Equal("line", CodeBlockRules.LineClass);
        Assert.Equal("bannerWrap", CodeBlockRules.BannerWrapClass);
        Assert.Equal("banner", CodeBlockRules.BannerClass);
        Assert.Equal("infostring", CodeBlockRules.InfoStringClass);
        Assert.Equal("action", CodeBlockRules.ActionClass);
        Assert.Equal("copyButton", CodeBlockRules.CopyButtonClass);
        Assert.Equal("data-code-block-banner", CodeBlockRules.DataBanner);
        Assert.Equal("data-code-block-content", CodeBlockRules.DataContent);
        Assert.Equal("--dsl-code-block-line-number-width", CodeBlockRules.GutterVarName);
        Assert.Equal("data-line-numbers", CodeBlockRules.LineNumbersAttribute);
        Assert.Equal("data-code-wrap", CodeBlockRules.CodeWrapAttribute);
        Assert.Equal("shiki css-variables", CodeBlockRules.ShikiClassName);
        Assert.Equal("var(--shiki-background)", CodeBlockRules.ShikiBackground);
        Assert.Equal("var(--shiki-foreground)", CodeBlockRules.ShikiForeground);
        Assert.Equal(0, CodeBlockRules.ShikiTabIndex);
    }

    [Fact]
    public void T1349DisplayTrimRemovesExactlyOneTrailingLf()
    {
        Assert.Equal("a", CodeBlockRules.TrimForDisplay("a\n"));
        Assert.Equal("a", CodeBlockRules.TrimForDisplay("a"));
        Assert.Equal("a\n", CodeBlockRules.TrimForDisplay("a\n\n"));
        Assert.Equal("a\r", CodeBlockRules.TrimForDisplay("a\r\n"));
        Assert.Equal(string.Empty, CodeBlockRules.TrimForDisplay("\n"));
        Assert.Equal(string.Empty, CodeBlockRules.TrimForDisplay(string.Empty));
    }

    [Fact]
    public void T1350SourceLinesAreGatedAndKeepEmptyLines()
    {
        Assert.Null(CodeBlockRules.SourceLines("a\nb", false));
        Assert.Equal(new[] { "a", "b" }, CodeBlockRules.SourceLines("a\nb\n", true));
        Assert.Equal(new[] { string.Empty }, CodeBlockRules.SourceLines(string.Empty, true));
        Assert.Equal(new[] { "a", string.Empty }, CodeBlockRules.SourceLines("a\n\n", true));
        Assert.Equal(new[] { "a\r" }, CodeBlockRules.SourceLines("a\r\n", true));
    }

    [Fact]
    public void T1351GutterWidthHasTwoDigitFloorAndTracksCount()
    {
        static string[] Lines(int count) => Enumerable.Range(0, count).Select(_ => "x").ToArray();

        Assert.Null(CodeBlockRules.GutterVarValue(null));
        Assert.Equal("2ch", CodeBlockRules.GutterVarValue(Lines(1)));
        Assert.Equal("2ch", CodeBlockRules.GutterVarValue(Lines(10)));
        Assert.Equal("3ch", CodeBlockRules.GutterVarValue(Lines(100)));
        Assert.Equal("4ch", CodeBlockRules.GutterVarValue(Lines(1000)));
    }

    [Fact]
    public void T1352LineNumbersAttributeOnlyExistsWhenEnabled()
    {
        Assert.Equal("true", CodeBlockRules.LineNumbersAttributeValue(true));
        Assert.Null(CodeBlockRules.LineNumbersAttributeValue(false));
    }

    [Fact]
    public void T1353WrapAttributeFollowsToolbarPresenceAndExplicitWrap()
    {
        Assert.True(CodeBlockRules.EffectiveWrap(null));
        Assert.False(CodeBlockRules.EffectiveWrap(false));
        Assert.Equal("true", CodeBlockRules.CodeWrapAttributeValue(true, null));
        Assert.Equal("false", CodeBlockRules.CodeWrapAttributeValue(true, false));
        Assert.Equal("true", CodeBlockRules.CodeWrapAttributeValue(true, true));
        Assert.Null(CodeBlockRules.CodeWrapAttributeValue(false, true));
        Assert.Null(CodeBlockRules.CodeWrapAttributeValue(false, false));
    }

    [Fact]
    public void T1354LocalWrapToggleNeedsHeaderToolbarAndUncontrolledWrap()
    {
        Assert.True(CodeBlockRules.LocalWrapToggleVisible(true, true, null));
        Assert.False(CodeBlockRules.LocalWrapToggleVisible(true, true, false));
        Assert.False(CodeBlockRules.LocalWrapToggleVisible(true, true, true));
        Assert.False(CodeBlockRules.LocalWrapToggleVisible(false, true, null));
        Assert.False(CodeBlockRules.LocalWrapToggleVisible(true, false, null));
    }

    [Fact]
    public void T1355BannerHasThreeBranchesAndPlainInfoString()
    {
        var toolbar = CodeBlockRules.Banner(true, true, null, "ts");
        var plain = CodeBlockRules.Banner(true, false, null, null);
        var named = CodeBlockRules.Banner(true, false, null, "cobol");
        var hidden = CodeBlockRules.Banner(false, true, null, "ts");

        Assert.Equal(CodeBlockBannerKind.Toolbar, toolbar.Kind);
        Assert.Equal(string.Empty, toolbar.InfoString);
        Assert.True(toolbar.LocalWrapToggleVisible);

        Assert.Equal(CodeBlockBannerKind.Plain, plain.Kind);
        Assert.Equal(string.Empty, plain.InfoString);
        Assert.False(plain.LocalWrapToggleVisible);

        Assert.Equal(CodeBlockBannerKind.Plain, named.Kind);
        Assert.Equal("cobol", named.InfoString);

        Assert.Equal(CodeBlockBannerKind.None, hidden.Kind);
        Assert.Equal(string.Empty, hidden.InfoString);
        Assert.False(hidden.LocalWrapToggleVisible);
    }

    [Fact]
    public void T1356RootClassTokensFollowClsxArgumentOrder()
    {
        Assert.Equal(new[] { "block", "md-code-block" }, CodeBlockRules.ClassTokens(false, false, null));
        Assert.Equal(new[] { "block", "md-code-block", "numbered" }, CodeBlockRules.ClassTokens(true, false, null));
        Assert.Equal(new[] { "block", "md-code-block", "card" }, CodeBlockRules.ClassTokens(false, true, null));
        Assert.Equal(
            new[] { "block", "md-code-block", "numbered", "card", "x y" },
            CodeBlockRules.ClassTokens(true, true, "x y"));
    }

    [Fact]
    public void T1357EmptyCustomClassIsIgnoredButWhitespaceIsPreserved()
    {
        Assert.Equal(new[] { "block", "md-code-block" }, CodeBlockRules.ClassTokens(false, false, string.Empty));
        Assert.Equal(new[] { "block", "md-code-block", "  " }, CodeBlockRules.ClassTokens(false, false, "  "));
    }

    [Fact]
    public void T1358BodySelectionGivesStreamingPriorityAndNeverFallsBackWhileStreaming()
    {
        Assert.Equal(CodeBlockBodyKind.Plain, CodeBlockRules.ChooseBody(false, true, true, true));
        Assert.Equal(CodeBlockBodyKind.Streamed, CodeBlockRules.ChooseBody(true, true, true, false));
        Assert.Equal(CodeBlockBodyKind.Streamed, CodeBlockRules.ChooseBody(true, true, true, true));
        Assert.Equal(CodeBlockBodyKind.Html, CodeBlockRules.ChooseBody(true, false, false, true));
        Assert.Equal(CodeBlockBodyKind.Plain, CodeBlockRules.ChooseBody(true, false, false, false));
        Assert.Equal(CodeBlockBodyKind.Plain, CodeBlockRules.ChooseBody(true, true, false, true));
    }

    [Fact]
    public void T1359ShikiPrePropsMirrorTheUpstreamObject()
    {
        var pre = CodeBlockRules.ShikiPreProps();

        Assert.Equal("shiki css-variables", pre.ClassName);
        Assert.Equal(
            new[]
            {
                new CssStyleProperty("backgroundColor", "var(--shiki-background)"),
                new CssStyleProperty("color", "var(--shiki-foreground)"),
            },
            pre.Style);
        Assert.Equal(0, pre.TabIndex);
    }

    [Fact]
    public void T1360GroupBoundaryIsExactlyThirtyTwoLines()
    {
        var at31 = CodeBlockRules.AdvanceGroups(null, 31, true);
        Assert.Empty(at31.Groups);
        Assert.Equal(31, at31.PendingLines);
        Assert.Equal(31, at31.NextLine);
        Assert.Equal(0, at31.TailStartLine);

        var at32 = CodeBlockRules.AdvanceGroups(null, 32, true);
        var exactGroup = Assert.Single(at32.Groups);
        Assert.Equal(0, exactGroup.StartLine);
        Assert.Equal(32, exactGroup.LineCount);
        Assert.Equal(0, at32.PendingLines);
        Assert.Equal(32, at32.NextLine);
        Assert.Equal(32, at32.TailStartLine);

        var at33 = CodeBlockRules.AdvanceGroups(null, 33, true);
        var firstGroup = Assert.Single(at33.Groups);
        Assert.Equal(0, firstGroup.StartLine);
        Assert.Equal(32, firstGroup.LineCount);
        Assert.Equal(1, at33.PendingLines);
        Assert.Equal(33, at33.NextLine);
        Assert.Equal(32, at33.TailStartLine);
    }

    [Fact]
    public void T1361GroupsCarryPendingLinesAcrossFrames()
    {
        var first = CodeBlockRules.AdvanceGroups(null, 20, true);
        var second = CodeBlockRules.AdvanceGroups(first, 15, true);

        var secondGroup = Assert.Single(second.Groups);
        Assert.Equal(0, secondGroup.StartLine);
        Assert.Equal(32, secondGroup.LineCount);
        Assert.Equal(3, second.PendingLines);
        Assert.Equal(35, second.NextLine);
        Assert.Equal(32, second.TailStartLine);

        var third = CodeBlockRules.AdvanceGroups(second, 29, true);

        Assert.Equal(2, third.Groups.Count);
        Assert.Equal(0, third.Groups[0].StartLine);
        Assert.Equal(32, third.Groups[0].LineCount);
        Assert.Equal(32, third.Groups[1].StartLine);
        Assert.Equal(32, third.Groups[1].LineCount);
        Assert.Equal(0, third.PendingLines);
        Assert.Equal(64, third.NextLine);
        Assert.Equal(64, third.TailStartLine);
    }

    [Fact]
    public void T1362GenerationChangeDiscardsPreviousGroups()
    {
        var previous = CodeBlockRules.AdvanceGroups(null, 40, true);
        var reset = CodeBlockRules.AdvanceGroups(previous, 3, false);

        Assert.Empty(reset.Groups);
        Assert.Equal(3, reset.PendingLines);
        Assert.Equal(3, reset.NextLine);
        Assert.Equal(0, reset.TailStartLine);
    }

    [Fact]
    public void T1363NegativeAppendedLinesAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CodeBlockRules.AdvanceGroups(null, -1, true));
    }

    [Fact]
    public void T1364FullStreamingProjectionPinsAllFields()
    {
        var projection = CodeBlockRules.Project(
            "const a=1\n\nlast\n",
            language: "ts",
            lineNumbers: true,
            showHeader: true,
            hasToolbarLabels: true,
            wrap: false,
            highlighting: true,
            streaming: true,
            streamedBodyAvailable: true,
            htmlAvailable: true,
            className: "x y");

        Assert.Equal("const a=1\n\nlast", projection.TrimmedCode);
        Assert.Equal(new[] { "const a=1", string.Empty, "last" }, projection.SourceLines);
        Assert.Equal(new[] { "block", "md-code-block", "numbered", "card", "x y" }, projection.RootClasses);
        Assert.Equal("true", projection.LineNumbersAttributeValue);
        Assert.Equal("false", projection.CodeWrapAttributeValue);
        Assert.Equal("--dsl-code-block-line-number-width", projection.GutterVarName);
        Assert.Equal("2ch", projection.GutterVarValue);
        Assert.Equal(CodeBlockBannerKind.Toolbar, projection.Banner.Kind);
        Assert.Equal(string.Empty, projection.Banner.InfoString);
        Assert.False(projection.Banner.LocalWrapToggleVisible);
        Assert.Equal(CodeBlockBodyKind.Streamed, projection.Body);
        Assert.Equal("shiki css-variables", projection.ShikiPre!.ClassName);
        Assert.Equal(0, projection.ShikiPre.TabIndex);
    }

    [Fact]
    public void T1365PlainNoHeaderProjectionHasNoOptionalAttributes()
    {
        var projection = CodeBlockRules.Project(
            "IDENTIFICATION DIVISION.\n",
            language: null,
            lineNumbers: false,
            showHeader: false,
            hasToolbarLabels: false,
            wrap: true,
            highlighting: false,
            streaming: false,
            streamedBodyAvailable: false,
            htmlAvailable: false,
            className: null);

        Assert.Equal("IDENTIFICATION DIVISION.", projection.TrimmedCode);
        Assert.Null(projection.SourceLines);
        Assert.Equal(new[] { "block", "md-code-block" }, projection.RootClasses);
        Assert.Null(projection.LineNumbersAttributeValue);
        Assert.Null(projection.CodeWrapAttributeValue);
        Assert.Null(projection.GutterVarName);
        Assert.Null(projection.GutterVarValue);
        Assert.Equal(CodeBlockBannerKind.None, projection.Banner.Kind);
        Assert.Equal(string.Empty, projection.Banner.InfoString);
        Assert.False(projection.Banner.LocalWrapToggleVisible);
        Assert.Equal(CodeBlockBodyKind.Plain, projection.Body);
        Assert.Null(projection.ShikiPre);
    }

    [Fact]
    public void T1366HtmlArmKeepsBannerButDoesNotClaimStreamingPre()
    {
        var projection = CodeBlockRules.Project(
            "x",
            language: "ts",
            lineNumbers: false,
            showHeader: true,
            hasToolbarLabels: false,
            wrap: null,
            highlighting: true,
            streaming: false,
            streamedBodyAvailable: false,
            htmlAvailable: true,
            className: null);

        Assert.Equal(CodeBlockBodyKind.Html, projection.Body);
        Assert.Null(projection.ShikiPre);
        Assert.Equal(CodeBlockBannerKind.Plain, projection.Banner.Kind);
        Assert.Equal("ts", projection.Banner.InfoString);
        Assert.Equal(new[] { "block", "md-code-block" }, projection.RootClasses);
        Assert.Null(projection.GutterVarValue);
    }

    [Fact]
    public void T1367ProjectedGutterTracksStreamedLineGrowth()
    {
        var code = string.Join("\n", Enumerable.Range(0, 100).Select(index => "x"));
        var grown = CodeBlockRules.Project(
            code,
            lineNumbers: true,
            highlighting: true,
            streaming: true,
            streamedBodyAvailable: true);

        Assert.Equal(100, grown.SourceLines!.Count);
        Assert.Equal("3ch", grown.GutterVarValue);
        Assert.Equal("true", grown.LineNumbersAttributeValue);

        var initial = CodeBlockRules.Project("a", lineNumbers: true);
        Assert.Equal("2ch", initial.GutterVarValue);
        Assert.Equal("a", Assert.Single(initial.SourceLines!));
    }

    [Fact]
    public void T1368ProjectionDoesNotTrimMoreThanOneTrailingNewline()
    {
        var projection = CodeBlockRules.Project("a\n\n", lineNumbers: true);

        Assert.Equal("a\n", projection.TrimmedCode);
        Assert.Equal(new[] { "a", string.Empty }, projection.SourceLines);
        Assert.Equal("2ch", projection.GutterVarValue);
    }
}
