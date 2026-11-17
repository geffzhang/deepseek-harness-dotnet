namespace Dsh.Infra;

using System.Globalization;
using System.Text;

/// <summary>
/// 一个 JSON 对象**顶层字段**的惰性扫描视图：既可以由仍在流式到达的文本构建，
/// 也可以由已解析的对象构建。**不读不扫**；视图记住它回答过的每个问题，
/// 并在所有者（owner）为发布而刷新时报告哪些答案变了。
/// 用于模型工具调用参数：一行按它展示的粒度读它关心的字段，在调用的每个阶段都成立。
/// （上游 <c>packages/util/values/src/partial-json.ts</c>，666 行；判据
/// <c>tests/partial-json.spec.ts</c> 10 组 64 条 <c>it</c>。）
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（§456）：</b> §455 建议「先只落 <c>scan</c> ＋ 结构化字段定位」——
/// **那个切法不成立**：<c>sealed views</c> 组 10 条全靠 <c>snapshotOf(view)</c> 一次读
/// **全部读取器**（<c>has</c>／<c>complete</c>／<c>stringLength</c>／<c>textPrefix</c>／
/// <c>stringExceeds</c>／<c>text</c>／<c>value</c>），<c>fragmentation</c> 组还要
/// 「逐字符 vs 分片 vs 整体」三种扫描结果与全量快照相等 ⇒ 只落 <c>scan</c> 不落读取器，
/// 那两组一条判据都写不出来。**这一格只能整体落**，所以本片一次落完整文件。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>PartialArguments</c>／<c>PartialJson</c>／
/// <c>IncrementalJson</c> 零引用；<c>Dsh.Ai/JsonValues</c>／<c>ContainerJson</c>／
/// <c>JsJsonText</c> 都是**完整** JSON 编解码，不是增量扫描。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>结构相等性是契约的一部分。</b> 上游判据用 <c>expect(a).toEqual(b)</c> 比较两个视图
/// （<c>structural equality</c> 组 3 条），并明确说「这些是唯一的可枚举字段，所以同一来源的
/// 两个视图无论各自读到多远都结构相等」。C# 里必须**显式实现 <see cref="Equals(object)"/>**，
/// 且只比较来源三字段（<c>chunks</c>／<c>object</c>／<c>sealed</c>）——不比较扫描进度。
/// </item>
/// <item>
/// <b><c>JsonValue</c> → <see cref="object"/>?。</b> 本仓的 JSON 纯值是
/// <c>object?</c>（<see cref="System.Collections.Generic.Dictionary{TKey,TValue}"/>／
/// <c>List&lt;object?&gt;</c>／<c>string</c>／<c>double</c>／<c>bool</c>／<c>null</c>），
/// 与 <c>Dsh.Ai/JsonValues</c> 一致，不再是上游那个联合类型。
/// </item>
/// <item>
/// <b><c>JSON.parse</c> → <see cref="System.Text.Json"/> 的 <c>JsonDocument</c> 再转
/// <c>object?</c>。</b> 上游直接用 <c>JSON.parse</c> 得到 JS 值；本仓要过一层转换。
/// 注意 <c>JSON.parse</c> 对**字符串字面量**也用它（<c>this.slice(...)</c> 包在引号里），
/// 那一条同样走 <c>JsonDocument</c>。
/// </item>
/// <item>
/// <b><c>WeakSet</c>／<c>#private</c> → <c>private</c> 字段。</b> C# 的 private 是 per-class，
/// 同程序集内的测试无法直接读——这正是想要的（判据只经公开读取器）。
/// </item>
/// <item>
/// <b><c>vi.spyOn(String.prototype,'indexOf')</c> 那类判据</b>（<c>reads sealing without
/// scanning</c>／<c>scans nothing until a reader asks</c>／<c>leaves matching unread
/// containers unparsed</c>）在本仓要用**可数计数**改钉：视图暴露内部计数器
/// （<see cref="ScanSteps"/>／<see cref="ParseCount"/>，<c>internal</c>），判据断言它们为 0。
/// 这比 spy 更直接，且不依赖运行时全局钩子。
/// </item>
/// </list>
/// </remarks>
public sealed class PartialArguments
{
    /// <summary>没有参数可用的调用的视图（上游 <c>EMPTY</c>）。</summary>
    public static readonly PartialArguments Empty = FromObject(null);

    // ── 来源（这三个是「唯一可枚举字段」，结构相等性只比较它们）─────────────
    private List<string> _chunks = [];
    private IReadOnlyDictionary<string, object?>? _object;
    private bool _sealed;

    // ── 扫描进度、已定位字段、记住的读取（都是来源之上的缓存）─────────────
    private List<int> _ends = [];
    private int _size;
    private int _consumed;
    private Mode _mode = Mode.Root;
    private bool _escape;
    private int _keyStart;
    private bool _keyEscaped;
    private string _key = string.Empty;
    private Entry? _current;
    private List<char> _nestedEnds = [];
    private bool _nestedInString;
    private int? _invalidAt;
    private bool _invalidValue;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private readonly Dictionary<string, Read> _reads = new(StringComparer.Ordinal);

    /// <summary>
    /// 已推进的扫描字符数（上游判据用 <c>spyOn(String.prototype,'indexOf')</c> 断言「没扫」，
    /// 本仓直接把这个观察面做成可读计数——等价后果，且不依赖运行时全局钩子）。
    /// </summary>
    public int ScanSteps => _consumed;

    /// <summary>
    /// 已执行的 JSON 解析次数（上游判据用 <c>spyOn(JSON,'parse')</c> 断言调用次数，本仓同义）。
    /// </summary>
    public int ParseCount { get; private set; }


    /// <summary>
    /// 建一个空的流式视图（上游 <c>new PartialArguments()</c>）；之后用 <see cref="Append"/> 喂文本。
    /// </summary>
    public PartialArguments()
    {
    }

    /// <summary>这个视图是否已拒绝后续追加（上游 <c>isSealed</c>）。</summary>
    /// <remarks><b>不扫描文本、不登记读取</b>——这是判据 <c>reads sealing without scanning</c> 钉的。</remarks>
    public bool IsSealed => _sealed;

    /// <summary>索引或内容读取是否发现了非法 JSON；**未读的值内容不校验**（上游 <c>invalid</c>）。</summary>
    public bool Invalid
    {
        get
        {
            Scan();
            return _mode == Mode.Invalid || _invalidValue;
        }
    }

    /// <summary>
    /// 把一个已完成的参数文本做成视图（上游 <c>fromText</c>）。
    /// </summary>
    /// <param name="text">完整的参数 JSON 文本。</param>
    /// <returns>一个已封存的视图。</returns>
    public static PartialArguments FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var view = new PartialArguments();
        view.Append(text);
        view._sealed = true;
        return view;
    }

    /// <summary>
    /// 把一个已解析的参数负载做成视图（上游 <c>fromObject</c>）。
    /// </summary>
    /// <param name="value">已解析的参数值。</param>
    /// <returns>一个已封存的视图；非对象负载没有字段。</returns>
    public static PartialArguments FromObject(object? value)
    {
        var view = new PartialArguments();
        view._object = value is IReadOnlyDictionary<string, object?> map
            ? map
            : value is Dictionary<string, object?> dictionary
                ? dictionary
                : new Dictionary<string, object?>(StringComparer.Ordinal);
        view._sealed = true;
        return view;
    }

    /// <summary>
    /// 保留流式到达的参数文本，**不扫描也不比对已观察的答案**（上游 <c>append</c>）。
    /// </summary>
    /// <param name="fragment">此前追加过的所有片段之后的文本。</param>
    /// <exception cref="InvalidOperationException">视图已封存。</exception>
    public void Append(string fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);

        if (_sealed)
        {
            throw new InvalidOperationException("PartialArguments: cannot append to a sealed view");
        }

        if (fragment.Length == 0)
        {
            return;
        }

        _chunks.Add(fragment);
        _size += fragment.Length;
        _ends.Add(_size);
    }

    /// <summary>
    /// 把流式前缀与权威完整文本对齐，**不拼接片段**（上游 <c>settle</c>）。
    /// </summary>
    /// <param name="text">最终参数文本，用来替换缺失或冲突的增量。</param>
    /// <returns>每个字符都相符时是本视图（已封存、缓存保留）；否则是一个新的已封存视图。</returns>
    /// <remarks>
    /// <b>「相符」的判据是逐片段前缀匹配</b>：任一 <c>chunks[i]</c> 在它该在的偏移处不是
    /// <paramref name="text"/> 的前缀，就整建新视图。这保证了 <c>settle</c> 之后
    /// 「文本等于权威文本」而**不需要真的把片段拼起来**（上游判据用
    /// <c>spyOn(Array.prototype,'join')</c> 断言 0 次调用）。
    /// </remarks>
    public PartialArguments Settle(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (_object is not null || text.Length != _size)
        {
            return FromText(text);
        }

        var offset = 0;
        foreach (var chunk in _chunks)
        {
            if (string.CompareOrdinal(text, offset, chunk, 0, chunk.Length) != 0)
            {
                return FromText(text);
            }

            offset += chunk.Length;
        }

        _chunks = text.Length == 0 ? [] : [text];
        _ends = text.Length == 0 ? [] : [text.Length];
        _sealed = true;
        return this;
    }

    /// <summary>
    /// 比对已观察的答案并推进它们的发布基线；未读的视图保持未扫描（上游 <c>refresh</c>）。
    /// </summary>
    /// <returns>自首次读取或上一次刷新之后是否有任一已观察答案变化。</returns>
    public bool Refresh()
    {
        if (_reads.Count == 0)
        {
            return false;
        }

        Scan();

        var changed = false;
        var completions = false;
        foreach (var read in _reads.Values)
        {
            if (read.Completion)
            {
                completions = true;
                continue;
            }

            changed = RefreshRead(read) || changed;
        }

        // 内容读取可能发现错误，而错误会改变某字段的完整性答案。
        if (completions)
        {
            foreach (var read in _reads.Values)
            {
                if (read.Completion)
                {
                    changed = RefreshRead(read) || changed;
                }
            }
        }

        if (_sealed)
        {
            _reads.Clear();
        }

        return changed;
    }

    /// <summary>检查是否不会再有字段到达（上游 <c>closed</c>）。</summary>
    /// <returns>外层对象已闭合、索引失败，或视图已封存；未读的值不校验。</returns>
    public bool Closed() => Remember("closed", string.Empty, ClosedNow);

    /// <summary>按首次出现顺序列出已发现的字段（上游 <c>keys</c>）。</summary>
    /// <returns>到目前为止见过的顶层键。</returns>
    public IReadOnlyList<string> Keys() =>
        Remember("keys", string.Empty, KeysNow, keys => keys.Count);

    /// <summary>检查一个顶层字段是否已出现（上游 <c>has</c>）。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>字段是否已出现（一个字符串开了引号，或另一个值开始了）。</returns>
    public bool Has(string key) => Remember("has", key, () => HasNow(key));

    /// <summary>检查一个字段的闭合分隔符是否已到，**不校验它的内容**（上游 <c>complete</c>）。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>分隔符已到，且没有内容读取器为这个值报过错。</returns>
    public bool Complete(string key) => Remember("complete", key, () => CompleteNow(key));

    /// <summary>不物化文本地读字符串长度（上游 <c>stringLength</c>）。</summary>
    /// <param name="key">参数名。</param>
    /// <param name="step">流式字符串的变化粒度（默认 1，即每个字符都算）。</param>
    /// <param name="offset">计入展示总数的已完成字符数，只影响变化检测。</param>
    /// <returns>该字段到目前的已解码 UTF-16 长度；缺席或不是字符串时是 <see langword="null"/>。</returns>
    public int? StringLength(string key, int? step = null, int? offset = null)
    {
        var effectiveStep = Math.Max(1, step ?? 1);
        var effectiveOffset = offset ?? 0;
        return Remember(
            $"length:{effectiveStep}:{effectiveOffset}",
            key,
            () => LengthNow(key, int.MaxValue),
            length => length is null
                ? (object?)null
                : (int)Math.Ceiling((double)(length.Value + effectiveOffset) / effectiveStep));
    }

    /// <summary>不物化字符串地检查它是否超过一个已解码 UTF-16 长度上限（上游 <c>stringExceeds</c>）。</summary>
    /// <param name="key">参数名。</param>
    /// <param name="maxLength">已解码 UTF-16 上限，向下取整且至少为零。</param>
    /// <returns>字符串是否长于上限；缺席或不是字符串时为 <see langword="false"/>。</returns>
    public bool StringExceeds(string key, int maxLength)
    {
        var limit = Math.Max(0, maxLength);
        return Remember(
            $"exceeds:{limit}",
            key,
            () => (LengthNow(key, limit + 1) ?? 0) > limit);
    }

    /// <summary>读已解码的字符串，包含流式前缀（上游 <c>text</c>）。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>该字段到目前的已解码文本；缺席或不是字符串时是 <see langword="null"/>。</returns>
    public string? Text(string key) => Remember("text", key, () => TextNow(key));

    /// <summary>读一个字符串最前面的至多 N 个已解码 UTF-16 单元（上游 <c>textPrefix</c>）。</summary>
    /// <param name="key">参数名。</param>
    /// <param name="maxLength">已解码 UTF-16 上限，向下取整且至少为一。</param>
    /// <returns>有界前缀；缺席或不是字符串时是 <see langword="null"/>。</returns>
    public string? TextPrefix(string key, int maxLength)
    {
        var limit = Math.Max(1, maxLength);
        return Remember($"prefix:{limit}", key, () => TextPrefixNow(key, limit));
    }

    /// <summary>读一个已完成的非字符串参数（上游 <c>value</c>）。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>该值闭合后解析出的结果；仍在打开、缺席或是字符串时是 <see langword="null"/>。</returns>
    public object? Value(string key) => Remember("value", key, () => ValueNow(key));

    // ── 相等性：只比较来源三字段（structural equality 组 3 条）─────────────

    /// <inheritdoc/>
    /// <remarks>
    /// <b>只比较来源三字段，不比较扫描进度与读取缓存。</b> 上游原文：
    /// 「These are the only enumerable fields, so two views over the same source compare equal
    /// structurally however far each has been read.」C# 没有 JS 那种「按可枚举字段自动
    /// 深比较」的 <c>toEqual</c>，所以这里必须把那条契约写成显式比较。
    /// </remarks>
    public override bool Equals(object? obj) =>
        obj is PartialArguments other
        && _sealed == other._sealed
        && ObjectSourceEquals(_object, other._object)
        && _chunks.SequenceEqual(other._chunks, StringComparer.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_sealed);
        foreach (var chunk in _chunks)
        {
            hash.Add(chunk, StringComparer.Ordinal);
        }

        hash.Add(_object is null ? 0 : _object.Count);
        return hash.ToHashCode();
    }

    private static bool ObjectSourceEquals(
        IReadOnlyDictionary<string, object?>? left,
        IReadOnlyDictionary<string, object?>? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other) || !DeepEquals(value, other))
            {
                return false;
            }
        }

        return true;
    }

    private static bool DeepEquals(object? left, object? right)
    {
        if (left is IReadOnlyDictionary<string, object?> leftMap)
        {
            return right is IReadOnlyDictionary<string, object?> rightMap && ObjectSourceEquals(leftMap, rightMap);
        }

        if (left is IEnumerable<object?> leftList)
        {
            return right is IEnumerable<object?> rightList
                && leftList.SequenceEqual(rightList, DeepEqualsComparer.Instance);
        }

        return Equals(left, right);
    }

    private sealed class DeepEqualsComparer : IEqualityComparer<object?>
    {
        public static readonly DeepEqualsComparer Instance = new();

        bool IEqualityComparer<object?>.Equals(object? x, object? y) => DeepEquals(x, y);

        int IEqualityComparer<object?>.GetHashCode(object? obj) => obj?.GetHashCode() ?? 0;
    }

    // ── 读取器的「记住答案」层 ──────────────────────────────────────────────

    private T Remember<T>(string kind, string key, Func<T> read, Func<T, object?>? comparison = null)
    {
        Scan();
        var result = read();

        if (!_sealed)
        {
            var id = $"{kind}/{key}";
            if (!_reads.ContainsKey(id))
            {
                _reads[id] = new Read(
                    kind == "complete",
                    comparison is null ? () => read() : () => comparison(read()),
                    comparison is null ? result : comparison(result));
            }
        }

        return result;
    }

    private bool RefreshRead(Read read)
    {
        var now = read.Answer();
        if (Equals(now, read.Last))
        {
            return false;
        }

        read.Last = now;
        return true;
    }

    private bool ClosedNow() => _sealed || _mode is Mode.Closed or Mode.Invalid;

    private IReadOnlyList<string> KeysNow() =>
        _object is null ? _order : [.. _object.Keys];

    private bool HasNow(string key) =>
        _object is null ? _entries.ContainsKey(key) : _object.ContainsKey(key);

    private bool CompleteNow(string key)
    {
        if (_object is not null)
        {
            return _object.ContainsKey(key);
        }

        return _entries.TryGetValue(key, out var entry)
            && entry.End >= 0
            && (entry.Kind == EntryKind.String ? entry.InvalidAt is null : !entry.Invalid);
    }

    private int? LengthNow(string key, int limit)
    {
        if (_object is not null)
        {
            return _object.TryGetValue(key, out var field) && field is string text ? text.Length : null;
        }

        if (!_entries.TryGetValue(key, out var entry) || entry.Kind != EntryKind.String)
        {
            return null;
        }

        if (entry.Text is not null && entry.Text.At == entry.End)
        {
            return entry.Text.Length;
        }

        var read = entry.Length ??= new StringRead(entry.Start);
        ReadString(entry, read, limit, false);
        return read.Length;
    }

    private string? TextNow(string key)
    {
        if (_object is not null)
        {
            return _object.TryGetValue(key, out var field) && field is string text ? text : null;
        }

        if (!_entries.TryGetValue(key, out var entry) || entry.Kind != EntryKind.String)
        {
            return null;
        }

        if (entry.Text is null && entry.End >= 0 && entry.NeedsDecoding && entry.InvalidAt is null)
        {
            var text = TryParseStringLiteral(Slice(entry.Start, entry.End));
            if (text is not null)
            {
                entry.Text = new StringRead(entry.End) { Length = text.Length, Text = text };
            }
        }

        var read = entry.Text ??= new StringRead(entry.Start);
        ReadString(entry, read, int.MaxValue, true);
        return read.Text;
    }

    private string? TextPrefixNow(string key, int maxLength)
    {
        if (_object is not null)
        {
            return _object.TryGetValue(key, out var field) && field is string text
                ? text[..Math.Min(text.Length, maxLength)]
                : null;
        }

        if (!_entries.TryGetValue(key, out var entry) || entry.Kind != EntryKind.String)
        {
            return null;
        }

        entry.Prefixes ??= [];
        if (!entry.Prefixes.TryGetValue(maxLength, out var read))
        {
            read = new StringRead(entry.Start);
            entry.Prefixes[maxLength] = read;
        }

        ReadString(entry, read, maxLength, true);
        return read.Text;
    }

    private object? ValueNow(string key)
    {
        if (_object is not null)
        {
            return _object.TryGetValue(key, out var field) && field is not string ? field : null;
        }

        if (!_entries.TryGetValue(key, out var entry)
            || entry.Kind != EntryKind.Value
            || entry.End < 0
            || entry.Invalid)
        {
            return null;
        }

        if (!entry.ParsedDone)
        {
            if (TryParseJson(Slice(entry.Start, entry.End), out var parsed))
            {
                entry.Parsed = parsed;
                entry.ParsedDone = true;
            }
            else
            {
                // 未读的值只保留范围；被请求的畸形值没有解析结果。
                entry.Invalid = true;
                _invalidValue = true;
                return null;
            }
        }

        return entry.Parsed;
    }

    // ── 分块定位与切片（只在被请求时物化那一段，绝不拼接累计来源）───────────

    private int ChunkAt(int at)
    {
        var low = 0;
        var high = _ends.Count;
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (_ends[mid] <= at)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    private string Slice(int start, int end)
    {
        if (start >= end)
        {
            return string.Empty;
        }

        var first = ChunkAt(start);
        var last = ChunkAt(end - 1);
        var baseOffset = first == 0 ? 0 : _ends[first - 1];

        if (first == last)
        {
            return _chunks[first].Substring(start - baseOffset, end - start);
        }

        var builder = new StringBuilder();
        builder.Append(_chunks[first], start - baseOffset, _chunks[first].Length - (start - baseOffset));
        for (var index = first + 1; index < last; index += 1)
        {
            builder.Append(_chunks[index]);
        }

        builder.Append(_chunks[last], 0, end - _ends[last - 1]);
        return builder.ToString();
    }

    // ── 字符串内容读取（惰性、可续）─────────────────────────────────────────

    private void ReadString(Entry entry, StringRead read, int limit, bool materialize)
    {
        var end = Math.Min(
            Math.Min(entry.End < 0 ? _consumed : entry.End, entry.InvalidAt ?? int.MaxValue),
            _invalidAt ?? int.MaxValue);

        if (!entry.NeedsDecoding)
        {
            var length = Math.Min(end - read.At, limit - read.Length);
            if (length <= 0)
            {
                return;
            }

            if (materialize)
            {
                read.Text += Slice(read.At, read.At + length);
            }

            read.At += length;
            read.Length += length;
            return;
        }

        var chunkIndex = ChunkAt(read.At);
        while (read.At < end && read.Length < limit)
        {
            // baseOffset 必须每轮重算（上游在 while 内部算 base）：
            // 解码一个转义后 read.At 可能已经跨进下一块，沿用上一轮的 base
            // 会让块内偏移算错，于是后续 remaining 从错位处开始、漏掉紧随的转义。
            // 判据「两个相邻换行转义在 step=4 时少解一个」正是这条。
            // 每轮都按 read.At 重新定位块（转义解码可能一次跨过整块边界）。
            chunkIndex = ChunkAt(read.At);
            var baseOffset = chunkIndex == 0 ? 0 : _ends[chunkIndex - 1];
            var chunk = _chunks[chunkIndex];
            var remaining = chunk.Substring(
                read.At - baseOffset,
                Math.Min(chunk.Length, end - baseOffset) - (read.At - baseOffset));

            var boundary = IndexOfContentEscape(remaining);
            var length = Math.Min(boundary < 0 ? remaining.Length : boundary, limit - read.Length);
            if (length > 0)
            {
                if (materialize)
                {
                    read.Text += remaining[..Math.Min(length, remaining.Length)];
                }

                read.At += length;
                read.Length += length;
                if (read.At == baseOffset + chunk.Length)
                {
                    chunkIndex += 1;
                }

                continue;
            }

            var type = remaining.Length > 1
                ? remaining[1]
                : read.At + 1 < end && chunkIndex + 1 < _chunks.Count
                    ? _chunks[chunkIndex + 1][0]
                    : '\0';

            string? decoded = null;
            var width = 2;
            // ⚠️ 判据是 `type == '\0'`（上游 `type === undefined`），**不是** remaining.Length == 1：
            // 反斜杠在块尾时 remaining 只有 1 个字符，但 type 已从下一块取到——那一档能解，不该 return。
            if (remaining[0] == '\\' && type == '\0' && entry.End < 0)
            {
                return;
            }

            if (remaining[0] == '\\' && type == 'u')
            {
                var hex = Slice(read.At + 2, Math.Min(end, read.At + 6));
                var valid = true;
                foreach (var character in hex)
                {
                    if (!IsHex(character))
                    {
                        valid = false;
                    }
                }

                if (valid)
                {
                    if (hex.Length < 4 && entry.End < 0)
                    {
                        return;
                    }

                    if (hex.Length == 4)
                    {
                        decoded = ((char)int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();
                    }
                }

                width = 6;
            }
            else if (remaining[0] == '\\' && type != '\0')
            {
                // ⚠️ 判据是「type 有值」，**不是** remaining.Length > 1（上游：
                // `else if (remaining[0] === '\\' && type !== undefined)`）。
                // 反斜杠正好是块内最后一个字符时 remaining.Length == 1，
                // 但 type 已经从下一块取到了被转义的字符——这一档必须走这里，
                // 否则会落到下面 `decoded is null` 的 invalid 分支。
                decoded = SimpleEscapes.TryGetValue(type, out var mapped) ? mapped : null;
            }

            if (decoded is null)
            {
                entry.InvalidAt = read.At;
                _invalidValue = true;
                return;
            }

            if (materialize)
            {
                read.Text += decoded;
            }

            read.Length += 1;
            read.At += width;
            while (chunkIndex < _chunks.Count && read.At >= _ends[chunkIndex])
            {
                chunkIndex += 1;
            }
        }
    }

    // ── 边界扫描（只定位字段范围，不解码也不解析内容）─────────────────────

    private void Scan()
    {
        if (_object is not null || _consumed == _size)
        {
            return;
        }

        // 逐块推进。`_consumed` 是唯一的进度权威：块内偏移永远由它现算，
        // 因此「扫过一串字符串内部」与「只走一个字符」两类前进都不会让两者脱钩。
        while (_consumed < _size && _invalidAt is null && _mode != Mode.Invalid)
        {
            var chunkIndex = ChunkAt(_consumed);
            var pending = _chunks[chunkIndex];
            var baseOffset = chunkIndex == 0 ? 0 : _ends[chunkIndex - 1];
            var index = _consumed - baseOffset;

            if (_mode == Mode.String || (_mode == Mode.Nested && _nestedInString))
            {
                var boundary = StringBoundary(pending, index);
                if (boundary >= pending.Length)
                {
                    // 整块都在字符串内部：进度推到块尾，等下一块。
                    _consumed += pending.Length - index;
                    continue;
                }

                // 停在收尾引号上：把它交给 Step 处理（不推进，下面统一 +1）。
                _consumed += boundary - index;
                index = boundary;
            }

            Step(pending[index], _consumed);
            _consumed += 1;
        }
    }

    private int StringBoundary(string fragment, int start)
    {
        var at = start;
        while (true)
        {
            var quote = fragment.IndexOf('"', at);
            var end = quote < 0 ? fragment.Length : quote;
            if (_mode == Mode.String && _current is { } entry && !entry.NeedsDecoding)
            {
                if (HasContentEscape(fragment, at, end))
                {
                    entry.NeedsDecoding = true;
                }
            }

            var slashStart = end;
            while (slashStart > at && fragment[slashStart - 1] == '\\')
            {
                slashStart -= 1;
            }

            var escaped = ((end - slashStart) % 2 == 1) != (slashStart == at && _escape);
            _escape = quote < 0 && escaped;
            if (quote < 0 || !escaped)
            {
                return end;
            }

            at = quote + 1;
        }
    }

    private void Step(char c, int at)
    {
        switch (_mode)
        {
            case Mode.Root:
                if (IsWhitespace(c))
                {
                    return;
                }

                if (c == '{')
                {
                    _mode = Mode.KeyOrEnd;
                    return;
                }

                Fail();
                return;

            case Mode.KeyOrEnd:
                if (IsWhitespace(c))
                {
                    return;
                }

                if (c == '}')
                {
                    _mode = Mode.Closed;
                    return;
                }

                if (c == '"')
                {
                    BeginKey(at);
                    return;
                }

                Fail();
                return;

            case Mode.KeyOnly:
                if (IsWhitespace(c))
                {
                    return;
                }

                if (c == '"')
                {
                    BeginKey(at);
                    return;
                }

                Fail();
                return;

            case Mode.Key:
                StepKey(c, at);
                return;

            case Mode.Colon:
                if (IsWhitespace(c))
                {
                    return;
                }

                if (c == ':')
                {
                    _mode = Mode.Value;
                    return;
                }

                Fail();
                return;

            case Mode.Value:
                BeginValue(c, at);
                return;

            case Mode.String:
                if (_current is { } stringEntry)
                {
                    stringEntry.End = at;
                }

                _current = null;
                _mode = Mode.CommaOrEnd;
                return;

            case Mode.Scalar:
                StepScalar(c, at);
                return;

            case Mode.Nested:
                StepNested(c, at);
                return;

            case Mode.CommaOrEnd:
                if (IsWhitespace(c))
                {
                    return;
                }

                if (c == ',')
                {
                    _mode = Mode.KeyOnly;
                    return;
                }

                if (c == '}')
                {
                    _mode = Mode.Closed;
                    return;
                }

                Fail();
                return;

            case Mode.Closed:
                if (IsWhitespace(c))
                {
                    return;
                }

                Fail();
                return;

            case Mode.Invalid:
                return;

            default:
                throw new InvalidOperationException($"unknown scanner mode {_mode}");
        }
    }

    private void Fail()
    {
        _invalidAt = _consumed;
        _mode = Mode.Invalid;
        _current = null;
    }

    private void BeginKey(int at)
    {
        _mode = Mode.Key;
        _keyStart = at + 1;
        _keyEscaped = false;
        _escape = false;
    }

    private void StepKey(char c, int at)
    {
        if (c < ' ')
        {
            Fail();
            return;
        }

        if (_escape)
        {
            _escape = false;
            return;
        }

        if (c == '\\')
        {
            _escape = true;
            _keyEscaped = true;
            return;
        }

        if (c != '"')
        {
            return;
        }

        var raw = Slice(_keyStart, at);
        if (_keyEscaped)
        {
            var decoded = TryParseStringLiteral(raw);
            if (decoded is null)
            {
                // 非法键转义让后续字段无法识别。
                Fail();
                return;
            }

            _key = decoded;
        }
        else
        {
            _key = raw;
        }

        _mode = Mode.Colon;
    }

    private void Open(Entry entry)
    {
        if (!_entries.ContainsKey(_key))
        {
            _order.Add(_key);
        }

        _entries[_key] = entry;
        _current = entry;
    }

    private void BeginValue(char c, int at)
    {
        if (IsWhitespace(c))
        {
            return;
        }

        if (c == '"')
        {
            Open(new Entry(EntryKind.String, at + 1));
            _escape = false;
            _mode = Mode.String;
            return;
        }

        if (c is '}' or ',' or ':' or ']')
        {
            Fail();
            return;
        }

        Open(new Entry(EntryKind.Value, at));
        if (c is '{' or '[')
        {
            _mode = Mode.Nested;
            _nestedEnds = [c == '{' ? '}' : ']'];
            _nestedInString = false;
            _escape = false;
            return;
        }

        _mode = Mode.Scalar;
    }

    private void StepScalar(char c, int at)
    {
        if (c != ',' && c != '}' && !IsWhitespace(c))
        {
            return;
        }

        CloseValue(at);
        _mode = c == ',' ? Mode.KeyOnly : c == '}' ? Mode.Closed : Mode.CommaOrEnd;
    }

    private void StepNested(char c, int at)
    {
        if (_nestedInString)
        {
            _nestedInString = false;
            return;
        }

        if (c == '"')
        {
            _nestedInString = true;
            return;
        }

        if (c is '{' or '[')
        {
            _nestedEnds.Add(c == '{' ? '}' : ']');
            return;
        }

        if (c is '}' or ']')
        {
            if (_nestedEnds[^1] != c)
            {
                Fail();
                return;
            }

            _nestedEnds.RemoveAt(_nestedEnds.Count - 1);
            if (_nestedEnds.Count == 0)
            {
                CloseValue(at + 1);
                _mode = Mode.CommaOrEnd;
            }
        }
    }

    private void CloseValue(int end)
    {
        if (_current is { } entry)
        {
            entry.End = end;
        }

        _current = null;
    }

    // ── 小工具 ──────────────────────────────────────────────────────────────

    private static readonly Dictionary<char, string> SimpleEscapes = new()
    {
        ['"'] = "\"",
        ['\\'] = "\\",
        ['/'] = "/",
        ['b'] = "\b",
        ['f'] = "\f",
        ['n'] = "\n",
        ['r'] = "\r",
        ['t'] = "\t",
    };

    private static bool IsWhitespace(char c) => c is ' ' or '\n' or '\r' or '\t';

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);

    private static bool HasContentEscape(string fragment, int at, int end)
    {
        for (var index = at; index < end; index += 1)
        {
            var c = fragment[index];
            if (c == '\\' || c < 0x20)
            {
                return true;
            }
        }

        return false;
    }

    private static int IndexOfContentEscape(string value)
    {
        for (var index = 0; index < value.Length; index += 1)
        {
            var c = value[index];
            if (c == '\\' || c < 0x20)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>解析一个 JSON 字符串字面量的**内容**（不连引号），非法时返回 <see langword="null"/>。</summary>
    private string? TryParseStringLiteral(string raw)
    {
        ParseCount += 1;
        try
        {
            var parsed = System.Text.Json.JsonDocument.Parse("\"" + raw + "\"");
            return parsed.RootElement.GetString();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 解析一段 JSON 文本成 <c>object?</c>。
    /// </summary>
    /// <param name="text">要解析的文本。</param>
    /// <param name="value">解析结果；失败时是 <see langword="null"/>。</param>
    /// <returns>解析成功为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 必须区分「解析成 <c>null</c>」与「解析失败」。</b>
    /// 上游用 <c>try/catch (JSON.parse(...))</c>——一个 <c>null</c> 值是**成功**的解析结果。
    /// 本仓若用「返回 <c>null</c> 表示失败」，<c>{"m":null}</c> 里的 <c>m</c> 会被当成畸形值，
    /// 判据 <c>fromText answers exactly like fromObject</c> 就是被这一档抓住的。
    /// </remarks>
    private bool TryParseJson(string text, out object? value)
    {
        ParseCount += 1;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(text);
            value = ConvertElement(document.RootElement);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            value = null;
            return false;
        }
    }

    private static object? ConvertElement(System.Text.Json.JsonElement element)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                var map = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    map[property.Name] = ConvertElement(property.Value);
                }

                return map;

            case System.Text.Json.JsonValueKind.Array:
                var list = new List<object?>();
                foreach (var item in element.EnumerateArray())
                {
                    list.Add(ConvertElement(item));
                }

                return list;

            case System.Text.Json.JsonValueKind.String:
                return element.GetString();

            case System.Text.Json.JsonValueKind.Number:
                return element.GetDouble();

            case System.Text.Json.JsonValueKind.True:
                return true;

            case System.Text.Json.JsonValueKind.False:
                return false;

            default:
                return null;
        }
    }

    // ── 内部类型 ────────────────────────────────────────────────────────────

    private enum Mode
    {
        Root,
        KeyOrEnd,
        KeyOnly,
        Key,
        Colon,
        Value,
        String,
        Scalar,
        Nested,
        CommaOrEnd,
        Closed,
        Invalid,
    }

    private enum EntryKind
    {
        String,
        Value,
    }

    private sealed class StringRead(int at)
    {
        public int At { get; set; } = at;

        public int Length { get; set; }

        public string Text { get; set; } = string.Empty;
    }

    private sealed class Read(bool completion, Func<object?> answer, object? last)
    {
        public bool Completion { get; } = completion;

        public Func<object?> Answer { get; } = answer;

        public object? Last { get; set; } = last;
    }

    private sealed class Entry(EntryKind kind, int start)
    {
        public EntryKind Kind { get; } = kind;

        public int Start { get; } = start;

        public int End { get; set; } = -1;

        public bool NeedsDecoding { get; set; }

        public int? InvalidAt { get; set; }

        public StringRead? Length { get; set; }

        public StringRead? Text { get; set; }

        public Dictionary<int, StringRead>? Prefixes { get; set; }

        public object? Parsed { get; set; }

        /// <summary>是否已经解析过（用来区分「没解析」与「解析成 null」）。</summary>
        public bool ParsedDone { get; set; }

        public bool Invalid { get; set; }
    }
}
