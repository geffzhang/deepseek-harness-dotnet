namespace Dsh.Commands.Tests;

using Dsh.Commands;

/// <summary>
/// 斜杠命令行解析的判据（上游 <c>parseCommand</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 一条 13 行的正则，但语义点很多。</b> 每一条都对应一种"看起来对、实际错"的写法。
/// </para>
/// </remarks>
public sealed class CommandLineTests
{
    [Fact]
    public void ParsesABareCommand()
    {
        var parsed = CommandLine.Parse("/compact");

        Assert.NotNull(parsed);
        Assert.Equal("compact", parsed!.Name);
        Assert.Equal(string.Empty, parsed.RawInput);
    }

    [Fact]
    public void KeepsTheSeparatorWhitespaceInTheRawInput()
    {
        // ⚠️ 本组最要紧的一格。`/compact now` 的 rawInput 是 `" now"`（**前导一个空格**），
        //    不是 `"now"`。上游注释：*"Exact text following the command name,
        //    including separator whitespace."*
        //
        //    在解析层提前 trim 会让下游再也拿不到原文——而"有没有参数"与"参数是什么"
        //    是两件事，后者可能依赖原始分隔。
        var parsed = CommandLine.Parse("/compact now");

        Assert.Equal("compact", parsed!.Name);
        Assert.Equal(" now", parsed.RawInput);
    }

    [Fact]
    public void KeepsTrailingWhitespace()
    {
        var parsed = CommandLine.Parse("/compact   ");

        Assert.Equal("   ", parsed!.RawInput);
    }

    [Fact]
    public void AcceptsTabAndNewlineAsSeparators()
    {
        // ⚠️ 四个空白字符都要认。只认空格会让 `/compact\tx` 被判成"不是命令"——
        //    而 tab 分隔在某些输入法里很常见。
        Assert.Equal("compact", CommandLine.Parse("/compact\tx")!.Name);
        Assert.Equal("compact", CommandLine.Parse("/compact\nx")!.Name);
        Assert.Equal("compact", CommandLine.Parse("/compact\rx")!.Name);
        Assert.Equal("compact", CommandLine.Parse("/compact x")!.Name);
    }

    [Fact]
    public void AcceptsLowercaseLettersDigitsUnderscoreAndHyphen()
    {
        Assert.Equal("a", CommandLine.Parse("/a")!.Name);
        Assert.Equal("cmd1", CommandLine.Parse("/cmd1")!.Name);
        Assert.Equal("my_cmd", CommandLine.Parse("/my_cmd")!.Name);
        Assert.Equal("my-cmd", CommandLine.Parse("/my-cmd")!.Name);
    }

    [Fact]
    public void RejectsAnUppercaseName()
    {
        // ⚠️ 命名空间刻意保持窄：允许大写会让 `/Compact` 与 `/compact` 变成两个命令，
        //    而它们在用户看来是同一个。
        Assert.Null(CommandLine.Parse("/Compact"));
        Assert.Null(CommandLine.Parse("/COMPACT"));
    }

    [Fact]
    public void RejectsANameThatStartsWithANonLetter()
    {
        Assert.Null(CommandLine.Parse("/1cmd"));
        Assert.Null(CommandLine.Parse("/_cmd"));
        Assert.Null(CommandLine.Parse("/-cmd"));
    }

    [Fact]
    public void RejectsADottedOrSlashedName()
    {
        Assert.Null(CommandLine.Parse("/my.cmd"));
        Assert.Null(CommandLine.Parse("/a/b"));
    }

    [Fact]
    public void RejectsALineWithoutALeadingSlash()
    {
        // ⚠️ 斜杠必须在**行首**：`please run /compact` 不是命令，是一次普通对话。
        Assert.Null(CommandLine.Parse("compact"));
        Assert.Null(CommandLine.Parse("please run /compact"));
        Assert.Null(CommandLine.Parse(" /compact"));
    }

    [Fact]
    public void RejectsAnEmptyLine()
    {
        Assert.Null(CommandLine.Parse(string.Empty));
        Assert.Null(CommandLine.Parse("/"));
    }

    [Fact]
    public void TheNameStopsAtTheFirstNonNameCharacter()
    {
        // ⚠️ 结尾那个前瞻 `(?=$|[\t\n\r ])` 是核心：
        //    名字必须在第一个非名字字符处停下，而不是贪婪吞掉后面的内容。
        var parsed = CommandLine.Parse("/compacted now");

        // `compacted` 本身是合法命令名（全是小写字母），所以这里解析成它。
        Assert.Equal("compacted", parsed!.Name);
        Assert.Equal(" now", parsed.RawInput);
    }

    [Fact]
    public void ADigitRightAfterTheNameIsPartOfIt()
    {
        // 与上一格互补：数字是名字的一部分，不是分隔。
        Assert.Equal("cmd1x", CommandLine.Parse("/cmd1x")!.Name);
    }

    [Fact]
    public void RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => CommandLine.Parse(null!));
    }

    [Fact]
    public void TwoNamesThatDifferOnlyByCaseAreNotBothAccepted()
    {
        // ⚠️ 与 `RejectsAnUppercaseName` 互补：这里钉的是"大小写不产生两个命令"这个后果。
        var lower = CommandLine.Parse("/compact");
        var upper = CommandLine.Parse("/Compact");

        Assert.NotNull(lower);
        Assert.Null(upper);
    }
}
