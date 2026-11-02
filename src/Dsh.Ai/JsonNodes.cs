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
/// <b>两个方向都是迭代的，不许递归（`C330`）。</b> 这不是性能优化：程序可以返回一棵 5,000 层
/// 的树（上游 1907 就是拿 5,000 层判的），递归版在这里的失败形态是**栈溢出、宿主消失**——
/// 不是变红。实测这个深度下必炸，而炸掉的是整个测试进程（连汇总行都没有）。
/// 于是两个方向都用显式栈：**先把容器造出来，再把孩子一个个填进去**，栈里放"还没填的容器"。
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
    public static object? From(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        var root = ContainerFrom(node);
        if (IsContainer(root))
        {
            FillFrom(node, root!);
        }

        return root;
    }

    /// <summary>把注册表用的 <see cref="object"/> 形状换成 JSON 树。</summary>
    /// <param name="value">要换向的值。</param>
    /// <returns>一棵新树；<paramref name="value"/> 为 <see langword="null"/> 时为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">值不是无损 JSON（含非有限数字、负零、不认识的形状）。</exception>
    /// <remarks>
    /// <b><see cref="JsonNode"/> 那一支仍是 <c>DeepClone</c>。</b> 它只在"调用方手上已经是一棵树"
    /// 时走（注册表内部偶尔这么用），而那条路上的深度由调用方自己负责；这一支不是程序返回值的通路。
    /// </remarks>
    public static JsonNode? To(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is JsonNode node)
        {
            return node.DeepClone();
        }

        var root = ContainerTo(value);
        if (root is JsonObject or JsonArray)
        {
            FillTo(value, root);
        }

        return root;
    }

    /// <summary>把一棵树序列化成 JSON 文本（诊断与判据用）。</summary>
    /// <param name="node">要序列化的树。</param>
    /// <returns>紧凑 JSON 文本。</returns>
    public static string Text(JsonNode? node) => node?.ToJsonString() ?? "null";

    /// <summary>造一个节点对应的空容器；标量直接换好返回。</summary>
    /// <param name="node">要换向的树。</param>
    /// <returns>空容器，或标量本身。</returns>
    /// <exception cref="InvalidOperationException">不是六种 JSON 节点之一。</exception>
    private static object? ContainerFrom(JsonNode node) => node switch
    {
        JsonObject map => new Dictionary<string, object?>(map.Count, StringComparer.Ordinal),
        JsonArray list => Padded(list.Count),
        JsonValue scalar => ScalarFrom(scalar),
        _ => throw new InvalidOperationException(
            $"not a lossless JSON node: {node.GetType().Name}"),
    };

    /// <summary>把 <paramref name="node"/> 的孩子填进已经造好的容器，用显式栈往下走。</summary>
    /// <param name="node">根节点。</param>
    /// <param name="container">根对应的空容器。</param>
    private static void FillFrom(JsonNode node, object container)
    {
        var pending = new Stack<(JsonNode Node, object Container)>();
        pending.Push((node, container));

        while (pending.Count > 0)
        {
            var (current, target) = pending.Pop();
            if (current is JsonObject map && target is Dictionary<string, object?> copy)
            {
                foreach (var (name, child) in map)
                {
                    var converted = child is null ? null : ContainerFrom(child);
                    copy[name] = converted;
                    if (child is not null && IsContainer(converted))
                    {
                        pending.Push((child, converted!));
                    }
                }

                continue;
            }

            var items = (List<object?>)target;
            var list = (JsonArray)current;
            for (var index = 0; index < list.Count; index += 1)
            {
                var child = list[index];
                var converted = child is null ? null : ContainerFrom(child);
                items[index] = converted;
                if (child is not null && IsContainer(converted))
                {
                    pending.Push((child, converted!));
                }
            }
        }
    }

    /// <summary>造一个值对应的空容器；标量直接换好返回。</summary>
    /// <param name="value">要换向的值。</param>
    /// <returns>空容器，或标量节点。</returns>
    /// <exception cref="InvalidOperationException">值不是无损 JSON。</exception>
    private static JsonNode? ContainerTo(object? value) => value switch
    {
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
        IReadOnlyDictionary<string, object?> => new JsonObject(),
        IEnumerable<object?> => new JsonArray(),
        _ => throw new InvalidOperationException(
            $"not a lossless JSON value: {value!.GetType().Name}"),
    };

    /// <summary>把 <paramref name="value"/> 的孩子填进已经造好的容器，用显式栈往下走。</summary>
    /// <param name="value">根值。</param>
    /// <param name="container">根对应的空容器。</param>
    private static void FillTo(object value, JsonNode container)
    {
        var pending = new Stack<(object Source, JsonNode Target)>();
        pending.Push((value, container));

        while (pending.Count > 0)
        {
            var (source, target) = pending.Pop();
            if (source is IReadOnlyDictionary<string, object?> map && target is JsonObject obj)
            {
                foreach (var (name, child) in map)
                {
                    var converted = child is null ? null : ContainerTo(child);
                    obj[name] = converted;
                    if (IsChild(child))
                    {
                        pending.Push((child!, converted!));
                    }
                }

                continue;
            }

            var array = (JsonArray)target;
            foreach (var child in (IEnumerable<object?>)source)
            {
                var converted = child is null ? null : ContainerTo(child);
                array.Add(converted);
                if (IsChild(child))
                {
                    pending.Push((child!, converted!));
                }
            }
        }
    }

    /// <summary>这个换好的值是不是还需要往里填（对象或数组）。</summary>
    /// <param name="converted">换好的值。</param>
    /// <returns>是容器时为 <see langword="true"/>。</returns>
    private static bool IsContainer(object? converted) =>
        converted is Dictionary<string, object?> or List<object?>;

    /// <summary>这个源值是不是还要往下走（对象或数组）。</summary>
    /// <param name="value">源值。</param>
    /// <returns>是容器时为 <see langword="true"/>。</returns>
    private static bool IsChild(object? value) =>
        value is IReadOnlyDictionary<string, object?> or IEnumerable<object?>;

    /// <summary>造一个已经按元素个数铺满 <see langword="null"/> 的列表（下标赋值不增长）。</summary>
    /// <param name="count">元素个数。</param>
    /// <returns>铺好的列表。</returns>
    private static List<object?> Padded(int count)
    {
        var list = new List<object?>(count);
        for (var index = 0; index < count; index += 1)
        {
            list.Add(null);
        }

        return list;
    }

    private static object? ScalarFrom(JsonValue scalar) => scalar.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => scalar.GetValue<string>(),
        JsonValueKind.Number => NumberFrom(scalar),
        _ => null,
    };

    /// <summary>把一个数字节点读成 CLR 数字，宽度按"能装进 long 就装"。</summary>
    /// <param name="scalar">数字节点。</param>
    /// <returns><see cref="long"/> 或 <see cref="double"/>（<see cref="decimal"/> 原样）。</returns>
    /// <exception cref="InvalidOperationException">不是任何一种已知宽度。</exception>
    /// <remarks>
    /// <para>
    /// <b><c>TryGetValue&lt;T&gt;</c> 只认自己那种宽度，不做数值转换。</b> 一个用
    /// <c>JsonValue.Create(42)</c> 造出来的节点是 <c>int</c> 背书的，问它 <c>TryGetValue&lt;long&gt;</c>
    /// 是 <see langword="false"/>、问 <c>GetValue&lt;double&gt;</c> 直接抛
    /// <c>A value of type 'System.Int32' cannot be converted to type 'System.Double'</c>。
    /// 旧版这里只有 <c>long</c> 与 <c>double</c> 两问，于是**程序返回一个整数就炸**——这条
    /// 一直是潜伏的，直到 §222 的渲染判据第一次让整数穿过这条换向才露出来（`C331`）。
    /// </para>
    /// <para>
    /// <b>宽度顺序是有意的：</b> <c>long</c> → 各种整型（收窄到 <c>long</c>）→ <c>double</c> →
    /// <c>float</c> → <c>decimal</c> → <c>JsonElement</c>（解析出来的那种背书）。
    /// <c>ulong</c> 超出 <see cref="long.MaxValue"/> 时退成 <c>double</c>——上游的 number 本来就是
    /// IEEE754 双精度，退成 double 与它的语义一致。
    /// </para>
    /// </remarks>
    private static object NumberFrom(JsonValue scalar)
    {
        if (scalar.TryGetValue<long>(out var wide))
        {
            return wide;
        }

        if (scalar.TryGetValue<int>(out var narrow))
        {
            return (long)narrow;
        }

        if (scalar.TryGetValue<short>(out var small))
        {
            return (long)small;
        }

        if (scalar.TryGetValue<byte>(out var tiny))
        {
            return (long)tiny;
        }

        if (scalar.TryGetValue<sbyte>(out var signedByte))
        {
            return (long)signedByte;
        }

        if (scalar.TryGetValue<uint>(out var unsigned))
        {
            return (long)unsigned;
        }

        if (scalar.TryGetValue<ushort>(out var unsignedShort))
        {
            return (long)unsignedShort;
        }

        if (scalar.TryGetValue<ulong>(out var unsignedWide))
        {
            return unsignedWide <= long.MaxValue ? (long)unsignedWide : (double)unsignedWide;
        }

        if (scalar.TryGetValue<double>(out var real))
        {
            return real;
        }

        if (scalar.TryGetValue<float>(out var single))
        {
            return (double)single;
        }

        if (scalar.TryGetValue<decimal>(out var precise))
        {
            return precise;
        }

        if (scalar.TryGetValue<JsonElement>(out var element))
        {
            return NumberFromElement(element);
        }

        throw new InvalidOperationException("not a lossless JSON number");
    }

    /// <summary><see cref="JsonElement"/> 背书的数字（<c>JsonNode.Parse</c> 造出来的那种）。</summary>
    /// <param name="element">元素。</param>
    /// <returns><see cref="long"/> 或 <see cref="double"/>。</returns>
    /// <exception cref="InvalidOperationException">元素不是数字。</exception>
    private static object NumberFromElement(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number
            ? element.TryGetInt64(out var integer) ? integer : element.GetDouble()
            : throw new InvalidOperationException("not a lossless JSON number");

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
