namespace Dsh.Ai;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// 在 <see cref="object"/> 形状的无损 JSON 与 <see cref="JsonNode"/> 树之间换向（`C322`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层在上游不存在，它是本仓的形状差异。</b> 上游 <c>ptc.ts</c> 把工具参数与工具值
/// 直接交给程序：JS 里"无损 JSON 值"就是普通对象/数组/标量，两侧是**同一个表示**。本仓有
/// 两个表示——注册表这一侧是 <see cref="object"/>（`ToolExecution.Arguments` /
/// <see cref="ToolExecutionResult.Success.Value"/>，见 `C286` 的收窄），运行时那一侧是
/// <see cref="JsonNode"/>（<c>PtcBindingFunction</c> 的签名，见 `C233`）。于是桥必须换向，
/// 而换向**不能**各自在调用点写一遍：一次写得松（把 <c>DateTime</c> 原样带过）、一次写得紧，
/// 症状是"同一个值经过工具与经过日志之后不一样"。
/// </para>
/// <para>
/// <b>方向二（<see cref="From"/>）只认六种 JSON 节点。</b> 这不是防御性编程，而是这次换向的
/// 全部内容：JSON 只有对象、数组、字符串、数字、布尔、空。
/// </para>
/// <para>
/// <b>方向一（<see cref="To"/>）对数字比 <see cref="JsonValues.TrySnapshot"/> 更严</b>：
/// 非有限数与负零在这里被拒。上游 <c>walkJsonValue</c> 写的是
/// <c>if (!Number.isFinite(current) || Object.is(current, -0)) return undefined</c>，
/// 理由是这两样过了 <c>JSON.stringify</c> 就不再是原来的值（<c>NaN</c> 变 <c>null</c>、
/// <c>-0</c> 变 <c>0</c>）。本仓照抄这条判断——工具返回值里出现 <c>NaN</c> 是一份违约，
/// 静默把它变成 <c>null</c> 会让模型以为它拿到了 <c>null</c>。
/// </para>
/// </remarks>
public static class JsonNodes
{
    /// <summary>把一棵 JSON 树换成注册表用的 <see cref="object"/> 形状。</summary>
    /// <param name="node">要换向的树。</param>
    /// <returns>
    /// 对象成 <see cref="Dictionary{TKey,TValue}"/>、数组成 <see cref="List{T}"/>、标量原样；
    /// <paramref name="node"/> 为 <see langword="null"/> 时为 <see langword="null"/>。
    /// </returns>
    /// <exception cref="InvalidOperationException">树里出现了六种之外的节点（只可能来自手工构造）。</exception>
    /// <remarks>
    /// <b>每次换向都造新容器。</b> 程序那边拿到的是它自己的树，它可以改；注册表这边拿到的是
    /// 一份独立快照。共享会让"工具改了参数"与"日志里那条参数"分岔，而分岔只在下一次回放时显形。
    /// </remarks>
    public static object? From(JsonNode? node) => node switch
    {
        null => null,
        JsonObject map => MapFrom(map),
        JsonArray list => ListFrom(list),
        JsonValue scalar => ScalarFrom(scalar),
        _ => throw new InvalidOperationException(
            $"not a lossless JSON node: {node.GetType().Name}"),
    };

    /// <summary>把注册表用的 <see cref="object"/> 形状换成 JSON 树。</summary>
    /// <param name="value">要换向的值。</param>
    /// <returns>一棵新树；<paramref name="value"/> 为 <see langword="null"/> 时为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">值不是无损 JSON（含非有限数字、负零、不认识的形状）。</exception>
    public static JsonNode? To(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        int integer => JsonValue.Create(integer),
        long integer => JsonValue.Create(integer),
        short integer => JsonValue.Create(integer),
        byte integer => JsonValue.Create(integer),
        sbyte integer => JsonValue.Create(integer),
        uint integer => JsonValue.Create(integer),
        ulong integer => JsonValue.Create(integer),
        ushort integer => JsonValue.Create(integer),
        float real => NumberOrThrow(real, real),
        double real => NumberOrThrow(real, real),
        decimal real => JsonValue.Create(real),
        IReadOnlyDictionary<string, object?> map => MapTo(map),
        IEnumerable<object?> list => ListTo(list),
        _ => throw new InvalidOperationException(
            $"not a lossless JSON value: {value.GetType().Name}"),
    };

    /// <summary>把一棵树序列化成 JSON 文本（诊断与判据用）。</summary>
    /// <param name="node">要序列化的树。</param>
    /// <returns>紧凑 JSON 文本。</returns>
    public static string Text(JsonNode? node) => node?.ToJsonString() ?? "null";

    private static Dictionary<string, object?> MapFrom(JsonObject map)
    {
        var copy = new Dictionary<string, object?>(map.Count, StringComparer.Ordinal);
        foreach (var (key, value) in map)
        {
            copy[key] = From(value);
        }

        return copy;
    }

    private static List<object?> ListFrom(JsonArray list)
    {
        var copy = new List<object?>(list.Count);
        foreach (var item in list)
        {
            copy.Add(From(item));
        }

        return copy;
    }

    private static object? ScalarFrom(JsonValue scalar) => scalar.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => scalar.GetValue<string>(),

        // 整数值优先落 long：程序里的 1 与 1.0 过了 JSON 文本是两回事，这一层不替它决定，
        // 但"能装进 long 就装"是唯一不会把 42 变成 42.0 的选择。
        JsonValueKind.Number => scalar.TryGetValue<long>(out var integer)
            ? integer
            : scalar.GetValue<double>(),

        _ => null,
    };

    private static JsonObject MapTo(IReadOnlyDictionary<string, object?> map)
    {
        var copy = new JsonObject();
        foreach (var (key, value) in map)
        {
            copy[key] = To(value);
        }

        return copy;
    }

    private static JsonArray ListTo(IEnumerable<object?> list)
    {
        var copy = new JsonArray();
        foreach (var item in list)
        {
            copy.Add(To(item));
        }

        return copy;
    }

    private static JsonNode? NumberOrThrow(double real, object original)
    {
        if (!double.IsFinite(real) || (real == 0 && double.IsNegative(real)))
        {
            throw new InvalidOperationException(
                $"not a lossless JSON value: {original} does not survive a JSON round trip");
        }

        return JsonValue.Create(real);
    }
}
