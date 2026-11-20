using System.Text;

namespace Dsh.Tools.Tests;

/// <summary>
/// 终端清洗判据（上游 <c>terminal-bash/tests/sanitize.spec.ts</c>，76 行全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 期望值全部逐字抄上游。</b> 转义序列的边界（BEL vs ST、CSI 终字节、独立 CR）
/// 差一格就是另一种渲染结果，不能凭「看起来对」写。
/// <para>
/// <b>⚠️ 断言写在动作后果上。</b> 每个跨块场景都写成「push 第一块 → push 第二块 → 看返回值」，
/// 而不是只看最终拼接 —— 因为「第一块当场吐出 ESC」这种错法，最终拼接可能碰巧一样。
/// </para>
/// </remarks>
public sealed class TerminalSanitizerTests
{
    private const string Esc = "\u001b";

    private static SanitizedChunk Push(TerminalSanitizer s, string chunk) => s.Push(chunk);

    [Fact]
    public void ASplitCsiAndOwnedOscPromptAreRecognizedAcrossChunks()
    {
        var s = new TerminalSanitizer(64);

        // split CSI：'red ESC[3' + '1m text ESC[0m CRLF' —— 两半拼起来才是一个完整 SGR。
        var first = Push(s, $"red{Esc}[3");
        Assert.Equal("red", first.Text);
        Assert.False(first.Prompt);
        Assert.False(first.HasPromptTail);

        var second = Push(s, $"1m text{Esc}[0m\r\n");
        Assert.Equal(" text\n", second.Text);
        Assert.False(second.Prompt);

        // owned OSC：'ESC]133;D;0 BEL' 是标记，下一块的 'dsh> ' 是尾巴。
        var third = Push(s, $"{Esc}]133;");
        Assert.Equal(string.Empty, third.Text);
        Assert.False(third.Prompt); // 标记还没完整，说 true 会让上层提前判 idle。

        var fourth = Push(s, $"D;0\u0007dsh> ");
        Assert.Equal("dsh> ", fourth.Text);
        Assert.True(fourth.Prompt);
        Assert.True(fourth.HasPromptTail);
        Assert.Equal("dsh> ", fourth.PromptTail);
    }

    [Fact]
    public void UnrelatedOscShortEscapesBelAndIncompleteTailAreDropped()
    {
        var s = new TerminalSanitizer(64);

        // OSC 标题（BEL 终止）+ ST 终止 + 两字节 ESC7 + BEL + 另一 OSC（ST 终止），
        // 全丢，只留 'abc'。
        var all = Push(s, $"a{Esc}]0;title\u0007b{Esc}\\{Esc}7c\u0007");
        Assert.Equal("abc", all.Text);
        Assert.False(all.Prompt);

        // 末尾孤立 ESC：不当正文吐出，也不标 prompt。
        var tail = Push(s, $"tail{Esc}");
        Assert.Equal("tail", tail.Text);
        Assert.False(tail.Prompt);
        Assert.Equal(string.Empty, s.Flush()); // 未完成的转义在 flush 时丢弃。

        // OSC 用 BEL 终止 vs 用 ST 终止，两种都要吃掉整段，中间的 'middle' 留下。
        Assert.Equal("middle", Push(s, $"{Esc}]0;one\u0007middle{Esc}\\").Text);
        Assert.Equal("middle", Push(s, $"{Esc}]0;one{Esc}\\middle\u0007").Text);

        // 只有 OSC 没有正文：空串，不是 ESC 残留。
        Assert.Equal(string.Empty, Push(s, $"{Esc}]0;title{Esc}\\").Text);
    }

    [Fact]
    public void NormalizeTerminalTextHandlesCrlfStandaloneCrAndBel()
    {
        Assert.Equal("a\nb\nc", TerminalSanitizer.NormalizeTerminalText("a\r\nb\rc\u0007"));
    }

    [Fact]
    public void TrailingCarriageReturnIsCarriedAcrossChunksAndFlushed()
    {
        var s = new TerminalSanitizer(64);

        Assert.Equal("a", Push(s, "a\r").Text);
        // 下一块开头的 LF 与上一块的 CR 合成 CRLF —— 若上一块当场把 CR 变成 LF，
        // 这里会得到两个换行。
        Assert.Equal("\nb", Push(s, "\nb").Text);

        // 独立 CR 收在 pending 里，不算正文；flush 补一个 LF 收口。
        Assert.Equal(string.Empty, Push(s, "\r").Text);
        Assert.Equal("\n", s.Flush());
    }

    [Fact]
    public void PromptTailAfterAMarkerInALaterChunkIsReported()
    {
        var s = new TerminalSanitizer(64);

        var marker = Push(s, $"{Esc}]133;D;0\u0007");
        Assert.Equal(string.Empty, marker.Text);
        Assert.True(marker.Prompt);
        Assert.True(marker.HasPromptTail);
        Assert.Equal(string.Empty, marker.PromptTail); // 键在、尾巴空。

        // 标记之后的正文进 promptTail，但本块不再报 prompt（标记只报一次）。
        var tail = Push(s, "dsh> ");
        Assert.Equal("dsh> ", tail.Text);
        Assert.False(tail.Prompt);
        Assert.True(tail.HasPromptTail);
        Assert.Equal("dsh> ", tail.PromptTail);
    }

    [Fact]
    public void TwoMarkersInOneChunkLeaveOnlyTheLastPromptTail()
    {
        var s = new TerminalSanitizer(64);

        // shell 在一个 data 块里连出两次提示符（快速命令）：尾巴必须是**最后一个**标记之后的。
        // 若第二个标记不清空 promptTail，这里会得到 'first second'（第一次的尾巴没被丢掉）。
        var r = Push(
            s,
            $"{Esc}]133;D;0\u0007first {Esc}]133;D;0\u0007second");
        Assert.True(r.Prompt);
        Assert.Equal("second", r.PromptTail);
        Assert.Equal("first second", r.Text);
    }

    [Fact]
    public void AnOversizedUnterminatedOscIsDiscardedThroughBel()
    {
        var s = new TerminalSanitizer(8);
        Assert.Equal(string.Empty, Push(s, $"{Esc}]0;{new string('x', 16)}").Text);

        // 超界后进入丢弃态：一路丢到 BEL，BEL 之后的 'tail' 才是正文。
        var after = Push(s, "more\u0007tail");
        Assert.Equal("tail", after.Text);
        Assert.False(after.Prompt);
    }

    [Fact]
    public void AnOversizedUnterminatedOscIsDiscardedThroughStringTerminator()
    {
        var s = new TerminalSanitizer(8);
        Push(s, $"{Esc}]0;{new string('x', 16)}");

        // ST 分两块到达：先 'more ESC'（ESC 在块尾），再 '\\tail'。
        Assert.Equal(string.Empty, Push(s, $"more{Esc}").Text);
        Assert.Equal("tail", Push(s, "\\tail").Text);
    }

    [Fact]
    public void AnOversizedUnterminatedOscWithDirectStIsDiscarded()
    {
        var s = new TerminalSanitizer(8);
        Push(s, $"{Esc}]0;{new string('x', 16)}");

        Assert.Equal("tail", Push(s, $"more{Esc}\\tail").Text);
    }

    [Fact]
    public void AnOversizedOscWithFalseStKeepsDiscardingUntilBel()
    {
        var s = new TerminalSanitizer(8);
        Push(s, $"{Esc}]0;{new string('x', 16)}");

        // ESC 后跟的不是 '\\' ⇒ 不是 ST，继续丢；下一个 BEL 才收口。
        Assert.Equal(string.Empty, Push(s, Esc).Text);
        Assert.Equal(string.Empty, Push(s, "more").Text);
        Assert.Equal("tail", Push(s, "\u0007tail").Text);
    }

    [Fact]
    public void AnOversizedOscWithANonTerminatingEscapeKeepsDiscardingUntilBel()
    {
        var s = new TerminalSanitizer(8);
        Push(s, $"{Esc}]0;{new string('x', 16)}");

        // 丢弃态里的 ESC + 普通字符不是 ST，不能结束丢弃。
        Assert.Equal("tail", Push(s, $"more{Esc}xmore\u0007tail").Text);
    }

    [Fact]
    public void AnOversizedUnterminatedCsiIsDiscardedThroughItsFinalByte()
    {
        var s = new TerminalSanitizer(8);
        Assert.Equal(string.Empty, Push(s, $"{Esc}[{new string('1', 16)}").Text);

        // CSI 丢弃态：'123' 全丢（都 < 0x40）；'m' 是终字节，之后的 'text' 才是正文。
        Assert.Equal(string.Empty, Push(s, "123").Text);
        Assert.Equal("text", Push(s, "mtext").Text);
    }

    [Fact]
    public void AnOversizedSequenceIsResetByFlush()
    {
        var s = new TerminalSanitizer(8);
        Push(s, $"{Esc}]0;{new string('x', 16)}");
        Assert.Equal(string.Empty, s.Flush());

        // flush 后丢弃态清空 —— 否则下一段正常正文会被继续吃掉。
        Assert.Equal("text", Push(s, "text").Text);
    }

    [Fact]
    public void TheByteBoundCountsUtf8BytesNotUtf16CodeUnits()
    {
        // ⚠️ 这一条必须有牙齿：要用一个**只有两种口径分叉**的观察点。
        //   `\x1b]133;D;` + 5 汉字：UTF-16 码元 = 8 + 5 = 13 ≤ 16（不超界）；
        //   UTF-8 字节 = 8 + 15 = 23 > 16（超界）。
        // 而内容恰好以私有标记前缀开头 —— 超界丢弃 ⇒ 标记认不出；不超界 ⇒ 标记认得出。
        // （首版用 `\x1b]0;` + 汉字，两种口径下一块都吐 'tail'，是一条没有牙齿的断言。）
        var s = new TerminalSanitizer(16);
        var first = Push(s, $"{Esc}]133;D;{new string('中', 5)}");
        Assert.Equal(string.Empty, first.Text);
        Assert.False(first.Prompt); // 这一块没有 BEL，标记还没完成。

        var second = Push(s, "\u0007dsh> ");
        Assert.Equal("dsh> ", second.Text);
        // 按 UTF-8 计已超界 ⇒ 整段 OSC 被丢，prompt 认不出。
        // 若按 UTF-16 计（13 ≤ 16）则不会进丢弃态，下面的 BEL 会完成 133;D; 标记 ⇒
        // prompt=true、promptTail='dsh> ' —— 那一版会在这一行红。
        Assert.False(second.Prompt);
        Assert.False(second.HasPromptTail);
    }
}
