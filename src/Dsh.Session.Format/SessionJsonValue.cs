namespace Dsh.Session.Format;

using Dsh.Cosmokit;

/// <summary>落盘会话边界上唯一被承认的 JSON 值模型（上游 <c>SessionFormatJsonValue</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么不是 <see cref="System.Text.Json.Nodes.JsonNode"/>。</b> 上游这个类型是
/// <c>null | boolean | number | string | readonly Value[] | { readonly [k: string]: Value }</c>——
/// 一个**闭**的类型，不是"任何能被序列化的东西"。闭这件事本身就是规则：
/// <c>undefined</c>、稀疏数组、Symbol 键、非枚举属性、自定义原型、循环引用全都写在类型外面，
/// 于是 <c>snapshotJsonValue</c> 那一整套遍历在本仓**不需要存在**（`C123`）：
/// 一个 <see cref="SessionJsonValue"/> 在构造期就已经无损，没有第二条路径能造出坏的。
/// </para>
/// <para>
/// <b>数字的两个拒绝条件挪到了构造期。</b> 上游 <c>snapshotJsonValue</c> 拒 <c>NaN</c>、
/// <c>±Infinity</c> 与 <c>-0</c>，因为这三样过一趟 <c>JSON.stringify</c> / <c>JSON.parse</c>
/// 之后就变不回原值（前两个直接变成 <c>null</c>，<c>-0</c> 变成 <c>0</c>）。
/// 本仓把这层判断放进 <see cref="SessionJsonNumber.Of(double)"/>：坏的数**根本造不出来**，
/// 而不是"造出来之后由某个遍历发现"。这就是 `C115` 要的"在写入之前拒"——
/// 只是它现在发生在比"写入"更早的地方。
/// </para>
/// <para>
/// <b>对象是有序的。</b> 见 <see cref="SessionJsonObject"/>：键的顺序会一路走到磁盘字节，
/// 而 <c>{...header, version: 1}</c> 这种展开**不改变既有键的位置**。用无序字典会让
/// "改一个版本号"变成"把 version 挪到表尾"，产出的日志与上游差几个字节——
/// 而这份日志的字节是契约（判据 ⑧）。
/// </para>
/// </remarks>
public abstract class SessionJsonValue
{
    /// <summary>JSON 的 <c>null</c>。</summary>
    /// <remarks>
    /// 注意它与 C# 的 <see langword="null"/> 不是一回事：本仓所有
    /// <see cref="SessionJsonValue"/> 参数都**不允许**传 <see langword="null"/>
    /// （上游 <c>undefined</c> 不在值模型里），要用 JSON 的空值就写这个。
    /// </remarks>
    public static SessionJsonNull Null => SessionJsonNull.Instance;

    /// <summary>按 JS <c>deepEqualJson</c> 的语义比较两个 JSON 值。</summary>
    /// <param name="other">另一个值。</param>
    /// <returns>是否含相同的 JSON 数据。</returns>
    /// <remarks>
    /// 对象的比较**不看键序**（上游 <c>Object.keys</c> 两个方向都数长度，再逐键比），
    /// 这与"对象有序"不矛盾：顺序是**写出去**时的性质，不是相等性的性质。
    /// </remarks>
    public abstract bool DeepEquals(SessionJsonValue other);

    /// <inheritdoc />
    /// <remarks>转发到 <see cref="DeepEquals"/>，让断言库与集合比较拿到结构相等。</remarks>
    public override bool Equals(object? obj) => obj is SessionJsonValue other && DeepEquals(other);

    /// <inheritdoc />
    public abstract override int GetHashCode();

    /// <summary>把字符串转成值模型。</summary>
    /// <param name="value">字符串。</param>
    /// <returns>值。</returns>
    public static implicit operator SessionJsonValue(string value) => new SessionJsonString(value);

    /// <summary>把布尔转成值模型。</summary>
    /// <param name="value">布尔。</param>
    /// <returns>值。</returns>
    public static implicit operator SessionJsonValue(bool value) => SessionJsonBoolean.Of(value);

    /// <summary>把整数转成值模型。</summary>
    /// <param name="value">整数。</param>
    /// <returns>值。</returns>
    public static implicit operator SessionJsonValue(int value) => SessionJsonNumber.Of(value);

    /// <summary>把长整数转成值模型。</summary>
    /// <param name="value">整数。</param>
    /// <returns>值。</returns>
    public static implicit operator SessionJsonValue(long value) => SessionJsonNumber.Of(value);

    /// <summary>把浮点转成值模型。</summary>
    /// <param name="value">数字。</param>
    /// <returns>值。</returns>
    public static implicit operator SessionJsonValue(double value) => SessionJsonNumber.Of(value);

    /// <summary>一个便于看日志的 JSON 形状的调试串。</summary>
    /// <returns>紧凑 JSON。</returns>
    /// <remarks>
    /// <b>它不是落盘字节。</b> 真正写进 JSONL 的那份在持久化包里，因为它还要管
    /// 行分隔、编码、压缩与世代文件名。这里的数字走 <see cref="JsNumbers.Format"/>，
    /// 只是为了让断言消息长得像上游。
    /// </remarks>
    public override string ToString() => SessionJsonText.Render(this);
}

/// <summary>JSON 的 <c>null</c>。</summary>
public sealed class SessionJsonNull : SessionJsonValue
{
    private SessionJsonNull()
    {
    }

    /// <summary>唯一实例。</summary>
    public static SessionJsonNull Instance { get; } = new();

    /// <inheritdoc />
    public override bool DeepEquals(SessionJsonValue other) => other is SessionJsonNull;

    /// <inheritdoc />
    public override int GetHashCode() => 0x6e756c6c;
}

/// <summary>JSON 的布尔。</summary>
public sealed class SessionJsonBoolean : SessionJsonValue
{
    private SessionJsonBoolean(bool value) => Value = value;

    /// <summary>真。</summary>
    public static SessionJsonBoolean True { get; } = new(true);

    /// <summary>假。</summary>
    public static SessionJsonBoolean False { get; } = new(false);

    /// <summary>取值。</summary>
    public bool Value { get; }

    /// <summary>取一个布尔值。</summary>
    /// <param name="value">布尔。</param>
    /// <returns>值模型里的布尔。</returns>
    public static SessionJsonBoolean Of(bool value) => value ? True : False;

    /// <inheritdoc />
    public override bool DeepEquals(SessionJsonValue other) =>
        other is SessionJsonBoolean boolean && boolean.Value == Value;

    /// <inheritdoc />
    public override int GetHashCode() => Value ? 0x74727565 : 0x66616c73;
}

/// <summary>JSON 的数字。</summary>
/// <remarks>
/// 只存 <see cref="double"/>，因为 JS 只有一种数字；<see langword="long"/> 是"恰好能装下"
/// 的便捷入口，不是另一种表示。
/// </remarks>
public sealed class SessionJsonNumber : SessionJsonValue
{
    private SessionJsonNumber(double value) => Value = value;

    /// <summary>取值。</summary>
    public double Value { get; }

    /// <summary>构造一个数字，拒绝过不了 JSON 往返的值。</summary>
    /// <param name="value">数字。</param>
    /// <returns>值模型里的数字。</returns>
    /// <exception cref="SessionFormatException">
    /// <paramref name="value"/> 是 <c>NaN</c>、<c>±Infinity</c> 或 <c>-0</c>。
    /// </exception>
    /// <remarks>
    /// 三条拒绝各有各的症状，且都不是"排版差异"：前两个过一趟
    /// <c>JSON.stringify</c> 变成 <c>null</c>（丢值），<c>-0</c> 变成 <c>0</c>
    /// （翻符号，且 <c>Object.is</c> 判得出而 <c>===</c> 判不出）。
    /// </remarks>
    public static SessionJsonNumber Of(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new SessionFormatException("Session value is not lossless JSON: non-finite number");
        }

        if (value == 0 && double.IsNegative(value))
        {
            throw new SessionFormatException("Session value is not lossless JSON: negative zero");
        }

        return new SessionJsonNumber(value);
    }

    /// <summary>构造一个整数数字。</summary>
    /// <param name="value">整数。</param>
    /// <returns>值模型里的数字。</returns>
    /// <remarks>
    /// 只有 |<paramref name="value"/>| ≤ 2<sup>53</sup>-1 时无损；超出时按 JS 的数字语义
    /// 取最接近的 <see cref="double"/>。**这不构成额外的拒绝**，因为 JS 里同样存不下它。
    /// </remarks>
    public static SessionJsonNumber Of(long value) => new(value);

    /// <summary>取成 <see langword="long"/>（假定调用方已经验过是安全整数）。</summary>
    /// <returns>整数值。</returns>
    public long AsLong() => (long)Value;

    /// <inheritdoc />
    public override bool DeepEquals(SessionJsonValue other) =>
        other is SessionJsonNumber number && number.Value.Equals(Value);

    /// <inheritdoc />
    public override int GetHashCode() => Value.GetHashCode();
}

/// <summary>JSON 的字符串。</summary>
public sealed class SessionJsonString : SessionJsonValue
{
    /// <summary>构造一个字符串值。</summary>
    /// <param name="value">字符串（不能是 <see langword="null"/>）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 是 <see langword="null"/>。</exception>
    public SessionJsonString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Value = value;
    }

    /// <summary>取值。</summary>
    public string Value { get; }

    /// <inheritdoc />
    public override bool DeepEquals(SessionJsonValue other) =>
        other is SessionJsonString text && string.Equals(text.Value, Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
}

/// <summary>JSON 的数组。</summary>
public sealed class SessionJsonArray : SessionJsonValue
{
    private readonly SessionJsonValue[] _items;

    /// <summary>构造一个数组值。</summary>
    /// <param name="items">元素（不允许 <see langword="null"/> 元素）。</param>
    /// <exception cref="ArgumentException"><paramref name="items"/> 里有 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>稀疏数组在这里造不出来。</b> 上游拒它是因为 <c>Array(1)</c> 的每个空槽过一趟
    /// 序列化会变成 <c>null</c>（丢"没这一项"这个事实）；本仓的类型里没有"空槽"这个概念，
    /// 于是这条拒绝（`C123`）在构造期就被吸收了。
    /// </remarks>
    public SessionJsonArray(IEnumerable<SessionJsonValue> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items];
        for (var index = 0; index < _items.Length; index++)
        {
            if (_items[index] is null)
            {
                throw new ArgumentException($"items[{index}] is null", nameof(items));
            }
        }
    }

    /// <summary>元素。</summary>
    public IReadOnlyList<SessionJsonValue> Items => _items;

    /// <inheritdoc />
    public override bool DeepEquals(SessionJsonValue other)
    {
        if (other is not SessionJsonArray array || array._items.Length != _items.Length)
        {
            return false;
        }

        for (var index = 0; index < _items.Length; index++)
        {
            if (!_items[index].DeepEquals(array._items[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}

/// <summary>一组有序的 JSON 对象成员（键不重复，顺序即写出顺序）。</summary>
/// <remarks>
/// 用"数组 + 键到下标"两张结构，而不是 <c>OrderedDictionary</c>：后者是可变的，
/// 而这里要的是同一份数据被多处读取时**没有谁能改它**（`SurfaceManager.Nodes`
/// 那笔债就是这么欠下的）。代价是每次 <see cref="SessionJsonObject.With"/>
/// 都要重建一次索引——对象都很小，而写错一次顺序的代价是磁盘上的字节不对。
/// </remarks>
internal sealed class SessionJsonEntries
{
    private readonly KeyValuePair<string, SessionJsonValue>[] _items;
    private readonly Dictionary<string, int> _positions;

    internal SessionJsonEntries(IEnumerable<KeyValuePair<string, SessionJsonValue>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var items = new List<KeyValuePair<string, SessionJsonValue>>();
        _positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);

            // 重复键取**后到者**、保留**首次出现的位置**——这是 JS 赋值与 JSON.parse 的规则，
            // 也是上游 `{ ...header, version: 1 }` 的规则。反过来（删了再插）会把被覆盖的键
            // 挪到表尾，于是"改版本号"顺手改了字节顺序。
            if (_positions.TryGetValue(key, out var at))
            {
                items[at] = new KeyValuePair<string, SessionJsonValue>(key, value);
                continue;
            }

            _positions[key] = items.Count;
            items.Add(new KeyValuePair<string, SessionJsonValue>(key, value));
        }

        _items = [.. items];
    }

    internal IReadOnlyList<KeyValuePair<string, SessionJsonValue>> Items => _items;

    internal int Count => _items.Length;

    internal bool TryGet(string key, out SessionJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_positions.TryGetValue(key, out var at))
        {
            value = _items[at].Value;
            return true;
        }

        value = null!;
        return false;
    }

    internal SessionJsonEntries Set(string key, SessionJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        if (!_positions.TryGetValue(key, out var at))
        {
            return new SessionJsonEntries([.. _items, new KeyValuePair<string, SessionJsonValue>(key, value)]);
        }

        var replaced = (KeyValuePair<string, SessionJsonValue>[])_items.Clone();
        replaced[at] = new KeyValuePair<string, SessionJsonValue>(key, value);
        return new SessionJsonEntries(replaced);
    }
}

/// <summary>JSON 的对象。</summary>
/// <remarks>
/// 它同时是 <see cref="SessionFormatHeader"/> 与 <see cref="SessionFormatEvent"/> 的基类：
/// 上游这两个类型用**结构化交叉**表达"既有任意键、又有必填字段"
/// （<c>interface SessionFormatHeader extends SessionFormatJsonObject</c>），
/// 于是 <c>{...header, version: 1}</c> 天然保留未知键。本仓用继承 + 协变返回的
/// <see cref="With(string, SessionJsonValue)"/> 达到同一件事：展开语义留在类型里，
/// 迁移包不需要知道"头里还有哪些别的键"。见 `C124`。
/// </remarks>
public class SessionJsonObject : SessionJsonValue
{
    private readonly SessionJsonEntries _entries;

    /// <summary>从一组成员构造一个对象。</summary>
    /// <param name="entries">成员；重复键取后到者并保留首次位置。</param>
    public SessionJsonObject(IEnumerable<KeyValuePair<string, SessionJsonValue>> entries)
        : this(new SessionJsonEntries(entries))
    {
    }

    private SessionJsonObject(SessionJsonEntries entries) => _entries = entries;

    /// <summary>成员，按写出顺序。</summary>
    public IReadOnlyList<KeyValuePair<string, SessionJsonValue>> Entries => _entries.Items;

    /// <summary>成员个数。</summary>
    public int Count => _entries.Count;

    /// <summary>读一个键。</summary>
    /// <param name="key">键。</param>
    /// <returns>值；键不存在时 <see langword="null"/>。</returns>
    public SessionJsonValue? Get(string key) => _entries.TryGet(key, out var value) ? value : null;

    /// <summary>读一个键，缺席即失败。</summary>
    /// <param name="key">键。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>值。</returns>
    /// <exception cref="SessionFormatException">键不存在。</exception>
    public SessionJsonValue Require(string key, string label)
    {
        if (_entries.TryGet(key, out var value))
        {
            return value;
        }

        throw new SessionFormatException($"{label} {key} is missing");
    }

    /// <summary>键是否存在。</summary>
    /// <param name="key">键。</param>
    /// <returns>是否存在。</returns>
    public bool ContainsKey(string key) => _entries.TryGet(key, out _);

    /// <summary>把某个键写成新值，其余键与顺序不变（等价于 <c>{ ...object, key: value }</c>）。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">新值（不允许 <see langword="null"/>）。</param>
    /// <returns>新对象。</returns>
    /// <remarks>
    /// <c>virtual</c> 且有**协变返回**：<see cref="SessionFormatHeader.With"/> 与
    /// <see cref="SessionFormatEvent.With"/> 重新声明返回自己的类型，于是
    /// "改一个字段"之后仍然是头/事件，不需要向下转型，也不可能在改的过程中丢掉校验。
    /// </remarks>
    public virtual SessionJsonObject With(string key, SessionJsonValue value) =>
        new(_entries.Set(key, value));

    /// <inheritdoc />
    public override bool DeepEquals(SessionJsonValue other)
    {
        if (other is not SessionJsonObject @object || @object.Count != Count)
        {
            return false;
        }

        foreach (var (key, value) in _entries.Items)
        {
            if (!@object._entries.TryGet(key, out var candidate) || !candidate.DeepEquals(value))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 与 <see cref="DeepEquals"/> 一致地**不看键序**：把键与值的散列异或起来。
    /// 换成"按序累积"会让两个相等但插入序不同的对象有不同散列，违反相等契约。
    /// </remarks>
    public override int GetHashCode()
    {
        var hash = 0;
        foreach (var (key, value) in _entries.Items)
        {
            hash ^= HashCode.Combine(StringComparer.Ordinal.GetHashCode(key), value);
        }

        return hash;
    }
}

/// <summary>构造 JSON 值的便捷入口（只为让测试与断言消息读得动）。</summary>
public static class SessionJson
{
    /// <summary>JSON 的 <c>null</c>。</summary>
    public static SessionJsonValue Null => SessionJsonNull.Instance;

    /// <summary>一个对象。</summary>
    /// <param name="entries">成员。</param>
    /// <returns>对象值。</returns>
    public static SessionJsonObject Object(params (string Key, SessionJsonValue Value)[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return new SessionJsonObject([.. entries.Select(entry =>
            new KeyValuePair<string, SessionJsonValue>(entry.Key, entry.Value))]);
    }

    /// <summary>一个数组。</summary>
    /// <param name="items">元素。</param>
    /// <returns>数组值。</returns>
    public static SessionJsonArray Array(params SessionJsonValue[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new SessionJsonArray(items);
    }

}
