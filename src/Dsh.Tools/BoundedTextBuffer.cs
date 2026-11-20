namespace Dsh.Tools;

/// <summary>
/// 有界的 UTF-16 文本滚动缓冲（上游 <c>terminal-bash/src/session.ts</c> 内部的
/// <c>BoundedTextBuffer</c>）：同时受最大字节数与最大行数约束，驱逐只从头发生，
/// 且绝不把一个 surrogate pair 拆成两半。
/// </summary>
/// <remarks>
/// <b>⚠️ 这不是 <see cref="OutputTail"/>。</b> <see cref="OutputTail"/> 是 subprocess-local 的
/// <b>字节坐标</b>流窗口（读按 <c>fromByte</c>）；这里是终端会话的<b>文本</b>缓冲
/// （读按行 offset/count、驱逐按行与 UTF-8 字节双界）。上游是两个包的两个类，本仓不合并。
/// <para>
/// <b>⚠️ 为什么用链表分块而不是一个 string。</b> 上游注释说得很直白：
/// "Retention work is amortized over appended text"——头块只前进 <c>start</c> 指针，
/// 不反复切一个大字符串；只有 <c>start</c> 走过一半才拷贝剩余部分（均摊到已丢弃的文本上）。
/// 对 4 MiB 滚动缓冲、每次读几 KB 的终端，这决定了是 O(1) 还是 O(n²)。
/// </para>
/// <para>
/// <b>⚠️ surrogate pair 跨块是本类最容易错的一格。</b> append 时若上一块以 high surrogate 结尾、
/// 新块以 low surrogate 开头，两块拼接会把两个各 3 字节的孤立代理合成一个 4 字节码点，
/// 字节计数要减 2。驱逐时反过来：头块首码元是 high、下一码元（可能跨块）是 low 时，
/// 一次驱逐 2 个码元、减 4 字节，绝不只驱一半。
/// </para>
/// </remarks>
public sealed class BoundedTextBuffer
{
    /// <summary>分块合并的上限（上游 <c>COALESCED_CHUNK_UNITS</c>）。</summary>
    private const int CoalescedChunkUnits = 4096;

    private sealed class TextChunk
    {
        public required string Text { get; set; }
        public int Start { get; set; }
        public TextChunk? Next { get; set; }
    }

    private readonly int _maxBytes;
    private readonly int? _maxLines;
    private TextChunk? _head;
    private TextChunk? _tail;
    private int _bytes;
    private int _newlines;
    private int _lastCodeUnit;
    private bool _dropped;

    /// <summary>建一个有界文本缓冲。</summary>
    /// <param name="maxBytes">保留的最大 UTF-8 字节数。</param>
    /// <param name="maxLines">保留的最大行数；<see langword="null"/> 表示只按字节界。</param>
    public BoundedTextBuffer(int maxBytes, int? maxLines = null)
    {
        _maxBytes = maxBytes;
        _maxLines = maxLines;
    }

    /// <summary>是否因上限丢过文本（一旦置位，consume 前不会清）。</summary>
    public bool Truncated => _dropped;

    /// <summary>当前是否没有保留任何文本。</summary>
    public bool IsEmpty => _head is null;

    /// <summary>推入一块文本。</summary>
    /// <param name="text">已洗净的终端文本（可含孤立代理）。</param>
    /// <remarks>
    /// <b>⚠️ 不替换孤立代理。</b> 上游用 <c>Buffer.from(text,'utf16le').toString('utf16le')</c>
    /// 复制一份 UTF-16，正是因为常规字符串处理会把孤立代理换成 U+FFFD。C# 的
    /// <see cref="string"/> 本就是 UTF-16，切片与拼接天然保留孤立代理，无需额外复制；
    /// 但合并/收缩时仍整段 <see cref="string.Substring(int)"/> 以切断对大输入的引用。
    /// </remarks>
    public void Append(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        // 上游把 text 复制一份（utf16le round-trip）以切断对调用方大字符串的引用。
        // C# string 不可变、Substring/ToString 会新建，这里用 string.Concat 的空前缀达到同样效果
        // ——并且分行时不再另建，避免为每次小 append 分配两次。
        text = string.Concat("\0", text).Substring(1);
        _bytes += Utf8ByteLength(text);

        var tail = _tail;
        if (tail is not null)
        {
            var last = _lastCodeUnit;
            var first = text[0];
            // 拼接把两个孤立的三字节代理合成一个四字节码点 ⇒ 占用少了 2。
            if (last is >= (char)0xd800 and <= (char)0xdbff && first is >= (char)0xdc00 and <= (char)0xdfff)
            {
                _bytes -= 2;
            }
        }

        for (var index = text.IndexOf('\n'); index != -1; index = text.IndexOf('\n', index + 1))
        {
            _newlines += 1;
        }

        _lastCodeUnit = text[^1];

        // 头块只前进 start，不反复切大字符串；尾块够小就合并，减少链表节点。
        if (tail is not null && !ReferenceEquals(tail, _head) && tail.Text.Length + text.Length <= CoalescedChunkUnits)
        {
            tail.Text += text;
        }
        else
        {
            if (tail is not null && tail.Text.Length <= CoalescedChunkUnits)
            {
                tail.Text = string.Concat("\0", tail.Text).Substring(1);
            }

            var chunk = new TextChunk { Text = text, Start = 0, Next = null };
            if (tail is null)
            {
                _head = chunk;
            }
            else
            {
                tail.Next = chunk;
            }

            _tail = chunk;
        }

        while (_head is not null
               && (_bytes > _maxBytes || (_maxLines is { } limit && _newlines >= limit)))
        {
            var head = _head;
            var first = head.Text[head.Start];
            var second = head.Start + 1 < head.Text.Length
                ? head.Text[head.Start + 1]
                : head.Next?.Text[0];
            var paired = first is >= (char)0xd800 and <= (char)0xdbff
                         && second is >= (char)0xdc00 and <= (char)0xdfff;
            _bytes -= paired ? 4 : CodeUnitByteLength(first);
            if (first == '\n')
            {
                _newlines -= 1;
            }

            Advance(paired ? 2 : 1);
            _dropped = true;
        }

        // start 走过一半才拷贝剩余部分：把复制成本均摊到已丢弃的文本上，
        // 又避免一个小后缀一直拖着一大块输入。
        var current = _head;
        if (current is not null && current.Start >= current.Text.Length / 2)
        {
            current.Text = current.Text.Substring(current.Start);
            current.Start = 0;
        }
    }

    /// <summary>取出并清空：返回当前全部文本与截断标志，然后重置到空缓冲。</summary>
    /// <returns>被取走的文本与本次是否截断。</returns>
    public (string Delta, bool Truncated) Consume()
    {
        var (text, truncated) = Snapshot();
        _head = null;
        _tail = null;
        _bytes = 0;
        _newlines = 0;
        _dropped = false;
        return (text, truncated);
    }

    /// <summary>只读当前保留的文本与截断标志。</summary>
    /// <returns>当前快照。</returns>
    public (string Text, bool Truncated) Snapshot()
    {
        var chunks = new List<string>();
        for (var chunk = _head; chunk is not null; chunk = chunk.Next)
        {
            chunks.Add(chunk.Text.Substring(chunk.Start));
        }

        return (string.Concat(chunks), _dropped);
    }

    private void Advance(int units)
    {
        while (units > 0 && _head is not null)
        {
            var head = _head;
            var count = Math.Min(units, head.Text.Length - head.Start);
            head.Start += count;
            units -= count;
            if (head.Start == head.Text.Length)
            {
                _head = head.Next;
            }
        }

        if (_head is null)
        {
            _tail = null;
        }
    }

    /// <summary>整串的 UTF-8 字节数；孤立代理按替换字符 U+FFFD 计 3 字节（与 JS Buffer 一致）。</summary>
    private static int Utf8ByteLength(string text)
    {
        var bytes = 0;
        for (var i = 0; i < text.Length; i += 1)
        {
            var code = text[i];
            if (code is >= (char)0xd800 and <= (char)0xdbff && i + 1 < text.Length && text[i + 1] is >= (char)0xdc00 and <= (char)0xdfff)
            {
                bytes += 4;
                i += 1; // 代理对只计一次。
            }
            else
            {
                bytes += CodeUnitByteLength(code);
            }
        }

        return bytes;
    }

    /// <summary>单个 UTF-16 码元作为孤立字符的 UTF-8 字节数（代理算 3）。</summary>
    private static int CodeUnitByteLength(char code) => code < 0x80 ? 1 : code < 0x800 ? 2 : 3;
}
