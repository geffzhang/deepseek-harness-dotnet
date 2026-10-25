namespace Dsh.Session.Json;

using System.Collections;
using System.Globalization;
using System.Text.Json;
using Dsh.Session.Format;

/// <summary>把"运行时的任意 CLR 值"转成格式层的值模型（上游 <c>snapshotJsonValue</c> 的判据面）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要它。</b> 会话事件里有几个字段的类型是 <see cref="object"/>——它们的形状由
/// 生产者决定，核心不解释：<see cref="Dsh.Session.ToolResultEvent.Meta"/>（工具私有的展示载荷）、
/// <see cref="Dsh.Session.UnknownSessionEvent.Data"/>（插件事件载荷）、
/// <see cref="Dsh.Ai.ModelMessageSource.ReplayState"/> 与
/// <see cref="Dsh.Ai.ReplayEnvelope"/>{Response,Blocks}（适配器私有重放状态）、
/// <see cref="Dsh.Ai.ToolSchema.Parameters"/>（JSON Schema）。
/// 格式层只认 <see cref="SessionJsonValue"/>，所以这一转换是桥的一部分。
/// </para>
/// <para>
/// <b>判据与 <see cref="Dsh.Ai.ContainerJson"/> 刻意不同，两处都对。</b>
/// 那边是**出站**（把工具参数写成 provider 请求里的 JSON），所以非有限浮点写成
/// <c>null</c>——JS 的 <c>JSON.stringify(NaN)</c> 就是那样，而"因为一个 NaN 让整条请求失败"
/// 是上游明确不要的行为。这边是**落盘**，判据来自上游 <c>walkJsonValue</c>：
/// 非有限浮点与 <c>-0</c> 一律**拒绝**（<c>Number.isFinite(current) || Object.is(current, -0)</c>
/// 那一行），因为日志是事实来源，把 NaN 悄悄写成 null 之后没有第二处能发现它被换过。
/// </para>
/// <para>
/// <b>它同时是 <c>EventLossless</c> 七条通道的机检入口。</b> h0b 那份手写清单
/// （<see cref="Dsh.Session.Persistence"/>.EventLossless）只能穷举"哪些字段可能装怪东西"，
/// 完备性靠论证；这里每一个值都真的走一遍转换，装不下的当场抛。
/// </para>
/// </remarks>
internal static class ClrJson
{
    /// <summary>嵌套深度上限。</summary>
    /// <remarks>
    /// 与上游 <c>walkJsonValue</c> 一样用显式上限而不是靠栈：循环引用的输入递归下去
    /// 就是 <see cref="StackOverflowException"/>，而 .NET 里那个异常**不可捕获**，
    /// 进程直接死。64 层远超任何真实的重放状态或工具载荷。
    /// </remarks>
    internal const int MaxDepth = 64;

    /// <summary>JS 能精确表示的整数上限（<c>Number.MAX_SAFE_INTEGER</c>）。</summary>
    private const long MaxSafeInteger = (1L << 53) - 1;

    /// <summary>转换一个值。</summary>
    /// <param name="value">CLR 值（可以是 <see langword="null"/>）。</param>
    /// <returns>值模型里的等价物。</returns>
    /// <exception cref="SessionFormatException">这个值不是无损 JSON。</exception>
    internal static SessionJsonValue ToJson(object? value) =>
        Convert(value, depth: 0, ancestors: []);

    private static SessionJsonValue Convert(object? value, int depth, HashSet<object> ancestors)
    {
        if (depth > MaxDepth)
        {
            throw NotLossless("nesting exceeds the depth limit");
        }

        switch (value)
        {
            case null:
                return SessionJsonNull.Instance;

            // 已经是值模型的值原样通过。桥自己拼出来的载荷（比如 ReplayEnvelope 里的嵌套
            // 对象）如果已经在这一侧，就没有必要再"转换"一次——它本来就是转换的产物。
            case SessionJsonValue json:
                return json;

            case string text:
                return new SessionJsonString(text);

            case bool flag:
                return SessionJsonBoolean.Of(flag);

            case JsonElement element:
                return FromJsonElement(element, depth, ancestors);

            case sbyte or byte or short or ushort or int or uint:
                return SessionJsonNumber.Of(System.Convert.ToInt64(value, CultureInfo.InvariantCulture));

            case long wide:
                return Integer(wide);

            case ulong wider:
                return wider > MaxSafeInteger
                    ? throw NotLossless($"integer {wider} exceeds the safe-integer range")
                    : SessionJsonNumber.Of((long)wider);

            case float single:
                return NonInteger(single);

            case double number:
                return NonInteger(number);

            // decimal 在 JS 里没有对应物，而 decimal → double 不保证无损。
            // 上游的工具载荷里不可能出现它（生产者是 TS），所以拒绝是忠实的，
            // 悄悄转成 double 才是"看起来能跑但换过值"。
            case decimal:
                throw NotLossless("decimal has no lossless JavaScript counterpart");

            default:
                break;
        }

        var isReference = !value.GetType().IsValueType;
        if (isReference && !ancestors.Add(value))
        {
            throw NotLossless("cycle detected");
        }

        try
        {
            return value switch
            {
                IDictionary<string, object?> map => FromMap(map, depth, ancestors),
                IReadOnlyDictionary<string, object?> readOnly => FromMap(readOnly, depth, ancestors),
                _ => FromSequence(value, depth, ancestors),
            };
        }
        finally
        {
            if (isReference)
            {
                ancestors.Remove(value);
            }
        }
    }

    private static SessionJsonValue Integer(long value) =>
        value > MaxSafeInteger || value < -MaxSafeInteger
            ? throw NotLossless($"integer {value} exceeds the safe-integer range")
            : SessionJsonNumber.Of(value);

    /// <summary>浮点数的判据：非有限与 <c>-0</c> 都拒绝。</summary>
    /// <remarks>
    /// <b><c>-0</c> 与 <c>0</c> 在 JSON 文本里是同一个字节，但它们不是同一个值。</b>
    /// 上游 <c>walkJsonValue</c> 明确拒它（<c>Object.is(current, -0)</c>），
    /// 本仓的 <see cref="SessionJsonNumber.Of(double)"/> 同样拒——把这一条放在
    /// **转换**这一层，是因为"从 CLR 值过来"与"从文本解析过来"是两条不同的入口。
    /// </remarks>
    private static SessionJsonValue NonInteger(double value)
    {
        if (!double.IsFinite(value))
        {
            throw NotLossless("non-finite number");
        }

        return value == 0 && double.IsNegative(value)
            ? throw NotLossless("negative zero")
            : SessionJsonNumber.Of(value);
    }

    private static SessionJsonValue FromMap(
        IEnumerable<KeyValuePair<string, object?>> map,
        int depth,
        HashSet<object> ancestors)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>();
        foreach (var pair in map)
        {
            if (pair.Key is null)
            {
                throw NotLossless("object key is null");
            }

            entries.Add(new(pair.Key, Convert(pair.Value, depth + 1, ancestors)));
        }

        return new SessionJsonObject(entries);
    }

    private static SessionJsonValue FromSequence(object value, int depth, HashSet<object> ancestors)
    {
        if (value is not IEnumerable sequence)
        {
            throw NotLossless($"unsupported type {value.GetType().FullName ?? value.GetType().Name}");
        }

        var items = new List<SessionJsonValue>();
        foreach (var item in sequence)
        {
            items.Add(Convert(item, depth + 1, ancestors));
        }

        return new SessionJsonArray(items);
    }

    private static SessionJsonValue FromJsonElement(
        JsonElement element,
        int depth,
        HashSet<object> ancestors) => element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => SessionJsonNull.Instance,
            JsonValueKind.True => SessionJsonBoolean.True,
            JsonValueKind.False => SessionJsonBoolean.False,
            JsonValueKind.String => new SessionJsonString(element.GetString()!),
            JsonValueKind.Number => NonInteger(element.GetDouble()),
            JsonValueKind.Array => FromJsonArray(element, depth, ancestors),
            JsonValueKind.Object => FromJsonObject(element, depth, ancestors),

            // 走到这里说明 Text 之类的新 kind 出现了；拒绝比猜一个形状好。
            _ => throw NotLossless($"unsupported JsonElement kind {element.ValueKind}"),
        };

    private static SessionJsonValue FromJsonArray(
        JsonElement element,
        int depth,
        HashSet<object> ancestors)
    {
        var items = new List<SessionJsonValue>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            items.Add(FromJsonElement(item, depth + 1, ancestors));
        }

        return new SessionJsonArray(items);
    }

    private static SessionJsonValue FromJsonObject(
        JsonElement element,
        int depth,
        HashSet<object> ancestors)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>();
        foreach (var property in element.EnumerateObject())
        {
            entries.Add(new(property.Name, FromJsonElement(property.Value, depth + 1, ancestors)));
        }

        return new SessionJsonObject(entries);
    }

    private static SessionFormatException NotLossless(string reason) =>
        new($"Session value is not lossless JSON: {reason}");
}
