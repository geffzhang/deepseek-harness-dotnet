namespace Dsh.SessionQuery.Tests;

using Dsh.SessionQuery;

/// <summary>
/// 字面文本过滤的判据（上游 <c>compileSessionTextFilter</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是本片最需要判据的一处：输入是任意用户文本，输出是正则。</b>
/// 上游注释承诺它 *"safe from regex injection"*。
/// </para>
/// <para>
/// <b>注入的后果不是"报错"，是"搜出了一切"。</b> 用户输入 <c>.*</c> 若被当正则用，
/// 那次查询就变成"匹配所有文档"——而结果看起来只是"找到得比较多"，
/// **没有任何迹象表明过滤失效了**。
/// </para>
/// </remarks>
public sealed class TextFilterTests
{
    [Fact]
    public void MatchesLiterally()
    {
        var regex = SessionFilters.CompileTextFilter("hello");

        Assert.Matches(regex, "say hello there");
        Assert.DoesNotMatch(regex, "goodbye");
    }

    [Fact]
    public void IsCaseInsensitive()
    {
        var regex = SessionFilters.CompileTextFilter("Hello");

        Assert.Matches(regex, "HELLO");
        Assert.Matches(regex, "hello");
    }

    [Fact]
    public void EscapesRegexMetacharacters()
    {
        // ⚠️ 本片最要紧的一格。`.*` 是"任意字符任意次"——
        //    若不转义，搜 `.*` 会匹配任何文本，而用户以为他在搜这两个字符。
        var regex = SessionFilters.CompileTextFilter(".*");

        Assert.Matches(regex, "literal .* here");
        Assert.DoesNotMatch(regex, "anything else at all");
    }

    [Fact]
    public void EscapesBracketsAndQuantifiers()
    {
        // 另一组常见元字符：字符类与量词。
        var regex = SessionFilters.CompileTextFilter("[a-z]+");

        Assert.Matches(regex, "the pattern [a-z]+ appears");
        Assert.DoesNotMatch(regex, "abc");
    }

    [Fact]
    public void EscapesAPlusAndParentheses()
    {
        var regex = SessionFilters.CompileTextFilter("f(x)+1");

        Assert.Matches(regex, "f(x)+1");
        Assert.DoesNotMatch(regex, "fxx1");
    }

    [Fact]
    public void WhitespaceIsFlexibleBetweenWords()
    {
        // ⚠️ 这是"空白宽松"的直接判据：多个空格、制表符、换行都应能匹配。
        var regex = SessionFilters.CompileTextFilter("foo bar");

        Assert.Matches(regex, "foo bar");
        Assert.Matches(regex, "foo    bar");
        Assert.Matches(regex, "foo\tbar");
        Assert.Matches(regex, "foo\nbar");
    }

    [Fact]
    public void WhitespaceFlexibilityDoesNotLetWordsDriftApart()
    {
        // 与上一格互补：宽松的是**空白**，不是顺序。
        var regex = SessionFilters.CompileTextFilter("foo bar");

        Assert.DoesNotMatch(regex, "bar foo");
        Assert.DoesNotMatch(regex, "foobar");
    }

    [Fact]
    public void TrimsSurroundingWhitespace()
    {
        var regex = SessionFilters.CompileTextFilter("   hello   ");

        Assert.Matches(regex, "hello");
        Assert.Matches(regex, "say hello");
    }

    [Fact]
    public void RejectsPureWhitespace()
    {
        // ⚠️ 空搜索词要抛。若它编译成空串正则或 `.*`，"搜了个寂寞"就变成"列出全部"。
        Assert.Throws<SessionQueryException>(() => SessionFilters.CompileTextFilter("   "));
        Assert.Throws<SessionQueryException>(() => SessionFilters.CompileTextFilter(string.Empty));
        Assert.Throws<SessionQueryException>(() => SessionFilters.CompileTextFilter("\t\n"));
    }

    [Fact]
    public void AnEmptyFilterMisuseIsClassifiedAsAnInvalidFilter()
    {
        // 与上一格互补：**码要对**。把"参数给错了"报成别的码会让调用方在错的方向重试。
        var ex = Assert.Throws<SessionQueryException>(() => SessionFilters.CompileTextFilter("  "));

        Assert.Equal(SessionQueryErrorCode.InvalidFilter, ex.Code);
    }

    [Fact]
    public void RejectsNullText()
    {
        Assert.Throws<ArgumentNullException>(() => SessionFilters.CompileTextFilter(null!));
    }

    [Fact]
    public void HandlesAPatternWithBothWhitespaceAndMetacharacters()
    {
        // 两套处理必须能同时生效：切分空白 + 逐段转义。
        var regex = SessionFilters.CompileTextFilter("a.b  c*d");

        Assert.Matches(regex, "a.b c*d");
        Assert.Matches(regex, "a.b   c*d");
        // 不转义的话 `a.b` 会匹配 `axb`。
        Assert.DoesNotMatch(regex, "axb c*d");
    }

    [Fact]
    public void ASingleCharacterIsEnough()
    {
        var regex = SessionFilters.CompileTextFilter("x");

        Assert.Matches(regex, "x");
        Assert.Matches(regex, "axb");
        Assert.DoesNotMatch(regex, "y");
    }
}
