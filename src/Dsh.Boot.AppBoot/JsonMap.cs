namespace Dsh.Boot.AppBoot;

using System.Collections;

/// <summary>
/// 一个**有序、且允许子树被共享**的 JSON 对象（JS 普通对象在 C# 里的替身）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不用 <see cref="System.Text.Json.Nodes.JsonObject"/>。</b> 它有两个性质与本片冲突：
/// </para>
/// <list type="number">
/// <item><description><b>一个节点只能有一个父亲。</b> 投影出来的 schema 会被**共用**——上游
/// <c>Schema.object({ port, anotherPort: port })</c> 里同一个节点出现两次，投影器按节点缓存
/// （<c>completed</c> / <c>projections</c>），于是两个字段的 <c>properties</c> 指向**同一个对象**。
/// 用 <c>JsonNode</c> 得处处 <c>DeepClone</c>，那既慢又改变了"同一条链只算一次"的语义。</description></item>
/// <item><description><b>浅拷贝不成立。</b> 上游满篇是 <c>{ ...schema }</c>（浅拷贝后改顶层键）；
/// 而 <c>new JsonObject(existing)</c> 会把已有父亲的子节点再挂一次，直接抛
/// <c>The node already has a parent</c>。</description></item>
/// </list>
/// <para>
/// <b>为什么不用 <see cref="Dictionary{TKey,TValue}"/>。</b> 它"恰好"保序（只要不删键），
/// 但那是实现细节而不是契约；而这一层的输出最终要逐字节比对（<c>--dump-config-schema</c>），
/// 键序就是契约的一部分。上游还有"删掉注解键再把它挪到最前面"这种动作
/// （<c>expressions</c>），删完再插入时 <c>Dictionary</c> 会复用空槽位。
/// 与其依赖"恰好"，不如把顺序写成一个可判的契约。
/// </para>
/// <para>
/// <b>它只实现投影真正要用的那几个动作</b>：按下标取、<b>赋值为 upsert 且不改变已有键的位置</b>
/// （JS <c>obj[k] = v</c> 的语义）、删键、浅拷贝。<see cref="IEnumerable{T}"/> 那一面是给
/// <see cref="Dsh.Config.JsonConfig.Dump(object?)"/> 用的——它按
/// <c>IEnumerable&lt;KeyValuePair&lt;string, object?&gt;&gt;</c> 认出映射并按遍历顺序写字，
/// 于是这一层不需要自己实现序列化。
/// </para>
/// </remarks>
public sealed class JsonMap : IEnumerable<KeyValuePair<string, object?>>
{
    private readonly List<KeyValuePair<string, object?>> _entries = [];
    private readonly Dictionary<string, int> _slots = new(StringComparer.Ordinal);

    /// <summary>造一个空对象。</summary>
    public JsonMap()
    {
    }

    /// <summary>按给定顺序造一个对象。</summary>
    /// <param name="source">键值对；重复键按 upsert 处理（位置留在第一次出现处）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> 为空。</exception>
    public JsonMap(IEnumerable<KeyValuePair<string, object?>> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        foreach (var (key, value) in source)
        {
            Set(key, value);
        }
    }

    /// <summary>键的个数。</summary>
    public int Count => _entries.Count;

    /// <summary>按插入顺序取键。</summary>
    public IReadOnlyList<string> Keys
    {
        get
        {
            var keys = new List<string>(_entries.Count);
            foreach (var (key, _) in _entries)
            {
                keys.Add(key);
            }

            return keys;
        }
    }

    /// <summary>按下标取；键不存在时为 <see langword="null"/>。</summary>
    /// <param name="key">键。</param>
    public object? this[string key]
    {
        get => TryGet(key, out var value) ? value : null;
        set => Set(key, value);
    }

    /// <summary>写入一个键（已存在时改值、**位置不动**）。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">值。</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> 为空。</exception>
    public void Set(string key, object? value)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (_slots.TryGetValue(key, out var slot))
        {
            _entries[slot] = new KeyValuePair<string, object?>(key, value);
            return;
        }

        _slots[key] = _entries.Count;
        _entries.Add(new KeyValuePair<string, object?>(key, value));
    }

    /// <summary>取一个键。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">值（可能是 <see langword="null"/>）。</param>
    /// <returns>键存在时 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>"键存在且值为 null" 与 "键不存在" 必须能分开。</b> 上游
    /// <c>Object.hasOwn(result, key)</c> 判的是前者——`description: null` 与没有
    /// `description` 在 JSON 输出里是两个样子。
    /// </remarks>
    public bool TryGet(string key, out object? value)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (_slots.TryGetValue(key, out var slot))
        {
            value = _entries[slot].Value;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>键是否存在（值为 <see langword="null"/> 也算存在）。</summary>
    /// <param name="key">键。</param>
    public bool ContainsKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return _slots.ContainsKey(key);
    }

    /// <summary>删一个键，剩下的保持原序。</summary>
    /// <param name="key">键。</param>
    /// <returns>删掉了返回 <see langword="true"/>。</returns>
    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!_slots.TryGetValue(key, out var slot))
        {
            return false;
        }

        _entries.RemoveAt(slot);
        _slots.Clear();
        for (var index = 0; index < _entries.Count; index++)
        {
            _slots[_entries[index].Key] = index;
        }

        return true;
    }

    /// <summary>浅拷贝（子对象与子数组仍与来源共用）。</summary>
    /// <returns>新对象，键序与来源一致。</returns>
    /// <remarks>
    /// <b>浅拷贝是刻意的</b>：上游 <c>{ ...schema }</c> 就是这个语义，之后只会替换顶层的那几个
    /// 结构键，其余注解值原样搬过去。深拷贝在这里既没必要也会改变"共用同一份"的可观察性
    /// （<c>properties.port === properties.anotherPort</c>）。
    /// </remarks>
    public JsonMap Copy() => new(_entries);

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _entries.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
