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
    /// <summary>JS 能精确表示的整数上限（<c>Number.MAX_SAFE_INTEGER</c>）。</summary>
    private const long MaxSafeInteger = (1L << 53) - 1;

    /// <summary>转换一个值。</summary>
    /// <param name="value">CLR 值（可以是 <see langword="null"/>）。</param>
    /// <returns>值模型里的等价物。</returns>
    /// <exception cref="SessionFormatException">这个值不是无损 JSON。</exception>
    /// <remarks>
    /// <para>
    /// <b>显式栈，深度不是判据（§224）。</b> 这里此前是递归 ＋ <c>MaxDepth = 64</c>，
    /// 注释还写着"与上游 <c>walkJsonValue</c> 一样用显式上限"——**那句是错的**：上游
    /// <c>walkJsonValue</c> 走的是显式任务栈，**没有**深度上限，深度的代价是堆上的任务数。
    /// 上限是本仓自己加的，代价是"5,000 层的合法参数被拒"，而拒绝发生在写日志那一刻。
    /// 现在与上游同形：环靠祖先集合拒，深度不设限。
    /// </para>
    /// <para>
    /// <b>与 <c>JsonSerializable.Copy</c> 的差别只在目的地。</b> 那边的目的地是可变的
    /// 字典/列表，所以父容器造出来就能挂上去、孩子到了往里写；这边的目的地是**不可变**的
    /// <see cref="SessionJsonObject"/>／<see cref="SessionJsonArray"/>，只能等孩子全部到齐再造
    /// 父容器——于是用"帧栈 ＋ 完成值"的底向上装配（与 <see cref="SessionJsonText"/> 的读取
    /// 同一形状）。
    /// </para>
    /// </remarks>
    internal static SessionJsonValue ToJson(object? value)
    {
        var ancestors = new HashSet<object>();
        var frames = new Stack<Frame>();
        object? pending = value;
        var visiting = true;
        SessionJsonValue? completed = null;

        while (true)
        {
            if (completed is not null)
            {
                if (frames.Count == 0)
                {
                    return completed;
                }

                frames.Peek().Accept(completed);
                completed = null;
            }

            if (!visiting)
            {
                if (frames.Peek().MoveNext(out var child))
                {
                    pending = child;
                    visiting = true;
                    continue;
                }

                completed = frames.Pop().Finish(ancestors);
                continue;
            }

            visiting = false;

            if (TryScalar(pending, out var scalar))
            {
                completed = scalar;
                continue;
            }

            var type = pending!.GetType();
            var isReference = !type.IsValueType;
            if (isReference && !ancestors.Add(pending))
            {
                throw NotLossless("cycle detected");
            }

            frames.Push(Start(pending, isReference ? pending : null));
        }
    }

    /// <summary>标量那一支：认得出来就给值，认不出来就交给容器那一支。</summary>
    /// <param name="value">当前值。</param>
    /// <param name="scalar">转换结果（返回 <see langword="false"/> 时无意义）。</param>
    /// <returns>这个值是不是标量。</returns>
    /// <exception cref="SessionFormatException">是需要拒绝的标量（非有限、<c>-0</c>、非安全整数、decimal）。</exception>
    private static bool TryScalar(object? value, out SessionJsonValue? scalar)
    {
        switch (value)
        {
            case null:
                scalar = SessionJsonNull.Instance;
                return true;

            // 已经是值模型的值原样通过。桥自己拼出来的载荷（比如 ReplayEnvelope 里的嵌套
            // 对象）如果已经在这一侧，就没有必要再"转换"一次——它本来就是转换的产物。
            case SessionJsonValue json:
                scalar = json;
                return true;

            case string text:
                scalar = new SessionJsonString(text);
                return true;

            case bool flag:
                scalar = SessionJsonBoolean.Of(flag);
                return true;

            case JsonElement element:
                return TryScalarElement(element, out scalar);

            case sbyte or byte or short or ushort or int or uint:
                scalar = SessionJsonNumber.Of(System.Convert.ToInt64(value, CultureInfo.InvariantCulture));
                return true;

            case long wide:
                scalar = Integer(wide);
                return true;

            case ulong wider:
                scalar = wider > MaxSafeInteger
                    ? throw NotLossless($"integer {wider} exceeds the safe-integer range")
                    : SessionJsonNumber.Of((long)wider);
                return true;

            case float single:
                scalar = NonInteger(single);
                return true;

            case double number:
                scalar = NonInteger(number);
                return true;

            // decimal 在 JS 里没有对应物，而 decimal → double 不保证无损。
            // 上游的工具载荷里不可能出现它（生产者是 TS），所以拒绝是忠实的，
            // 悄悄转成 double 才是"看起来能跑但换过值"。
            case decimal:
                throw NotLossless("decimal has no lossless JavaScript counterpart");

            default:
                scalar = null;
                return false;
        }
    }

    private static bool TryScalarElement(JsonElement element, out SessionJsonValue? scalar)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                scalar = SessionJsonNull.Instance;
                return true;
            case JsonValueKind.True:
                scalar = SessionJsonBoolean.True;
                return true;
            case JsonValueKind.False:
                scalar = SessionJsonBoolean.False;
                return true;
            case JsonValueKind.String:
                scalar = new SessionJsonString(element.GetString()!);
                return true;
            case JsonValueKind.Number:
                scalar = NonInteger(element.GetDouble());
                return true;
            case JsonValueKind.Array or JsonValueKind.Object:
                scalar = null;
                return false;

            // 走到这里说明 Text 之类的新 kind 出现了；拒绝比猜一个形状好。
            default:
                throw NotLossless($"unsupported JsonElement kind {element.ValueKind}");
        }
    }

    /// <summary>一个正在装配的容器：孩子还没到齐，所以它还不能造出来。</summary>
    /// <remarks>
    /// <b>它同时是祖先集合的维护点。</b> 容器在 <see cref="ToJson"/> 里入集合、在
    /// <see cref="Finish"/> 里出集合——也就是"只有当前路径上的容器才是祖先"，
    /// 一个已经装配完的兄弟不会把别人的后代判成环。
    /// </remarks>
    private sealed class Frame
    {
        private readonly IEnumerator<(string? Key, object? Value)> _source;
        private readonly List<KeyValuePair<string, SessionJsonValue>>? _entries;
        private readonly List<SessionJsonValue>? _items;
        private readonly object? _owner;
        private string? _key;

        internal Frame(IEnumerator<(string? Key, object? Value)> source, bool isMap, object? owner)
        {
            _source = source;
            _owner = owner;
            if (isMap)
            {
                _entries = [];
            }
            else
            {
                _items = [];
            }
        }

        /// <summary>下一个孩子。</summary>
        /// <param name="child">那个孩子；没有更多时为 <see langword="null"/>。</param>
        /// <returns>还有孩子则为 <see langword="true"/>。</returns>
        internal bool MoveNext(out object? child)
        {
            if (_source.MoveNext())
            {
                _key = _source.Current.Key;
                child = _source.Current.Value;
                return true;
            }

            child = null;
            return false;
        }

        /// <summary>收下一个已经装配完的孩子。</summary>
        /// <param name="value">那个孩子。</param>
        /// <exception cref="SessionFormatException">这是一张映射，而当前成员没有字符串键。</exception>
        internal void Accept(SessionJsonValue value)
        {
            if (_entries is null)
            {
                _items!.Add(value);
                return;
            }

            if (_key is null)
            {
                throw NotLossless("object key is null");
            }

            _entries.Add(new KeyValuePair<string, SessionJsonValue>(_key, value));
        }

        /// <summary>孩子到齐了：造出这个容器，并退出祖先集合。</summary>
        /// <param name="ancestors">祖先集合。</param>
        /// <returns>造好的容器。</returns>
        internal SessionJsonValue Finish(HashSet<object> ancestors)
        {
            if (_owner is not null)
            {
                _ = ancestors.Remove(_owner);
            }

            return _entries is null
                ? new SessionJsonArray(_items!)
                : new SessionJsonObject(_entries);
        }
    }

    private static Frame Start(object source, object? owner) => source switch
    {
        IDictionary<string, object?> map => new Frame(Map(map), isMap: true, owner),
        IReadOnlyDictionary<string, object?> readOnly => new Frame(Map(readOnly), isMap: true, owner),
        JsonElement element when element.ValueKind == JsonValueKind.Array =>
            new Frame(Elements(element), isMap: false, owner),
        JsonElement element when element.ValueKind == JsonValueKind.Object =>
            new Frame(Properties(element), isMap: true, owner),
        IEnumerable sequence => new Frame(Items(sequence), isMap: false, owner),
        _ => throw NotLossless(
            $"unsupported type {source.GetType().FullName ?? source.GetType().Name}"),
    };

    private static IEnumerator<(string? Key, object? Value)> Map(
        IEnumerable<KeyValuePair<string, object?>> map)
    {
        foreach (var pair in map)
        {
            yield return (pair.Key, pair.Value);
        }
    }

    private static IEnumerator<(string? Key, object? Value)> Elements(JsonElement element)
    {
        foreach (var item in element.EnumerateArray())
        {
            yield return (null, item);
        }
    }

    private static IEnumerator<(string? Key, object? Value)> Properties(JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            yield return (property.Name, property.Value);
        }
    }

    private static IEnumerator<(string? Key, object? Value)> Items(IEnumerable sequence)
    {
        foreach (var item in sequence)
        {
            yield return (null, item);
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

    private static SessionFormatException NotLossless(string reason) =>
        new($"Session value is not lossless JSON: {reason}");
}
