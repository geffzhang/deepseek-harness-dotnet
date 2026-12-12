namespace Dsh.Infra.Tests;

public class JsonBlockRulesTests
{
    [Fact]
    public void T1301ConstantsUseUpstreamLiterals()
    {
        Assert.Equal(20_000, JsonBlockRules.MaxChars);
        Assert.Equal("root", JsonBlockRules.RootClass);
        Assert.Equal("toggle", JsonBlockRules.ToggleClass);
        Assert.Equal("body", JsonBlockRules.BodyClass);
        Assert.Equal("button", JsonBlockRules.ButtonTag);
        Assert.Equal("button", JsonBlockRules.ButtonType);
        Assert.Equal("▾", JsonBlockRules.OpenGlyph);
        Assert.Equal("▸", JsonBlockRules.ClosedGlyph);
    }

    [Fact]
    public void T1302InitialOpenDefaultsToCollapsedAndHonorsDefaultOpen()
    {
        Assert.False(JsonBlockRules.InitialOpen());
        Assert.True(JsonBlockRules.InitialOpen(true));
        Assert.False(JsonBlockRules.InitialOpen(false));
    }

    [Fact]
    public void T1303ToggleOnlyInvertsTheOpenState()
    {
        Assert.True(JsonBlockRules.NextOpen(false));
        Assert.False(JsonBlockRules.NextOpen(true));
    }

    [Fact]
    public void T1304ToggleTextKeepsTheLabelVerbatim()
    {
        const string label = "  args \n";
        Assert.Equal("▸   args \n", JsonBlockRules.ToggleText(label, false));
        Assert.Equal("▾   args \n", JsonBlockRules.ToggleText(label, true));
    }

    [Fact]
    public void T1305StringifyUsesTwoSpacePrettyJsonAndOmitsUndefinedFields()
    {
        var payload = new Dictionary<string, object?>
        {
            ["a"] = 1,
            ["skip"] = JsonSpecialValue.Undefined,
        };
        Assert.Equal("{\n  \"a\": 1\n}", JsonBlockRules.Stringify(payload));
        Assert.Equal("{}", JsonBlockRules.Stringify(
            new Dictionary<string, object?> { ["skip"] = JsonSpecialValue.Undefined }));
    }

    [Fact]
    public void T1306StringifyKeepsJsLiteralForms()
    {
        Assert.Equal("null", JsonBlockRules.Stringify(null));
        Assert.Equal("\"hello\"", JsonBlockRules.Stringify("hello"));
        Assert.Equal("[\n  1,\n  2\n]", JsonBlockRules.Stringify(new object[] { 1, 2 }));
    }

    [Fact]
    public void T1307StringifyFallsBackForUndefinedAndSymbolPayloads()
    {
        Assert.Equal("undefined", JsonBlockRules.Stringify(JsonSpecialValue.Undefined));
        Assert.Equal("Symbol(tag)", JsonBlockRules.Stringify(JsonSpecialValue.Symbol("tag")));
        Assert.Equal("Symbol()", JsonBlockRules.Stringify(JsonSpecialValue.Symbol(null)));
    }

    [Fact]
    public void T1308StringifyKeepsExplicitStringFallbackVerbatim()
    {
        const string stringValue = "  [object Object]\n尾  ";
        Assert.Equal(stringValue, JsonBlockRules.Stringify(new JsonBlockStringFallback(stringValue)));
    }

    [Fact]
    public void T1309ExactCapIsNotTruncatedAndDoesNotCallFooter()
    {
        var serialized = JsonBlockRules.Stringify(new string('a', 19_998));
        Assert.Equal(20_000, serialized.Length);

        var calls = 0;
        var result = JsonBlockRules.Truncate(serialized, total =>
        {
            calls += 1;
            return "note:" + total;
        });

        Assert.False(result.Truncated);
        Assert.Equal(20_000, result.FullLength);
        Assert.Equal(serialized, result.Text);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void T1310OneCharacterOverCapIsTruncatedWithFullLengthFooter()
    {
        var serialized = JsonBlockRules.Stringify(new string('a', 19_999));
        Assert.Equal(20_001, serialized.Length);

        var result = JsonBlockRules.Truncate(serialized, total => "(" + total + ")");

        Assert.True(result.Truncated);
        Assert.Equal(20_001, result.FullLength);
        Assert.Equal(serialized[..20_000] + "\n(20001)", result.Text);
    }

    [Fact]
    public void T1311TruncationAppendsFooterAfterANewlineAndKeepsThePrefix()
    {
        var serialized = JsonBlockRules.Stringify(new string('x', 30_000));
        Assert.Equal(30_002, serialized.Length);

        const string footer = "… 已截断，共 30002 字符";
        var result = JsonBlockRules.Truncate(serialized, _ => footer);

        Assert.True(result.Truncated);
        Assert.Equal(30_002, result.FullLength);
        Assert.Equal(serialized[..20_000], result.Text[..20_000]);
        Assert.Equal("\n", result.Text.Substring(20_000, 1));
        Assert.Equal(footer, result.Text[(20_001)..]);
        Assert.Equal(20_000 + 1 + footer.Length, result.Text.Length);
    }

    [Fact]
    public void T1312FooterReceivesTheUntruncatedSerializedLength()
    {
        var serialized = JsonBlockRules.Stringify(new string('y', 30_000));
        var seen = 0;
        var result = JsonBlockRules.Truncate(serialized, total =>
        {
            seen = total;
            return "cut";
        });

        Assert.Equal(30_002, seen);
        Assert.NotEqual(20_000, seen);
        Assert.EndsWith("\ncut", result.Text);
    }

    [Fact]
    public void T1313ClosedProjectionOmitsTheBodyAndSkipsSerialization()
    {
        var calls = 0;
        var projection = JsonBlockRules.Project(
            "args",
            new Dictionary<string, object?> { ["a"] = 1 },
            total =>
            {
                calls += 1;
                return "note:" + total;
            });

        Assert.Equal("args", projection.Label);
        Assert.False(projection.Open);
        Assert.Equal("root", projection.RootClassName);
        Assert.Equal("toggle", projection.ToggleClassName);
        Assert.Null(projection.BodyClassName);
        Assert.Equal("button", projection.ToggleTag);
        Assert.Equal("button", projection.ToggleType);
        Assert.Equal("▸ args", projection.ToggleText);
        Assert.False(projection.HasBody);
        Assert.Equal(string.Empty, projection.Body);
        Assert.Equal(0, projection.FullLength);
        Assert.False(projection.Truncated);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void T1314OpenProjectionCarriesPrettyBodyAndBodyToken()
    {
        var projection = JsonBlockRules.Project(
            "args",
            new Dictionary<string, object?> { ["a"] = 1 },
            total => "note:" + total,
            open: true);

        Assert.True(projection.Open);
        Assert.Equal("root", projection.RootClassName);
        Assert.Equal("toggle", projection.ToggleClassName);
        Assert.Equal("button", projection.ToggleTag);
        Assert.Equal("button", projection.ToggleType);
        Assert.Equal("▾ args", projection.ToggleText);
        Assert.Equal("body", projection.BodyClassName);
        Assert.True(projection.HasBody);
        Assert.Equal("{\n  \"a\": 1\n}", projection.Body);
        Assert.Equal(12, projection.FullLength);
        Assert.False(projection.Truncated);
    }

    [Fact]
    public void T1315OpenProjectionMarksTruncationAndToggleReturnsToClosed()
    {
        var open = JsonBlockRules.Project(
            "x",
            new string('x', 30_000),
            total => "… " + total,
            open: true);

        Assert.True(open.HasBody);
        Assert.True(open.Truncated);
        Assert.Equal(30_002, open.FullLength);
        Assert.EndsWith("\n… 30002", open.Body);

        var closed = JsonBlockRules.Project(
            "x",
            new string('x', 30_000),
            total => "… " + total,
            open: JsonBlockRules.NextOpen(open.Open));

        Assert.False(closed.Open);
        Assert.False(closed.HasBody);
        Assert.Equal(string.Empty, closed.Body);
        Assert.Equal(0, closed.FullLength);
        Assert.False(closed.Truncated);
    }

    [Fact]
    public void T1316EmptyFooterStillLeavesTheTruncationNewline()
    {
        var result = JsonBlockRules.Truncate(
            JsonBlockRules.Stringify(new string('z', 30_000)),
            _ => string.Empty);

        Assert.True(result.Truncated);
        Assert.Equal(20_001, result.Text.Length);
        Assert.Equal('\n', result.Text[20_000]);
    }
}
