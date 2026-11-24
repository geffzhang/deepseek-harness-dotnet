namespace Dsh.Infra.Tests;

using System.Text;

using Dsh.Infra;

/// <summary>
/// 流首 UTF-8 BOM 剥离的判据（<c>E001</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么这件事要单独一片：</b>WHATWG <c>TextDecoder</c> 在流开始时自动剥 BOM，
/// .NET <see cref="Decoder"/> 不剥。同一份输入，上游读到的首个字段名正常、本仓的带一个
/// 隐形前缀——外部表现是"工具偶尔抽风"。
/// </para>
/// <para>
/// <b>这组判据的重心在"跨 chunk"</b>：一个 3 字节的 BOM 完全可能只有第一个字节
/// （<c>0xEF</c>）落在首 chunk，此时解出零个字符。把它当"首个结果非空"去判就会错过时机。
/// </para>
/// </remarks>
public sealed class LeadingBomStripperTests
{
    private static readonly byte[] BomBytes = [0xEF, 0xBB, 0xBF];

    [Fact]
    public void ALeadingBomIsStrippedOnTheFirstDecode()
    {
        var stripper = new LeadingBomStripper();

        var text = stripper.Decode([.. BomBytes, .. "{\"a\":1}"u8]);

        Assert.Equal("{\"a\":1}", text);
        Assert.True(stripper.HasSeenText);
    }

    [Fact]
    public void NoBomMeansNothingIsRemoved()
    {
        var stripper = new LeadingBomStripper();

        var text = stripper.Decode("{\"a\":1}"u8);

        Assert.Equal("{\"a\":1}", text);
        Assert.True(stripper.HasSeenText);
    }

    [Fact]
    public void ABomSplitAcrossChunksIsStillStripped()
    {
        // ⚠️ **本片最要紧的一条。** 首 chunk 只有 0xEF —— 解出**零个字符**。
        //    如果实现按"首个 chunk"判，就会认为"第一个 chunk 没有 BOM"，于是不剥；
        //    等第二个 chunk 把 BOM 补完，那个 U+FEFF 就留在文本里了。
        var stripper = new LeadingBomStripper();

        var first = stripper.Decode([0xEF]);
        Assert.Equal(string.Empty, first);
        Assert.False(stripper.HasSeenText); // 还没见到"首个非空结果"

        var second = stripper.Decode([0xBB, 0xBF]);
        Assert.Equal(string.Empty, second); // 只凑出一个 BOM 字符，剥完就是空

        var third = stripper.Decode("{\"a\":1}"u8);
        Assert.Equal("{\"a\":1}", third);
        Assert.True(stripper.HasSeenText);
    }

    [Fact]
    public void ABomSplitOneByteAtATimeIsStillStripped()
    {
        // 极端形态：三个字节各成一个 chunk。
        var stripper = new LeadingBomStripper();

        Assert.Equal(string.Empty, stripper.Decode([0xEF]));
        Assert.Equal(string.Empty, stripper.Decode([0xBB]));
        Assert.Equal(string.Empty, stripper.Decode([0xBF]));
        Assert.Equal("x", stripper.Decode("x"u8));
    }

    [Fact]
    public void OnlyTheLeadingBomIsStrippedNotLaterOnes()
    {
        // ⚠️ 只在**流首**剥。正文里的 U+FEFF（零宽不换行空格）是合法字符，
        //    剪掉它就是改数据。
        var stripper = new LeadingBomStripper();

        var text = stripper.Decode([.. BomBytes, .. "a\uFEFFb"u8]);

        Assert.Equal("a\uFEFFb", text);
    }

    [Fact]
    public void TheSecondCallNeverStripsAgain()
    {
        // ⚠️ 剥只发生一次。第二次调用的首字符若恰好是 U+FEFF，那是**正文**的一部分。
        var stripper = new LeadingBomStripper();

        Assert.Equal("a", stripper.Decode([.. BomBytes, .. "a"u8]));
        Assert.Equal("\uFEFFb", stripper.Decode("\uFEFFb"u8));
    }

    [Fact]
    public void EmptyInputDoesNotMarkTheStreamAsStarted()
    {
        // ⚠️ 空 chunk 不是"首个非空结果"。它不该消耗掉剥离机会。
        var stripper = new LeadingBomStripper();

        Assert.Equal(string.Empty, stripper.Decode([]));
        Assert.False(stripper.HasSeenText);

        Assert.Equal("a", stripper.Decode([.. BomBytes, .. "a"u8]));
    }

    [Fact]
    public void AnIncompleteMultiByteSequenceYieldsNothing()
    {
        // 半个汉字（UTF-8 三字节里的前两个）不该被强行解成替换字符。
        var stripper = new LeadingBomStripper();

        var partial = stripper.Decode([0xE4, 0xB8]);

        Assert.Equal(string.Empty, partial);
        Assert.False(stripper.HasSeenText);
    }

    [Fact]
    public void StripOnlyRemovesTheFirstCharacter()
    {
        // ⚠️ 只剥**一个**。连着两个 BOM 时第二个要留下——它不是"流首"那一个。
        Assert.Equal("abc", LeadingBomStripper.Strip("\uFEFFabc"));
        Assert.Equal("abc", LeadingBomStripper.Strip("abc"));
        Assert.Equal("\uFEFFabc", LeadingBomStripper.Strip("\uFEFF\uFEFFabc"));
        Assert.Equal(string.Empty, LeadingBomStripper.Strip("\uFEFF"));
    }

    [Fact]
    public void StripDoesNotTrimWhitespace()
    {
        // ⚠️ 它是"剥 BOM"，不是 `TrimStart`。空白是数据。
        Assert.Equal("  a", LeadingBomStripper.Strip("  a"));
        Assert.Equal("  a", LeadingBomStripper.Strip("\uFEFF  a"));
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        var stripper = new LeadingBomStripper();
        Assert.Throws<ArgumentNullException>(() => LeadingBomStripper.Strip(null!));
        _ = stripper;
    }

    [Fact]
    public void TheStripperAcceptsAnotherEncoding()
    {
        // 接口允许换编码，但 BOM 只对 UTF-8 有意义。
        // 这条钉的是"构造上能换"，不是"换了对"——UTF-16 的 BOM 不走这条通道。
        var stripper = new LeadingBomStripper(new UTF8Encoding(false));

        Assert.Equal("a", stripper.Decode([.. BomBytes, .. "a"u8]));
    }
}
