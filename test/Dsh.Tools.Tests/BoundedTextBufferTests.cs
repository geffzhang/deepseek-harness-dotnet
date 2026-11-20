using System.Text;

namespace Dsh.Tools.Tests;

/// <summary>
/// 有界文本滚动缓冲判据（上游 <c>terminal-bash/tests/session-buffer.spec.ts</c> 里
/// 直接操作 <c>session['scrollback']</c> 的那两组 + 追加边界）。
/// </summary>
/// <remarks>
/// <b>⚠️ 用独立 oracle，不用「同一算法写两遍」。</b> 上游的 <see cref="ReferenceBuffer"/>
/// 故意用另一种算法（eager line-first 截断，然后从尾部逐字符数 UTF-8 字节），
/// 与本实现的「链表分块 + 从头部驱逐」完全不同。两者逐块对撞才叫独立判过；
/// 若 oracle 照抄被判实现的算法，任何一处一起错都会假绿。
/// </remarks>
public sealed class BoundedTextBufferTests
{
    /// <summary>上游 <c>referenceTail</c> 的逐字翻译：从尾部逐字符数 UTF-8 字节。</summary>
    private static (string Text, bool Truncated) ReferenceTail(string text, int maxBytes)
    {
        if (Utf8(text) <= maxBytes)
        {
            return (text, false);
        }

        // JS `Array.from(text)` 按码点分组，但**孤立代理原样保留**（不换成 U+FFFD）。
        // C# 的 EnumerateRunes() 会把孤立代理替换掉，所以手写按码元分组：
        // high+low 相邻合成一个元素（4 字节），孤立代理单独成元素（3 字节）。
        var chars = new List<string>();
        for (var i = 0; i < text.Length; i += 1)
        {
            if (text[i] is >= (char)0xd800 and <= (char)0xdbff
                && i + 1 < text.Length
                && text[i + 1] is >= (char)0xdc00 and <= (char)0xdfff)
            {
                chars.Add(text.Substring(i, 2));
                i += 1;
            }
            else
            {
                chars.Add(text[i].ToString());
            }
        }

        var bytes = 0;
        var start = chars.Count;
        while (start > 0)
        {
            var size = Utf8(chars[start - 1]);
            if (bytes + size > maxBytes)
            {
                break;
            }

            bytes += size;
            start -= 1;
        }

        return (string.Concat(chars.Skip(start)), true);
    }

    private static int Utf8(string text) => Encoding.UTF8.GetByteCount(text);

    /// <summary>上游独立 oracle <c>ReferenceBuffer</c>：先按行截，再按字节尾截。</summary>
    private sealed class ReferenceBuffer(int maxBytes, int? maxLines = null)
    {
        private string _text = string.Empty;
        private bool _truncated;

        public void Append(string chunk)
        {
            if (chunk.Length == 0)
            {
                return;
            }

            _text += chunk;
            if (maxLines is { } limit)
            {
                var lines = _text.Split('\n');
                if (lines.Length > limit)
                {
                    _text = string.Join('\n', lines.Skip(lines.Length - limit));
                    _truncated = true;
                }
            }

            var (text, truncated) = ReferenceTail(_text, maxBytes);
            _text = text;
            _truncated |= truncated;
        }

        public (string Text, bool Truncated) Snapshot() => (_text, _truncated);

        public (string Text, bool Truncated) Consume()
        {
            var result = (_text, _truncated);
            _text = string.Empty;
            _truncated = false;
            return result;
        }
    }

    [Fact]
    public void APairSplitAcrossTheCoalescedBoundarySurvivesEviction()
    {
        // 上游 'preserves split surrogate pairs when copied coalesced text reaches the eviction head'
        const int limit = 4100;
        var buffer = new BoundedTextBuffer(limit);
        var reference = new ReferenceBuffer(limit);

        string[] chunks = ["H", new string('a', 4095), "\ud83d", "\ude00", "xy", new string('b', 4094), "z", "\ud800", "\udfff"];
        foreach (var chunk in chunks)
        {
            buffer.Append(chunk);
            reference.Append(chunk);
            Assert.Equal(reference.Snapshot(), buffer.Snapshot());
        }

        Assert.Equal(($"y{new string('b', 4094)}z\ud800\udfff", true), buffer.Snapshot());
        Assert.Equal(reference.Consume(), buffer.Consume());
        Assert.Equal(reference.Consume(), buffer.Consume());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(17)]
    public void LoneAndSplitSurrogatesSurviveEverySmallByteLimit(int maxBytes)
    {
        // 上游 it.each [1..17]：只有 UTF-16 路径才会保留孤立代理（TextDecoder 会替换它们）。
        var buffer = new BoundedTextBuffer(maxBytes, 3);
        var reference = new ReferenceBuffer(maxBytes, 3);

        string[] chunks =
        [
            "\ud83d", "\ude00", "x", "\ud83d", "", "\ude00", "\n", "\ud800", "abc", "\udfff",
            new string('p', 120) + "\ud800", "\udfff", "\n\n\n",
        ];
        for (var index = 0; index < chunks.Length; index += 1)
        {
            var chunk = chunks[index];
            buffer.Append(chunk);
            reference.Append(chunk);
            Assert.Equal(reference.Snapshot(), buffer.Snapshot());
            if (index % 3 == 2)
            {
                Assert.Equal(reference.Consume(), buffer.Consume());
                Assert.Equal(reference.Consume(), buffer.Consume());
            }
        }

        Assert.Equal(reference.Consume(), buffer.Consume());
        buffer.Append("x");
        reference.Append("x");
        Assert.Equal(reference.Snapshot(), buffer.Snapshot());
    }

    [Fact]
    public void TrailingEmptyLinesCountTowardTheLineBound()
    {
        var buffer = new BoundedTextBuffer(64, 3);

        buffer.Append("a\nb\n");
        Assert.Equal(("a\nb\n", false), buffer.Snapshot());

        buffer.Append("\n");
        // 'a\nb\n\n' 有 4 段（最后一段空），行界 3 ⇒ 丢掉最前面的 'a'。
        Assert.Equal(("b\n\n", true), buffer.Snapshot());

        buffer.Append(string.Empty); // 空块不改任何状态。
        Assert.Equal(("b\n\n", true), buffer.Snapshot());

        buffer.Append("c");
        Assert.Equal(("b\n\nc", true), buffer.Snapshot());
    }

    [Fact]
    public void ConsumeResetsTruncationButScrollbackEvictionStaysStickyUntilConsumed()
    {
        var buffer = new BoundedTextBuffer(4);
        buffer.Append("abcdef");
        Assert.True(buffer.Truncated);
        Assert.Equal(("cdef", true), buffer.Consume());

        // consume 之后是干净的：新一块不继承上一轮的截断标志。
        Assert.False(buffer.Truncated);
        buffer.Append("xy");
        Assert.Equal(("xy", false), buffer.Consume());
    }

    [Fact]
    public void ExactBoundaryDoesNotTruncate()
    {
        var buffer = new BoundedTextBuffer(3);
        buffer.Append("abc");
        Assert.Equal(("abc", false), buffer.Snapshot());
        Assert.False(buffer.Truncated);

        buffer.Append("d");
        Assert.Equal(("bcd", true), buffer.Snapshot());
    }

    [Fact]
    public void MultibyteCharactersAreEvictedByCodePointNotByCodeUnit()
    {
        var buffer = new BoundedTextBuffer(5);
        var reference = new ReferenceBuffer(5);
        foreach (var chunk in new[] { "界😀é", "😀é", "é", "😀" })
        {
            buffer.Append(chunk);
            reference.Append(chunk);
            Assert.Equal(reference.Snapshot(), buffer.Snapshot());
        }
    }

    [Fact]
    public void TinyProducerChunksSurviveCoalescedNodeRollovers()
    {
        // 上游 'retains tiny producer chunks through multiple coalesced-node rollovers' 的缩小版：
        // 逐字符推 5000 个，跨过 4096 的合并边界，检查每个检查点与「取最后 limit 个码元」一致。
        const int limit = 5000;
        var buffer = new BoundedTextBuffer(limit);
        var text = new string('x', 10) + new string('y', 10);
        var stream = string.Concat(Enumerable.Repeat(text, 400)); // 8000 码元

        for (var index = 0; index < stream.Length; index += 1)
        {
            buffer.Append(stream[index].ToString());
        }

        var expected = stream[Math.Max(0, stream.Length - limit)..];
        Assert.Equal((expected, true), buffer.Snapshot());
    }
}
