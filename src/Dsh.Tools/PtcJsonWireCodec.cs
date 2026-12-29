namespace Dsh.Tools;

/// <summary>
/// 进程控制通道的扁平前序 JSON 线格式（上游
/// <c>ptc-runtime-node/src/json-wire.ts</c> 的 <c>encodePtcJsonWire</c>／<c>decodePtcJsonWire</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>容器标记 + 标量叶子共用一层扁平 token 数组。</b> 数组写成
/// <c>{"kind":"array","length":n}</c>，对象写成 <c>{"kind":"object","keys":[...]}</c>，
/// 随后按前序依次放 value；因此 JSON 序列化不会随应用层的嵌套深度递归，
/// 5000 层嵌套也只产生 5001 个 token，编解码均用显式栈/帧迭代完成。
/// </para>
/// <para>
/// <b>宿主把程序发来的 wire 当敌意流量校验。</b> 只接受稠密 token 数组、有限且非 <c>-0</c>
/// 的数字、恰好两个字段的容器标记、安全非负整数长度、唯一字符串键，且容器声明的
/// 子项数不得超过剩余 token 数；任何不完整、多余、畸形或带额外字段的流量都解码成
/// <see langword="null"/>（对应上游 <c>undefined</c>），不抛给调用方。
/// </para>
/// <para>
/// <b>形状差：不校验 JS realm 原型链与 getter。</b> 上游 <c>snapshotPtcJsonValue</c> 捕获
/// intrinsics 以防御模型篡改 <c>Array.prototype</c>／<c>Object.prototype</c> 与访问器属性；
/// C# 的 <see cref="PtcJsonValue"/> 已是不可变封闭形态，这些 JS 专属判据在 C# 侧无对应，
/// 本类只落线格式编解码与敌意 wire 校验。
/// </para>
/// </remarks>
public static class PtcJsonWireCodec
{
    /// <summary>把无损 JSON 值展平成前序 token 列表；遇到 <see cref="PtcJsonUndefined"/> 或非有限数抛异常。</summary>
    public static IReadOnlyList<PtcJsonValue> Encode(PtcJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var wire = new List<PtcJsonValue>();
        var pending = new Stack<PtcJsonValue>();
        pending.Push(value);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            switch (current)
            {
                case PtcJsonNull or PtcJsonBool or PtcJsonString:
                    wire.Add(current);
                    break;
                case PtcJsonNumber number:
                    if (!double.IsFinite(number.Value))
                    {
                        throw new ArgumentException("cannot encode a non-finite JSON number", nameof(value));
                    }
                    if (number.Value == 0 && double.IsNegative(number.Value))
                    {
                        throw new ArgumentException("cannot encode a negative-zero JSON number", nameof(value));
                    }
                    wire.Add(current);
                    break;
                case PtcJsonArray array:
                    wire.Add(Object(("kind", new PtcJsonString("array")),
                        ("length", new PtcJsonNumber(array.Items.Count))));
                    for (var index = array.Items.Count - 1; index >= 0; index--)
                    {
                        if (array.Items[index] is PtcJsonUndefined)
                        {
                            throw new ArgumentException("cannot encode a sparse JSON array", nameof(value));
                        }
                        pending.Push(array.Items[index]);
                    }
                    break;
                case PtcJsonObject obj:
                    var keys = new PtcJsonValue[obj.Entries.Count];
                    var keyIndex = 0;
                    foreach (var (key, item) in obj.Entries)
                    {
                        if (item is PtcJsonUndefined)
                        {
                            throw new ArgumentException("cannot encode an undefined JSON object property", nameof(value));
                        }
                        keys[keyIndex++] = new PtcJsonString(key);
                    }
                    wire.Add(Object(("kind", new PtcJsonString("object")),
                        ("keys", new PtcJsonArray(keys))));
                    foreach (var item in obj.Entries.Values.Reverse()) pending.Push(item);
                    break;
                default:
                    throw new ArgumentException($"cannot encode {current.GetType().Name}", nameof(value));
            }
        }

        return wire;
    }

    /// <summary>从敌意 wire 重建无损 JSON 值；畸形或不完整返回 <see langword="null"/>。</summary>
    public static PtcJsonValue? Decode(PtcJsonValue? input) =>
        input is PtcJsonArray array ? DecodeTokens(array.Items) : null;

    /// <summary>从已解析的 token 列表重建无损 JSON 值；畸形或不完整返回 <see langword="null"/>。</summary>
    public static PtcJsonValue? DecodeTokens(IReadOnlyList<PtcJsonValue>? wire)
    {
        if (wire is null || wire.Count == 0) return null;
        var frames = new Stack<DecodeFrame>();
        PtcJsonValue? root = null;
        var rootAssigned = false;

        bool Attach(PtcJsonValue item)
        {
            if (frames.Count == 0)
            {
                if (rootAssigned) return false;
                root = item;
                rootAssigned = true;
                return true;
            }

            var parent = frames.Peek();
            if (parent.Index >= parent.Length) return false;
            var keys = parent.Keys;
            if (keys is null)
            {
                parent.Items!.Add(item);
            }
            else
            {
                parent.Entries![keys[parent.Index]] = item;
            }
            parent.Index += 1;
            while (frames.Count > 0 && frames.Peek().Index >= frames.Peek().Length) frames.Pop();
            return true;
        }

        for (var index = 0; index < wire.Count; index++)
        {
            var token = wire[index];
            PtcJsonValue value;
            DecodeFrame? frame = null;
            switch (token)
            {
                case PtcJsonNull or PtcJsonBool or PtcJsonString:
                    value = token;
                    break;
                case PtcJsonNumber number:
                    if (!LosslessJsonNumber.IsValid(number.Value)) return null;
                    value = token;
                    break;
                case PtcJsonObject marker:
                    if (!TryParseMarker(marker, out var length, out var keys)) return null;
                    var remaining = wire.Count - index - 1;
                    if (length > remaining) return null;
                    if (keys is null)
                    {
                        var items = new List<PtcJsonValue>(length);
                        value = new PtcJsonArray(items);
                        if (length > 0) frame = new DecodeFrame(items, null, length);
                    }
                    else
                    {
                        if (keys.Count > remaining) return null;
                        var entries = new Dictionary<string, PtcJsonValue>(keys.Count, StringComparer.Ordinal);
                        value = new PtcJsonObject(entries);
                        if (keys.Count > 0) frame = new DecodeFrame(null, entries, keys.Count, keys);
                    }
                    break;
                default:
                    return null;
            }

            if (!Attach(value)) return null;
            if (frame is not null) frames.Push(frame);
        }

        return frames.Count == 0 ? root : null;
    }

    private static bool TryParseMarker(
        PtcJsonObject marker,
        out int length,
        out IReadOnlyList<string>? keys)
    {
        length = 0;
        keys = null;
        if (marker.Entries.Count != 2 ||
            !marker.Entries.TryGetValue("kind", out var kindValue) ||
            kindValue is not PtcJsonString kind)
        {
            return false;
        }

        if (kind.Value == "array")
        {
            if (!marker.Entries.TryGetValue("length", out var lengthValue) ||
                lengthValue is not PtcJsonNumber { Value: var number } ||
                !IsSafeNonNegativeInteger(number))
            {
                return false;
            }
            length = (int)number;
            return true;
        }

        if (kind.Value == "object")
        {
            if (!marker.Entries.TryGetValue("keys", out var keysValue) ||
                keysValue is not PtcJsonArray { Items: { } items })
            {
                return false;
            }
            var names = new List<string>(items.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item is not PtcJsonString name || !seen.Add(name.Value)) return false;
                names.Add(name.Value);
            }
            length = names.Count;
            keys = names;
            return true;
        }

        return false;
    }

    private static bool IsSafeNonNegativeInteger(double value) =>
        double.IsFinite(value) && value >= 0 && value == Math.Floor(value) &&
        value <= int.MaxValue && value <= 9_007_199_254_740_991d;

    private static PtcJsonObject Object(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private sealed class DecodeFrame(
        List<PtcJsonValue>? items,
        Dictionary<string, PtcJsonValue>? entries,
        int length,
        IReadOnlyList<string>? keys = null)
    {
        public List<PtcJsonValue>? Items { get; } = items;

        public Dictionary<string, PtcJsonValue>? Entries { get; } = entries;

        public IReadOnlyList<string>? Keys { get; } = keys;

        public int Length { get; } = length;

        public int Index { get; set; }
    }
}
