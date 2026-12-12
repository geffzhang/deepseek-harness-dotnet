namespace Dsh.Infra.Tests;

public class KatexRulesTests
{
    [Fact]
    public void T1317ConstantsUseUpstreamLiterals()
    {
        Assert.Equal("class", KatexRules.ClassAttribute);
        Assert.Equal("className", KatexRules.ClassPropertyName);
        Assert.Equal("style", KatexRules.StyleAttribute);
        Assert.Equal("katex-error", KatexRules.ErrorClass);
        Assert.Equal("#cc0000", KatexRules.ErrorColor);
        Assert.Equal("ignore", KatexRules.IgnoreStrictness);
    }

    [Fact]
    public void T1318StyleObjectCamelCasesKebabDeclarations()
    {
        var style = KatexRules.StyleObject(
            "  height: 1em ; vertical-align: -0.25em; color:rgb(204, 0, 0)");

        Assert.Equal(
            [
                new CssStyleProperty("height", "1em"),
                new CssStyleProperty("verticalAlign", "-0.25em"),
                new CssStyleProperty("color", "rgb(204, 0, 0)"),
            ],
            style);
    }

    [Fact]
    public void T1319StyleObjectSkipsNamelessDeclarationsButKeepsEmptyPropertyName()
    {
        var style = KatexRules.StyleObject("height:1em;;broken;: orphan");

        Assert.Equal(
            [new CssStyleProperty("height", "1em"), new CssStyleProperty("", "orphan")],
            style);
    }

    [Fact]
    public void T1320StyleObjectUsesTheLastDuplicateValueInPlace()
    {
        var style = KatexRules.StyleObject("color:red;height:1em;color:blue");

        Assert.Equal(
            [new CssStyleProperty("color", "blue"), new CssStyleProperty("height", "1em")],
            style);
    }

    [Fact]
    public void T1321StyleObjectOnlyCamelCasesLowercaseAfterHyphen()
    {
        var style = KatexRules.StyleObject("-webkit-transform:x; -A:y");

        Assert.Equal(
            [new CssStyleProperty("WebkitTransform", "x"), new CssStyleProperty("-A", "y")],
            style);
    }

    [Fact]
    public void T1322StyleObjectSplitsOnTheFirstColonOnly()
    {
        var style = KatexRules.StyleObject("background:url(a:b:c)");

        Assert.Equal(
            [new CssStyleProperty("background", "url(a:b:c)")],
            style);
    }

    [Fact]
    public void T1323ClassAttributeBecomesClassNameVerbatim()
    {
        const string value = "  katex katex-display  ";
        var attribute = KatexRules.ProjectAttribute("class", value);

        Assert.Equal(KatexAttributeKind.ClassName, attribute.Kind);
        Assert.Equal("className", attribute.Name);
        Assert.Equal(value, attribute.Value);
        Assert.Empty(attribute.Style);
    }

    [Fact]
    public void T1324StyleAttributeKeepsRawCssAndParsedDeclarations()
    {
        const string css = "  vertical-align: -0.25em ; color: #cc0000 ";
        var attribute = KatexRules.ProjectAttribute("style", css);

        Assert.Equal(KatexAttributeKind.Style, attribute.Kind);
        Assert.Equal("style", attribute.Name);
        Assert.Equal(css, attribute.Value);
        Assert.Equal(
            [
                new CssStyleProperty("verticalAlign", "-0.25em"),
                new CssStyleProperty("color", "#cc0000"),
            ],
            attribute.Style);
    }

    [Fact]
    public void T1325OtherAttributesKeepTheirNamesAndValues()
    {
        var attribute = KatexRules.ProjectAttribute("aria-hidden", "  true  ");

        Assert.Equal(KatexAttributeKind.Other, attribute.Kind);
        Assert.Equal("aria-hidden", attribute.Name);
        Assert.Equal("  true  ", attribute.Value);
        Assert.Empty(attribute.Style);
    }

    [Fact]
    public void T1326RenderOptionsMirrorTheTwoUpstreamCalls()
    {
        var strict = KatexRules.StrictOptions(false);
        Assert.False(strict.DisplayMode);
        Assert.True(strict.ThrowOnError);
        Assert.Null(strict.Strict);

        var retry = KatexRules.IgnoreOptions(true);
        Assert.True(retry.DisplayMode);
        Assert.False(retry.ThrowOnError);
        Assert.Equal("ignore", retry.Strict);
    }

    [Fact]
    public void T1327ErrorSpanUsesTheManualFallbackStructure()
    {
        const string value = "  \\frac{ \n";
        const string errorText = "  ParseError: bad\n第二行  ";
        var span = KatexRules.ErrorSpan(value, errorText);

        Assert.Equal("katex-error", span.ClassName);
        Assert.Equal([new CssStyleProperty("color", "#cc0000")], span.Style);
        Assert.Equal(errorText, span.Title);
        Assert.Equal(value, span.Text);
    }

    [Fact]
    public void T1328StrictSuccessWinsAndSkipsTheRetry()
    {
        var plan = KatexRules.Plan(
            "<span>strict</span>", "<span>retry</span>", "x", "ERR", true);

        Assert.Equal(KatexRenderKind.Strict, plan.Kind);
        Assert.Equal("<span>strict</span>", plan.Html);
        Assert.Equal(new KatexRenderOptions(true, true, null), plan.Options);
        Assert.Null(plan.Error);
    }

    [Fact]
    public void T1329StrictFailureUsesTheIgnoreRetry()
    {
        var plan = KatexRules.Plan(null, "<span>retry</span>", "x", "ERR", false);

        Assert.Equal(KatexRenderKind.StrictIgnore, plan.Kind);
        Assert.Equal("<span>retry</span>", plan.Html);
        Assert.Equal(new KatexRenderOptions(false, false, "ignore"), plan.Options);
        Assert.Null(plan.Error);
    }

    [Fact]
    public void T1330BothFailuresProduceTheManualErrorSpan()
    {
        const string errorText = "  Error: boom\n";
        var plan = KatexRules.Plan(null, null, "\\frac{", errorText, false);

        Assert.Equal(KatexRenderKind.ErrorSpan, plan.Kind);
        Assert.Null(plan.Html);
        Assert.Equal(new KatexRenderOptions(false, false, "ignore"), plan.Options);
        Assert.NotNull(plan.Error);
        Assert.Equal("katex-error", plan.Error.ClassName);
        Assert.Equal(errorText, plan.Error.Title);
        Assert.Equal("\\frac{", plan.Error.Text);
    }

    [Fact]
    public void T1331DisplayModeIsPassedToEveryAttempt()
    {
        var strict = KatexRules.Plan("<b />", null, "x", "e", true);
        var retry = KatexRules.Plan(null, "<b />", "x", "e", true);
        var error = KatexRules.Plan(null, null, "x", "e", true);

        Assert.True(strict.DisplayMode);
        Assert.True(strict.Options.DisplayMode);
        Assert.True(retry.DisplayMode);
        Assert.True(retry.Options.DisplayMode);
        Assert.True(error.DisplayMode);
        Assert.True(error.Options.DisplayMode);
    }

    [Fact]
    public void T1332EmptyStrictHtmlStillCountsAsSuccess()
    {
        var plan = KatexRules.Plan(string.Empty, "<span>retry</span>", "x", "ERR", false);

        Assert.Equal(KatexRenderKind.Strict, plan.Kind);
        Assert.Equal(string.Empty, plan.Html);
        Assert.Null(plan.Error);
    }

    [Fact]
    public void T1333PlanCarriesErrorTextVerbatimIntoTheSpan()
    {
        const string errorText = "  ParseError\n尾  ";
        var plan = KatexRules.Plan(null, null, "  x  ", errorText, true);

        Assert.Equal(errorText, plan.Error!.Title);
        Assert.Equal("  x  ", plan.Error.Text);
    }
}
