namespace Dsh.Tools.Tests;

/// <summary>
/// 有界输出尾窗口（上游 <c>packages/subprocess/subprocess-local/src/output.ts</c> 的
/// <c>OutputCollector</c>；判据 <c>tests/spawn.spec.ts</c> 的 <c>describe('OutputCollector')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落<strong>纯内存</strong>那一半。</b> 上游 <c>describe('OutputCollector')</c> 有 15 条
/// <c>it</c>，其中 14 条要真文件系统（<c>spillOptions()</c> 用 <c>mkdtempSync</c> 造目录、用
/// <c>vi.spyOn(fs)</c> 注入 <c>closeSync</c>／<c>openSync</c>／<c>writeSync</c> 失败）。本片落
/// **不碰文件系统**的那三条：尾窗口按字节精确、增量读的 lossy 判据、以及分块不影响尾内容。
/// 落盘那半边如实留后，记 <c>C373</c>。
/// </para>
/// <para>
/// <b>⚠️ 三条判据的观察点都在「内存窗口」上</b>，与上游逐字对应：
/// <list type="number">
/// <item><c>retains a byte-exact tail across uneven chunk boundaries</c>（T643）——纯 tail-only，
/// 上游就是 <c>new OutputCollector(10, 'exact-tail', undefined)</c>。</item>
/// <item><c>readFrom returns increments and flags lossy reads</c>（T644）——三段增量读，
/// 第三段因为窗口滑过去而 lossy。上游这条虽带 spill options，但**断言的每一项都与落盘无关**。</item>
/// <item><c>keeps the tail of a single oversized chunk</c>（T645）的**尾文本那一半**——
/// 上游那条还断言了 spill 文件内容，那一句不落。</item>
/// </list>
/// </para>
/// </remarks>
public sealed class OutputTailTests
{
    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    /// <summary>
    /// 一比一：<c>retains a byte-exact tail across uneven chunk boundaries</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这是本片最能咬人的一条。</b> 三条分块 <c>aaaa</c>／<c>bbbbbb</c>／<c>cc</c> 共 12 字节，
    /// 上限 10 ⇒ 尾必须是**恰好 10 字节**的 <c>aabbbbbbcc</c>。只按整块丢（丢掉第一块 <c>aaaa</c>）
    /// 会留下 8 字节的 <c>bbbbbbcc</c>——比该有的少两个字节，而诊断尾恰恰要求"最后 maxBytes"。
    /// </remarks>
    [Fact]
    public void RetainsAByteExactTailAcrossUnevenChunkBoundaries()
    {
        var tail = new OutputTail(10);

        tail.Push(Bytes("aaaa"));
        tail.Push(Bytes("bbbbbb"));
        tail.Push(Bytes("cc"));

        var output = tail.Finalize();

        Assert.Equal("aabbbbbbcc", output.Text);
        Assert.Equal(10, System.Text.Encoding.UTF8.GetByteCount(output.Text));
        Assert.True(output.Truncated);
    }

    /// <summary>
    /// 一比一：<c>readFrom returns increments and flags lossy reads</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三个观察点：</b>① 首次读从 0 开始、非 lossy、<c>NextOffset == 5</c>；
    /// ② 第二次读拿上一段的 <c>NextOffset</c>、拿到纯增量 <c>bbbbb</c>；
    /// ③ 推入 20 字节后窗口滑过上一段的偏移 ⇒ **lossy**，且返回的是整个保留窗口（10 字节）。
    /// </para>
    /// <para>
    /// <b>第三段是这条判据的全部价值。</b> 把 lossy 判成非 lossy，调用方会以为没漏字节——
    /// 而实际上它拿到的只是"最后的窗口"，缺口在没有落盘的部署里**永久丢失**。
    /// </para>
    /// </remarks>
    [Fact]
    public void ReadsIncrementsAndFlagsLossyReads()
    {
        var tail = new OutputTail(10);

        tail.Push(Bytes("aaaaa"));
        var first = tail.ReadFrom(0);
        Assert.Equal("aaaaa", first.Delta);
        Assert.False(first.Lossy);
        Assert.Equal(5, first.NextOffset);

        tail.Push(Bytes("bbbbb"));
        var second = tail.ReadFrom(first.NextOffset);
        Assert.Equal("bbbbb", second.Delta);
        Assert.False(second.Lossy);

        // 推够多，把窗口推过上一段的偏移。
        tail.Push(Bytes(new string('c', 20)));
        var third = tail.ReadFrom(second.NextOffset);
        Assert.True(third.Lossy);
        Assert.Equal(new string('c', 10), third.Delta);
    }

    /// <summary>
    /// 一比一：<c>keeps the tail of a single oversized chunk</c> 的<strong>尾文本那一半</strong>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 上游那条还断言了落盘文件里是完整 16 字节。</b> 本片不落落盘半边，所以只声明
    /// 「一块就超上限时，留下的是它的最后 10 字节且标记截断」。这一半本身就是上限逻辑的边界：
    /// 16 字节一块、上限 10 ⇒ 裁掉前 6 字节，不是整块丢（整块丢会留空窗口）。
    /// </remarks>
    [Fact]
    public void KeepsTheTailOfASingleOversizedChunk()
    {
        var tail = new OutputTail(10);

        tail.Push(Bytes("0123456789abcdef"));

        var output = tail.Finalize();

        Assert.Equal("6789abcdef", output.Text);
        Assert.True(output.Truncated);
    }

    /// <summary>
    /// 补判据：不超过上限时**不标记截断**，且尾内容就是全文。
    /// </summary>
    /// <remarks>
    /// <b>这条守的是「恰好等于上限不算截断」。</b> 上游另有
    /// <c>does not truncate output exactly at the cap</c>（那条走真进程，本片不落）；
    /// 但它的判据落在同样的窗口逻辑上，所以在纯内存层可以直接钉住：
    /// 12 字节上限、推 12 字节 ⇒ <c>Truncated</c> 必须为 <see langword="false"/>。
    /// </remarks>
    [Fact]
    public void DoesNotFlagTruncationWhenTheStreamExactlyFitsTheCap()
    {
        var tail = new OutputTail(12);

        tail.Push(Bytes("abcdefghijkl"));

        var output = tail.Finalize();

        Assert.Equal("abcdefghijkl", output.Text);
        Assert.False(output.Truncated);
        Assert.False(tail.Dropped);
        Assert.Equal(12, tail.TotalBytes);
    }

    /// <summary>
    /// 补判据：上限为负时<strong>当场抛</strong>，不留一个语义未定义的对象。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 负上限没有"合理"解释。</b> 一个负数上限会让 <c>while (_bytes &gt; _maxBytes)</c>
    /// 在每一轮都成立、且裁剪量算出来是"负数"——于是要么死循环、要么裁掉更多。上游用
    /// <c>Number</c> 收它（负数在那里是个能构造出来的输入），本仓用
    /// <see cref="ArgumentOutOfRangeException"/> 把"这个参数不合法"说清楚。
    /// </remarks>
    [Fact]
    public void RejectsANegativeCap()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OutputTail(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OutputTail(int.MinValue));

        // 零是合法的：一个"什么都不留"的窗口。
        var empty = new OutputTail(0);
        empty.Push(Bytes("abc"));
        var output = empty.Finalize();
        Assert.Equal(string.Empty, output.Text);
        Assert.True(output.Truncated);
    }
}
