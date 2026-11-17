namespace Dsh.Infra;

using System.Text;

/// <summary>
/// 按字节裁剪文本流：保留前缀、后缀或两者（上游
/// <c>packages/util/output-retention/src/index.ts</c> 的 <c>TextRetainer</c> 类，
/// 165 行；判据 <c>output-retention.spec.ts</c> 的
/// <c>describe('TextRetainer — utf8')</c> 一组共 26 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §451 落了同包三个纯函数；本片落它旁边那个**有状态**的
/// 字节裁剪器：三档策略（<c>head</c>／<c>tail</c>／<c>headTail</c>）、
/// 前缀累加器、后缀滚动窗口、以及收尾时的 UTF-8 边界裁剪。
/// 同包的 <c>ItemRetainer</c>（按项裁剪，6 条判据）**仍不提供方法、不假装成功**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>TextRetainer</c>／<c>TrimTrailingPartialUtf8</c>／
/// <c>TrimLeadingContinuationUtf8</c> 零引用。<c>ReleasedV0PayloadValidation</c> 里的
/// <c>omittedBytes</c> 是**格式 schema 的字段名**（校验迁移期的 JSON），
/// 不是同一个裁剪实现。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>TextRetentionStrategy</c> 是三成员判别联合；
/// 本仓收成一个记录 ＋ <see cref="TextRetentionStrategyKind"/> 三态，
/// <c>MaxBytes</c> 与 <c>HeadBytes</c>／<c>TailBytes</c> 可空
/// （用静态工厂保证只有合法组合能构造）。与 §447／§449／§451 同款处置。
/// </item>
/// <item>
/// 上游 <c>Uint8Array</c> → <see cref="byte"/>[]；<c>subarray</c>（共享底层缓冲的视图）
/// → 本仓用 <see cref="ArraySegment{T}"/> 保存视图，避免每块都复制。
/// </item>
/// <item>
/// <b><c>TextDecoder</c> 默认非致命 ⇒ 畸形字节变 U+FFFD。</b> 本仓用
/// <see cref="Encoding.UTF8"/> 的默认解码（替换字符）——但那句「返回的文本不含 U+FFFD」
/// 不是靠解码器，而是靠**收尾时的两处裁剪**：真正的切口不许留半个码点。
/// </item>
/// <item>
/// 上游 <c>encoder.encode(chunk)</c> 把 <c>string</c> 变 UTF-8 字节；
/// 本仓 <see cref="Encoding.UTF8.GetBytes(string)"/> 等价。
/// </item>
/// </list>
/// </remarks>
public static class TextRetention
{
    /// <summary>
    /// 校验一个字节预算：必须是非负整数（上游 <c>assertBudget</c>）。
    /// </summary>
    /// <param name="value">预算值。</param>
    /// <param name="name">字段名（用于错误消息）。</param>
    /// <exception cref="ArgumentOutOfRangeException">负数。</exception>
    public static void AssertBudget(int value, string name)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(
                name, value, $"{name} must be a non-negative integer");
        }
    }

    /// <summary>
    /// 丢掉结尾不完整的 UTF-8 序列，使前缀切口不产出替换字符
    /// （上游 <c>trimTrailingPartialUtf8</c>）。
    /// </summary>
    /// <param name="bytes">要裁剪的字节。</param>
    /// <returns>裁掉尾部残缺序列后的视图；完整或畸形内部不动。</returns>
    /// <remarks>
    /// <para>
    /// <b>回退最多 3 个延续字节</b>（最长序列 4 字节），停在 lead 字节上；
    /// 若其后字节数少于 lead 声明的长度，序列不完整 ⇒ 裁掉。
    /// </para>
    /// <para>
    /// <b>三种情况原样返回</b>：① 整串都是延续字节（找不到 lead）；
    /// ② lead 不在合法区间（游离延续字节或非法字节）；
    /// ③ 序列完整。<see langword="true"/> 的畸形内部留给解码器替换。
    /// </para>
    /// </remarks>
    public static ArraySegment<byte> TrimTrailingPartialUtf8(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var index = bytes.Length - 1;

        // 延续字节是 0b10xxxxxx；最多回退 3 个（最长序列 4 字节）。
        while (index >= 0 && (bytes[index] & 0xc0) == 0x80 && bytes.Length - index <= 3)
        {
            index -= 1;
        }

        if (index < 0)
        {
            return new ArraySegment<byte>(bytes);
        }

        var lead = bytes[index];
        var expected = lead < 0x80 ? 1 : lead < 0xe0 ? 2 : lead < 0xf0 ? 3 : lead < 0xf8 ? 4 : 0;

        // expected 0 ⇒ 不是 lead 字节（游离延续字节/非法）：原样返回。
        if (expected == 0)
        {
            return new ArraySegment<byte>(bytes);
        }

        return bytes.Length - index < expected
            ? new ArraySegment<byte>(bytes, 0, index)
            : new ArraySegment<byte>(bytes);
    }

    /// <summary>
    /// 丢掉开头的延续字节，使后缀切口从一个 lead/ASCII 字节开始
    /// （上游 <c>trimLeadingContinuationUtf8</c>）。
    /// </summary>
    /// <param name="bytes">要裁剪的字节。</param>
    /// <returns>从第一个非延续字节开始的视图。</returns>
    public static ArraySegment<byte> TrimLeadingContinuationUtf8(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var index = 0;
        while (index < bytes.Length && (bytes[index] & 0xc0) == 0x80)
        {
            index += 1;
        }

        return new ArraySegment<byte>(bytes, index, bytes.Length - index);
    }
}

/// <summary>三档字节裁剪策略的种类（上游 <c>TextRetentionStrategy</c> 判别联合）。</summary>
public enum TextRetentionStrategyKind
{
    /// <summary>只保留前缀。</summary>
    Head,

    /// <summary>只保留后缀（尾部滚动窗口）。</summary>
    Tail,

    /// <summary>同时保留前缀与后缀。</summary>
    HeadTail,
}

/// <summary>
/// 一档字节裁剪策略。
/// </summary>
/// <param name="Kind">三档种类。</param>
/// <param name="MaxBytes">单侧上限；仅 <see cref="TextRetentionStrategyKind.Head"/>／<see cref="TextRetentionStrategyKind.Tail"/> 有值。</param>
/// <param name="HeadBytes">前缀上限；仅 <see cref="TextRetentionStrategyKind.HeadTail"/> 有值。</param>
/// <param name="TailBytes">后缀上限；仅 <see cref="TextRetentionStrategyKind.HeadTail"/> 有值。</param>
public sealed record TextRetentionStrategy(
    TextRetentionStrategyKind Kind,
    int? MaxBytes = null,
    int? HeadBytes = null,
    int? TailBytes = null)
{
    /// <summary>只保留 <paramref name="maxBytes"/> 字节前缀。</summary>
    /// <param name="maxBytes">前缀上限。</param>
    /// <returns>一档 head 策略。</returns>
    public static TextRetentionStrategy Head(int maxBytes) =>
        new(TextRetentionStrategyKind.Head, MaxBytes: maxBytes);

    /// <summary>只保留最后 <paramref name="maxBytes"/> 字节。</summary>
    /// <param name="maxBytes">后缀上限。</param>
    /// <returns>一档 tail 策略。</returns>
    public static TextRetentionStrategy Tail(int maxBytes) =>
        new(TextRetentionStrategyKind.Tail, MaxBytes: maxBytes);

    /// <summary>保留 <paramref name="headBytes"/> 前缀与 <paramref name="tailBytes"/> 后缀。</summary>
    /// <param name="headBytes">前缀上限。</param>
    /// <param name="tailBytes">后缀上限。</param>
    /// <returns>一档 headTail 策略。</returns>
    public static TextRetentionStrategy HeadTail(int headBytes, int tailBytes) =>
        new(TextRetentionStrategyKind.HeadTail, HeadBytes: headBytes, TailBytes: tailBytes);
}

/// <summary>一次 <c>Push</c> 的判定（上游 <c>PushDecision</c>）。</summary>
/// <param name="Kept">这一整块是否被完整保留（一个字节都没被丢）。</param>
/// <param name="Truncated">到目前为止是否已有字节被省略。</param>
public readonly record struct PushDecision(bool Kept, bool Truncated);

/// <summary>收尾时的快照（上游 <c>RetainedText</c>）。</summary>
/// <param name="Text">裁剪并解码后的文本。</param>
/// <param name="Truncated">是否有字节被省略。</param>
/// <param name="OmittedBytes">省略的字节数（确切或没有）。</param>
public sealed record RetainedText(string Text, bool Truncated, Omitted OmittedBytes);

/// <summary>
/// 按字节有界地保存一段文本流的前缀/后缀（上游 <c>TextRetainer</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么用字节而不是字符。</b> 上限与省略计数都是**字节**：进程与响应体安全
/// 按字节算。跨码点的块也能处理——<see cref="Finish"/> 在每处切口裁掉半个码点，
/// 于是返回的文本在边界处永远不会有替换字符。
/// </para>
/// <para>
/// <b>内存上界是 <c>prefixCap + tailBytes + 一块</c>。</b> 后缀窗口按**整块**滑动，
/// 所以一个比窗口还大的块会被单独裁到窗口大小（否则它会整块留着、把累加器顶爆）。
/// </para>
/// </remarks>
public sealed class TextRetainer
{
    private readonly int _prefixCap;
    private readonly int _suffixCap;
    private readonly List<byte[]> _prefixChunks = [];
    private int _prefixHeld;
    private readonly List<byte[]> _suffixChunks = [];
    private int _suffixHeld;
    private int _total;

    /// <summary>按一档策略构造。</summary>
    /// <param name="strategy">三档之一；字节预算必须是非负整数。</param>
    /// <exception cref="ArgumentOutOfRangeException">预算是负数。</exception>
    /// <exception cref="InvalidOperationException">策略种类不是三档之一。</exception>
    public TextRetainer(TextRetentionStrategy strategy)
    {
        ArgumentNullException.ThrowIfNull(strategy);

        switch (strategy.Kind)
        {
            case TextRetentionStrategyKind.Head:
                TextRetention.AssertBudget(strategy.MaxBytes!.Value, "maxBytes");
                _prefixCap = strategy.MaxBytes.Value;
                _suffixCap = 0;
                break;

            case TextRetentionStrategyKind.Tail:
                TextRetention.AssertBudget(strategy.MaxBytes!.Value, "maxBytes");
                _prefixCap = 0;
                _suffixCap = strategy.MaxBytes.Value;
                break;

            case TextRetentionStrategyKind.HeadTail:
                TextRetention.AssertBudget(strategy.HeadBytes!.Value, "headBytes");
                TextRetention.AssertBudget(strategy.TailBytes!.Value, "tailBytes");
                _prefixCap = strategy.HeadBytes.Value;
                _suffixCap = strategy.TailBytes.Value;
                break;

            default:
                throw new InvalidOperationException(
                    "text retainer strategy kind is not a declared value");
        }
    }

    /// <summary>
    /// 送进一块（<see cref="byte"/>[]，或按 UTF-8 编码的 <see cref="string"/>）。
    /// </summary>
    /// <param name="chunk">流的下一段字节。</param>
    /// <returns>本次推送的判定。</returns>
    /// <remarks>
    /// <b>前缀填满上限就停；后缀滚动只留最后 <c>suffixCap</c> 字节。</b>
    /// <c>Kept</c> 只在「这一块一个字节都没丢」时为真。
    /// </remarks>
    public PushDecision Push(byte[] chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        var before = _total;
        _total += chunk.Length;

        // 前缀：只取到上限为止；这一块剩下的部分「没进前缀」。
        var room = _prefixCap - _prefixHeld;
        var take = Math.Max(0, Math.Min(room, chunk.Length));
        if (take > 0)
        {
            _prefixChunks.Add(chunk[..take]);
            _prefixHeld += take;
        }

        // 后缀：先整块追加，再把「已完全滑出最后 suffixCap 字节」的整块丢掉。
        if (_suffixCap > 0)
        {
            _suffixChunks.Add(chunk);
            _suffixHeld += chunk.Length;

            while (_suffixChunks.Count > 0
                   && _suffixHeld - _suffixChunks[0].Length >= _suffixCap)
            {
                var head = _suffixChunks[0];
                _suffixChunks.RemoveAt(0);
                _suffixHeld -= head.Length;
            }

            // ⚠️ 一个比窗口还大的块会被上面的循环整块留着（丢掉它会让余量不足）。
            // 把它开头的多余字节裁掉，让累加器（以及 Finish 的拼接）受 suffixCap
            // 上界约束，而不是每次都复制整块。Finish 只读最后 ≤ suffixCap 字节，
            // 所以这里裁不掉它会返回的任何内容。
            if (_suffixChunks.Count > 0 && _suffixHeld > _suffixCap)
            {
                var excess = _suffixHeld - _suffixCap;
                _suffixChunks[0] = _suffixChunks[0][excess..];
                _suffixHeld -= excess;
            }
        }

        // 「丢了」= 两侧都留不住的字节。用与 Finish 相同的 omittedAt 计算，
        // 保证 push 与 finish 永不分歧。
        var droppedThisChunk = OmittedAt(_total) > OmittedAt(before);
        return new PushDecision(!droppedThisChunk, OmittedAt(_total) > 0);
    }

    /// <summary>送进一块字符串（按 UTF-8 编码）。</summary>
    /// <param name="chunk">下一段文本。</param>
    /// <returns>本次推送的判定。</returns>
    public PushDecision Push(string chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return Push(Encoding.UTF8.GetBytes(chunk));
    }

    /// <summary>
    /// 收尾：解码保留的前缀与后缀（各自裁到 UTF-8 边界），报告确切省略字节数。
    /// </summary>
    /// <returns>可交给格式化器的快照。</returns>
    /// <remarks>
    /// <para>
    /// <b>没省略时，前缀与后缀是同一段流的相邻切片</b>——此时 head|tail 之分是**人为的**，
    /// 一个码点可能横跨它。所以要**拼起来整体解码**：分别裁剪或分别解码会在没丢内容时
    /// 也破坏跨界的码点。
    /// </para>
    /// <para>
    /// <b>真有省略缺口时，每一侧都是真正的切口</b>：各自裁到边界、分别解码，
    /// 于是码点永远不会被跨缺口重组成。
    /// </para>
    /// <para>
    /// <b>省略数按<em>实际返回</em>的字节算，不按裁剪前的预算算。</b>
    /// 边界裁剪本身也会丢掉半个码点的字节，所以按预算算出来的确切数会**高估**
    /// 保留的文本——而「省略了 N 字节」这句话就是谎话。
    /// </para>
    /// </remarks>
    public RetainedText Finish()
    {
        var prefixLen = Math.Min(_total, _prefixCap);
        var suffixLen = Math.Min(_total - prefixLen, _suffixCap);

        var prefix = Concat(_prefixChunks);
        var suffix = Concat(_suffixChunks);
        suffix = suffix[(_suffixHeld - suffixLen)..];

        var budgetOmitted = OmittedAt(_total);

        byte[] keptPrefixBytes;
        byte[] keptSuffixBytes;
        string text;

        if (budgetOmitted > 0)
        {
            var trimmedPrefix = TextRetention.TrimTrailingPartialUtf8(prefix);
            var trimmedSuffix = TextRetention.TrimLeadingContinuationUtf8(suffix);
            keptPrefixBytes = trimmedPrefix.ToArray();
            keptSuffixBytes = trimmedSuffix.ToArray();
            text = Encoding.UTF8.GetString(keptPrefixBytes) + Encoding.UTF8.GetString(keptSuffixBytes);
        }
        else
        {
            keptPrefixBytes = prefix;
            keptSuffixBytes = suffix;
            text = Encoding.UTF8.GetString([.. prefix, .. suffix]);
        }

        var omitted = _total - keptPrefixBytes.Length - keptSuffixBytes.Length;
        var truncated = omitted > 0;

        return new RetainedText(
            text,
            truncated,
            truncated ? Omitted.Exact(omitted) : Omitted.None);
    }

    /// <summary>看到 <paramref name="total"/> 字节时省略了多少：总数 − 保留前缀 − 保留后缀。</summary>
    /// <param name="total">累计字节数。</param>
    /// <returns>省略字节数（非负）。</returns>
    private int OmittedAt(int total)
    {
        var prefixLen = Math.Min(total, _prefixCap);
        var suffixLen = Math.Min(total - prefixLen, _suffixCap);
        return total - prefixLen - suffixLen;
    }

    private static byte[] Concat(IReadOnlyList<byte[]> chunks)
    {
        var length = 0;
        foreach (var chunk in chunks)
        {
            length += chunk.Length;
        }

        var output = new byte[length];
        var offset = 0;
        foreach (var chunk in chunks)
        {
            chunk.CopyTo(output, offset);
            offset += chunk.Length;
        }

        return output;
    }
}
