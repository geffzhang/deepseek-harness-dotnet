namespace Dsh.Session.Json;

using System.Collections;
using System.Globalization;
using Dsh.Session.Format;

/// <summary>读一侧的取值助手：把格式层的值模型拆成 CLR 值，并把"读不懂"变成带位置的拒绝。</summary>
/// <remarks>
/// <para>
/// <b>与 <see cref="ClrJson"/> 是互逆的一对，但判据不对称。</b> 写一侧的判据是
/// <c>walkJsonValue</c>（非有限浮点、<c>-0</c>、超安全整数一律拒），读一侧的判据要宽松一些：
/// 文本里本来就不可能出现 <c>NaN</c> 或 <c>-0</c>（<see cref="SessionJsonNumber.Of(double)"/>
/// 在解析时就拒了），所以这一层只需要"是不是整数""够不够小"。
/// </para>
/// <para>
/// <b>不透明载荷读成排好序的普通 CLR 树。</b> <c>meta</c>/<c>replayState</c>/<c>parameters</c>
/// 这些字段的核心不解释形状，但**写回去必须逐字节相同**——所以对象用
/// <see cref="JsonObjectMap"/> 而不是 <see cref="Dictionary{TKey,TValue}"/>：
/// 后者在"删过键"之后枚举顺序就不保证是插入顺序，而这类载荷的键顺序恰恰只能靠插入顺序保住。
/// </para>
/// </remarks>
internal static class SessionJsonRead
{
    /// <summary>JS 的安全整数上界 <c>2^53 - 1</c>。</summary>
    internal const long MaxSafeInteger = 9_007_199_254_740_991;

    /// <summary>该键是否**出现**（出现且值为 <c>null</c> 也算出现）。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <returns>键是否存在。</returns>
    /// <remarks>
    /// <b>"出现"与"有值"是两件事，这一层必须分得开。</b> 上游用 <c>Object.hasOwn</c> 判前者、
    /// <c>!== undefined</c> 判后者；C# 里一个 <see cref="SessionJsonObject.Get"/> 同时丢了这两条信息，
    /// 所以判"键在不在"要用 <see cref="SessionJsonObject.ContainsKey"/>。
    /// </remarks>
    internal static bool Present(SessionJsonObject source, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.ContainsKey(key);
    }

    /// <summary>读一个必须存在的成员。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>成员值。</returns>
    /// <exception cref="SessionFormatException">键不存在。</exception>
    internal static SessionJsonValue Required(SessionJsonObject source, string key, string label)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Require(key, label);
    }

    /// <summary>读一个可选成员。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <returns>成员值；键不存在时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>返回 <see langword="null"/> 只表示"键不存在"</b>——值本身是 JSON <c>null</c> 时
    /// 拿到的是 <see cref="SessionJsonNull"/>，不是 <see langword="null"/>。
    /// 上游靠这个区别区分"没写"与"写了 null"；本仓把它保留到调用方去决定。
    /// </remarks>
    internal static SessionJsonValue? Optional(SessionJsonObject source, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Get(key);
    }

    /// <summary>"存在即真"的字段：只有键在且值为 <see langword="true"/> 才算真。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <returns>是否物化。</returns>
    /// <remarks>
    /// <para>
    /// <b>一条规则管六处。</b> <c>ignorable</c>、<c>offloaded</c>、<c>deferLoading</c>、
    /// <c>interrupted</c>、<c>startsSeries</c>、<c>inherited</c> 与
    /// <c>adapterDefaults.{reasoningEffort,maxTokens}</c> 在上游的类型里都是字面量
    /// <c>true</c>（<c>T?: true</c>），也就是"<c>false</c>"这个值在类型系统里根本不存在。
    /// </para>
    /// <para>
    /// <b>所以读到 <c>false</c> 的正确解释是"没写"，不是"明确写了假"。</b> 证据在
    /// <c>canonicalHeader</c>：它保留 <c>adapterDefaults</c> 的条件是"某一项为 <c>true</c>"，
    /// 于是 <c>{reasoningEffort:false, maxTokens:true}</c> 会被规范化成
    /// <c>{maxTokens:true}</c>——<c>false</c> 与缺席在那条规则下等价。
    /// 用一条统一规则收掉七处，比在七处各判一次"布尔"更不容易漂。
    /// </para>
    /// </remarks>
    internal static bool Materialized(SessionJsonObject source, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Get(key) is SessionJsonBoolean { Value: true };
    }

    /// <summary>把值读成对象。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>对象。</returns>
    /// <exception cref="SessionFormatException">不是对象。</exception>
    internal static SessionJsonObject Object(SessionJsonValue? value, string label) =>
        value as SessionJsonObject
        ?? throw new SessionFormatException($"{label} must be an object");

    /// <summary>把值读成数组。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>元素序列。</returns>
    /// <exception cref="SessionFormatException">不是数组。</exception>
    internal static IReadOnlyList<SessionJsonValue> Array(SessionJsonValue? value, string label) =>
        value is SessionJsonArray array
            ? array.Items
            : throw new SessionFormatException($"{label} must be an array");

    /// <summary>把值读成字符串。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>字符串。</returns>
    /// <exception cref="SessionFormatException">不是字符串。</exception>
    internal static string Text(SessionJsonValue? value, string label) =>
        value is SessionJsonString text
            ? text.Value
            : throw new SessionFormatException($"{label} must be a string");

    /// <summary>把值读成布尔。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>布尔值。</returns>
    /// <exception cref="SessionFormatException">不是布尔。</exception>
    internal static bool Flag(SessionJsonValue? value, string label) =>
        value is SessionJsonBoolean flag
            ? flag.Value
            : throw new SessionFormatException($"{label} must be a boolean");

    /// <summary>把值读成安全整数。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>整数值。</returns>
    /// <exception cref="SessionFormatException">不是安全整数。</exception>
    internal static long Integer(SessionJsonValue? value, string label)
    {
        if (value is not SessionJsonNumber number || !IsSafeInteger(number.Value))
        {
            throw new SessionFormatException($"{label} must be a safe integer");
        }

        return (long)number.Value;
    }

    /// <summary>把值读成可空的整数（键缺席时为 <see langword="null"/>）。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>整数或 <see langword="null"/>。</returns>
    internal static long? OptionalInteger(SessionJsonObject source, string key, string label) =>
        Present(source, key) ? Integer(source.Get(key), label) : null;

    /// <summary>把值读成 <see cref="int"/>。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>整数值。</returns>
    /// <exception cref="SessionFormatException">不是安全整数或超出 <see cref="int"/> 范围。</exception>
    internal static int Int32(SessionJsonValue? value, string label)
    {
        var wide = Integer(value, label);
        return wide is < int.MinValue or > int.MaxValue
            ? throw new SessionFormatException($"{label} is out of range")
            : (int)wide;
    }

    /// <summary>把值读成 <see cref="int"/>（键缺席时为 <see langword="null"/>）。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>整数或 <see langword="null"/>。</returns>
    internal static int? OptionalInt32(SessionJsonObject source, string key, string label) =>
        Present(source, key) ? Int32(source.Get(key), label) : null;

    /// <summary>把值读成浮点数。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>浮点值。</returns>
    /// <exception cref="SessionFormatException">不是数字。</exception>
    internal static double Number(SessionJsonValue? value, string label) =>
        value is SessionJsonNumber number
            ? number.Value
            : throw new SessionFormatException($"{label} must be a number");

    /// <summary>把值读成事件序号。</summary>
    /// <param name="value">值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>序号。</returns>
    /// <exception cref="SessionFormatException">不是非负安全整数。</exception>
    /// <remarks>
    /// <b><c>-0</c> 只能从文本进来，所以判据落在这一层。</b>
    /// <see cref="SessionSeq"/> 的 <c>long</c> 构造器表达不了负零，读路径必须自己拒
    /// ——放它进来会得到一个"内存里不等于它自己落盘之后"的标识。
    /// </remarks>
    internal static SessionSeq Seq(SessionJsonValue? value, string label)
    {
        if (value is not SessionJsonNumber number)
        {
            throw new SessionFormatException($"{label} must be a non-negative safe integer");
        }

        try
        {
            return SessionSeq.FromJsonNumber(number.Value);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new SessionFormatException($"{label} must be a non-negative safe integer", error);
        }
    }

    /// <summary>一个数字是否是 JS 的安全整数。</summary>
    /// <param name="value">数字。</param>
    /// <returns>是否安全。</returns>
    internal static bool IsSafeInteger(double value) =>
        double.IsFinite(value)
        && Math.Floor(value) == value
        && Math.Abs(value) <= MaxSafeInteger;

    /// <summary>把一个 JSON 值读成不透明载荷用的 CLR 值树。</summary>
    /// <param name="value">JSON 值。</param>
    /// <returns>CLR 值。</returns>
    /// <remarks>
    /// <para>
    /// <b>整数读成 <see cref="long"/>，其余数字读成 <see cref="double"/>。</b>
    /// 两条都能被 <see cref="ClrJson.ToJson"/> 原样写回：安全整数走
    /// <see cref="SessionJsonNumber.Of(long)"/>，其余走 <see cref="SessionJsonNumber.Of(double)"/>。
    /// 反过来（一律读成 <c>double</c>）看着更"忠实"（JS 只有一种数字），
    /// 但会让"写一侧拒绝 2^53 以上的整数"这条判据在读回来之后再编码时**再触发一次**：
    /// 一个上游写得出的 1e20 在这边变成"超安全整数"。按值域分流就避开了这条假红。
    /// </para>
    /// <para>
    /// <b>分流必须写成两条 <c>return</c>，不能写成一个条件表达式。</b>
    /// <c>cond ? (long)v : v</c> 的静态类型是 <see cref="double"/>（<c>long</c> 会隐式转换过去），
    /// 于是装箱之后永远是 <see cref="double"/>——渲染出来的文本一模一样，
    /// 但读 <c>meta</c> 的插件会拿到 <c>2.0</c> 而不是 <c>2</c>，而没有任何字节级断言能发现它。
    /// </para>
    /// <para>
    /// <b>JSON <c>null</c> 读成 <see langword="null"/>。</b> 对不透明载荷而言这两者同义
    /// ——没有哪一处需要区分"载荷里有个 null"与"载荷没有这一项"，
    /// 因为承载它的是字典的**值**，键的存在性由字典本身表达。
    /// </para>
    /// <para>
    /// ⚠️ **§363：读一侧也改成显式栈，不设深度上限。** 旧版在
    /// <see cref="JsonObjectMap"/> 的构造里逐键递归调本方法、在 <c>ToClrList</c> 里
    /// 逐元素递归调本方法，于是 5,000 层的合法 <c>replayState.response</c> 会先撞
    /// <see cref="StackOverflowException"/>（进程级、不可捕获）——§362 的真入口探针
    /// 实测过。写一侧 <see cref="ClrJson.ToJson"/> 早在 §224 就是帧栈了，两边现在同形：
    /// 容器先造好并挂到父槽位，孩子随后逐帧回填，深度只受堆限制，
    /// 键序与值域分流逐字不变。
    /// </para>
    /// </remarks>
    internal static object? ToClr(SessionJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        // 显式栈：每一帧是「一个待转换的值 + 把结果写进哪个槽位」。
        // 容器先造好并挂到父槽位，孩子随后逐帧回填，深度只受堆限制。
        var pending = new Stack<(SessionJsonValue Source, Action<object?> Assign)>();
        object? root = null;
        pending.Push((value, converted => root = converted));

        while (pending.Count > 0)
        {
            var (source, assign) = pending.Pop();
            switch (source)
            {
                case SessionJsonNull:
                    assign(null);
                    break;
                case SessionJsonBoolean flag:
                    assign(flag.Value);
                    break;
                case SessionJsonString text:
                    assign(text.Value);
                    break;

                case SessionJsonNumber number when IsSafeInteger(number.Value):
                    assign((long)number.Value);
                    break;

                case SessionJsonNumber number:
                    assign(number.Value);
                    break;

                case SessionJsonArray array:
                {
                    var items = new List<object?>(array.Items.Count);
                    for (var index = 0; index < array.Items.Count; index++)
                    {
                        items.Add(null);
                    }

                    assign(items);
                    for (var index = array.Items.Count - 1; index >= 0; index--)
                    {
                        var slot = index;
                        pending.Push((array.Items[slot], converted => items[slot] = converted));
                    }

                    break;
                }

                case SessionJsonObject @object:
                {
                    var map = new JsonObjectMap(@object);
                    assign(map);
                    for (var index = @object.Entries.Count - 1; index >= 0; index--)
                    {
                        var slot = index;
                        pending.Push((@object.Entries[slot].Value,
                            converted => map.SetValue(slot, converted)));
                    }

                    break;
                }

                // 值模型的封闭性由它的抽象基类保证；走到这里说明以后加了新 kind。
                // 猜一个形状写进不透明载荷比直接拒更糟——那一份"猜"会跟着日志走到下一份构建。
                default:
                    throw new SessionFormatException(
                        $"unsupported session JSON value kind {source.GetType().Name}");
            }
        }

        return root;
    }

    /// <summary>把格式层的对象读成**保序**的只读字典。</summary>
    /// <remarks>
    /// <b>为什么不能直接用 <see cref="Dictionary{TKey,TValue}"/>。</b>
    /// 它的枚举顺序在净插入场景下确实是插入顺序，但那是实现细节而不是契约；
    /// 而这里的顺序直接决定"同一段历史两次落盘是否逐字节相同"。一个 60 行的保序实现
    /// 换掉一条"应该没问题"的假设，值得。
    /// </remarks>
    internal sealed class JsonObjectMap : IReadOnlyDictionary<string, object?>
    {
        private readonly KeyValuePair<string, object?>[] _items;
        private readonly Dictionary<string, int> _positions;

        /// <summary>只搭键与索引；值由 <see cref="ToClr"/> 的显式栈逐格回填。</summary>
        /// <remarks>
        /// ⚠️ **§363**：旧版在构造里递归调 <c>ToClr(entry.Value)</c>，于是 5,000 层
        /// 的合法 <c>replayState.response</c> 会先撞 <c>StackOverflowException</c>
        /// （进程级、不可捕获）。与写一侧 <see cref="ClrJson.ToJson"/> 一样改成
        /// 「容器先建、孩子后填」，键序与只读语义都不变。
        /// </remarks>
        internal JsonObjectMap(SessionJsonObject source)
        {
            ArgumentNullException.ThrowIfNull(source);

            _items = new KeyValuePair<string, object?>[source.Count];
            _positions = new Dictionary<string, int>(source.Count, StringComparer.Ordinal);
            for (var index = 0; index < source.Entries.Count; index++)
            {
                var entry = source.Entries[index];
                _items[index] = new KeyValuePair<string, object?>(entry.Key, null);
                _positions[entry.Key] = index;
            }
        }

        /// <summary>把某个键的转换结果回填进去（只由 <see cref="ToClr"/> 调用）。</summary>
        internal void SetValue(int index, object? value) =>
            _items[index] = new KeyValuePair<string, object?>(_items[index].Key, value);

        /// <inheritdoc />
        public int Count => _items.Length;

        /// <inheritdoc />
        public IEnumerable<string> Keys
        {
            get
            {
                foreach (var item in _items)
                {
                    yield return item.Key;
                }
            }
        }

        /// <inheritdoc />
        public IEnumerable<object?> Values
        {
            get
            {
                foreach (var item in _items)
                {
                    yield return item.Value;
                }
            }
        }

        /// <inheritdoc />
        public object? this[string key] =>
            _positions.TryGetValue(key, out var at)
                ? _items[at].Value
                : throw new KeyNotFoundException(key);

        /// <inheritdoc />
        public bool ContainsKey(string key) => _positions.ContainsKey(key);

        /// <inheritdoc />
        public bool TryGetValue(string key, out object? value)
        {
            if (_positions.TryGetValue(key, out var at))
            {
                value = _items[at].Value;
                return true;
            }

            value = null;
            return false;
        }

        /// <inheritdoc />
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() =>
            ((IEnumerable<KeyValuePair<string, object?>>)_items).GetEnumerator();

        /// <inheritdoc />
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

        /// <inheritdoc />
        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"JsonObjectMap({_items.Length} keys)");
    }
}
