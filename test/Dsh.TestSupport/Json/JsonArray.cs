namespace Dsh.TestSupport.Json;

/// <summary>JSON 数组。</summary>
public sealed class JsonArray : JsonValue
{
    private readonly List<JsonValue> _items;

    /// <summary>用给定元素创建数组。</summary>
    /// <param name="items">元素序列。</param>
    public JsonArray(IEnumerable<JsonValue> items) => _items = [.. items];

    /// <summary>元素列表。</summary>
    public IReadOnlyList<JsonValue> Items => _items;

    /// <summary>元素数量。</summary>
    public int Count => _items.Count;

    /// <summary>按下标取元素。</summary>
    /// <param name="index">下标。</param>
    public JsonValue this[int index] => _items[index];

    /// <summary>替换指定下标的元素（保持顺序，对应 JS 的 <c>arr[i] = v</c>）。</summary>
    /// <param name="index">下标。</param>
    /// <param name="value">新值。</param>
    public void Set(int index, JsonValue value) => _items[index] = value;

    /// <summary>创建空数组。</summary>
    /// <returns>新的空数组。</returns>
    public static JsonArray Empty() => new([]);
}
