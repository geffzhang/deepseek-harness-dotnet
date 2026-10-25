namespace Dsh.TestSupport.Json;

/// <summary>有序 JSON 对象。写入时按成员插入顺序输出，与 JS 对象一致。</summary>
public sealed class JsonObject : JsonValue
{
    private readonly List<KeyValuePair<string, JsonValue>> _members = [];

    /// <summary>按插入顺序排列的成员。</summary>
    public IReadOnlyList<KeyValuePair<string, JsonValue>> Members => _members;

    /// <summary>成员数量。</summary>
    public int Count => _members.Count;

    /// <summary>追加或就地更新一个成员。</summary>
    /// <param name="name">成员名。</param>
    /// <param name="value">成员值。</param>
    /// <returns>自身，便于链式构建。</returns>
    /// <remarks>
    /// 已存在时**就地更新**——这一点是契约：JS 里 <c>obj.k = v</c> 不会把 <c>k</c> 移到末尾，
    /// 而 <c>Dictionary</c> 的删除后重加会改变枚举顺序（<c>C003</c>）。
    /// </remarks>
    public JsonObject Set(string name, JsonValue value)
    {
        for (var i = 0; i < _members.Count; i++)
        {
            if (string.Equals(_members[i].Key, name, StringComparison.Ordinal))
            {
                _members[i] = new KeyValuePair<string, JsonValue>(name, value);
                return this;
            }
        }

        _members.Add(new KeyValuePair<string, JsonValue>(name, value));
        return this;
    }

    /// <summary>判断是否存在该成员（对应 JS 的 <c>Object.hasOwn</c> / <c>in</c>）。</summary>
    /// <param name="name">成员名。</param>
    /// <returns>存在为 <see langword="true"/>。</returns>
    public bool ContainsKey(string name)
    {
        foreach (var member in _members)
        {
            if (string.Equals(member.Key, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>取成员值，不存在返回 <see langword="null"/>。</summary>
    /// <param name="name">成员名。</param>
    /// <returns>成员值或 <see langword="null"/>。</returns>
    public JsonValue? Get(string name)
    {
        foreach (var member in _members)
        {
            if (string.Equals(member.Key, name, StringComparison.Ordinal))
            {
                return member.Value;
            }
        }

        return null;
    }

    /// <summary>取子对象，类型不符返回 <see langword="null"/>（对应 TS 里 <c>typeof x === 'object'</c> 的守卫）。</summary>
    /// <param name="name">成员名。</param>
    /// <returns>子对象或 <see langword="null"/>。</returns>
    public JsonObject? GetObject(string name) => Get(name) as JsonObject;

    /// <summary>取子数组，类型不符返回 <see langword="null"/>。</summary>
    /// <param name="name">成员名。</param>
    /// <returns>子数组或 <see langword="null"/>。</returns>
    public JsonArray? GetArray(string name) => Get(name) as JsonArray;

    /// <summary>取字符串值，类型不符返回 <see langword="null"/>。</summary>
    /// <param name="name">成员名。</param>
    /// <returns>字符串或 <see langword="null"/>。</returns>
    public string? GetString(string name) => (Get(name) as JsonString)?.Value;

    /// <summary>取数字值，类型不符返回 <see langword="null"/>。</summary>
    /// <param name="name">成员名。</param>
    /// <returns>数字或 <see langword="null"/>。</returns>
    public JsonNumber? GetNumber(string name) => Get(name) as JsonNumber;

    /// <summary>移除一个成员（保留其余成员的相对顺序）。</summary>
    /// <param name="name">成员名。</param>
    public void Remove(string name)
    {
        for (var i = 0; i < _members.Count; i++)
        {
            if (string.Equals(_members[i].Key, name, StringComparison.Ordinal))
            {
                _members.RemoveAt(i);
                return;
            }
        }
    }

    /// <summary>创建空对象。</summary>
    /// <returns>新的空对象。</returns>
    public static JsonObject Create() => new();
}
