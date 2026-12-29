using System.Text.Json.Nodes;
using Dsh.Ptc.Runtime;

namespace Dsh.Tools;

/// <summary>
/// 一次运行的合并外层输出账本（上游 <c>ptc-runtime-node/src/output-ledger.ts</c> 的
/// <c>OutputLedger</c>）；绑定值从不进入它。
/// </summary>
/// <remarks>
/// <b>⚠️ 账本记的是"整个 <c>logs</c> 数组的 JSON 序列化字节"。</b> 起点是 2（<c>[]</c> 的两个字符），
/// 每接纳一条要先算分隔逗号（第一条不算）。所以判据里 20 字节的预算下，
/// <c>first</c>/<c>second</c> 进得去、<c>third</c> 进不去。
/// <para>
/// <b>⚠️ 超限时不是简单截断，而是"换一条更能说明问题的诊断"。</b> 先给固定诊断串留出空间
/// （ASCII，所以每字符 1 字节＋引号），再把剩余预算按"能整条放就整条放、放不下就截前缀、
/// 截不出东西就停"的贪心填日志——这样用户至少看得到"超出上限"以及尽量多的输出。
/// </para>
/// <para>
/// <b>⚠️ 完成值单独占预算。</b> <c>success</c> 时如果值本身塞不进剩余预算，整个结果降级成
/// output-limit 而不是丢掉值——悄悄丢值会让模型以为程序没返回东西。
/// </para>
/// <para>
/// <b>形状差：<c>value !== undefined</c> → <c>ValuePresent</c>。</b> 本仓 <c>PtcRunResult.Value</c>
/// 是 <c>JsonNode?</c>，JSON null 与"没有值"落到同一个 <see langword="null"/> 上；宿主适配器用
/// <c>ValuePresent</c> 显式表态（见 <c>PtcTypes.cs</c> §361/C332）。本账本对外接
/// <see cref="PtcJsonValue"/>（与 §527 的计量器同族），由调用方在边界转换。
/// </para>
/// </remarks>
public sealed class OutputLedger
{
    private readonly int _maxBytes;
    private readonly string? _overflowMessage;
    private int _bytes = 2; // 空 logs 数组的 JSON 序列化：[]
    private int _entries;

    /// <summary>创建账本。</summary>
    /// <param name="maxBytes">外层输出的硬上限（字节）。</param>
    /// <param name="overflowMessage">自定义超限诊断；缺省用 <c>outer output exceeded N bytes</c>。</param>
    public OutputLedger(int maxBytes, string? overflowMessage = null)
    {
        _maxBytes = maxBytes;
        _overflowMessage = overflowMessage;
    }

    /// <summary>接纳一条精确日志；跨过硬上限时返回 <see langword="false"/>。</summary>
    public bool Admit(string text, List<string> sink)
    {
        var separatorBytes = _entries > 0 ? 1 : 0;
        var stringBytes = JsonByteMeter.StringBytesUpTo(text, _maxBytes - _bytes - separatorBytes);
        if (stringBytes is null) return false;
        _bytes += stringBytes.Value + separatorBytes;
        _entries += 1;
        sink.Add(text);
        return true;
    }

    /// <summary>把一次成功（无值或 JSON 值）定稿到合并上限下。</summary>
    /// <param name="logs">已接纳入账的日志。</param>
    /// <param name="value">完成值；<see langword="null"/> 表示没有值。</param>
    public PtcRunResult Success(IReadOnlyList<string> logs, JsonNode? value = null)
    {
        if (value is not null
            && JsonByteMeter.ValueBytesUpTo(FromJsonNode(value), _maxBytes - _bytes) is null)
        {
            return Limit(logs);
        }

        return new PtcRunResult(
            logs,
            Value: value,
            ValuePresent: value is null ? null : true);
    }

    /// <summary>
    /// 把带显式「有值」标记的完成值定稿到合并上限下（上游 <c>output.success(logs, value)</c> 的
    /// <c>value !== undefined</c> 语义）。JSON <c>null</c> 也是一个完成值，按 4 字节计入预算，
    /// 不能再被 <see cref="JsonNode"/> 的「JSON null ↔ 无值」二义吞掉。
    /// </summary>
    public PtcRunResult Success(IReadOnlyList<string> logs, PtcJsonValue? value, bool valuePresent)
    {
        if (valuePresent && value is not null &&
            JsonByteMeter.ValueBytesUpTo(value, _maxBytes - _bytes) is null)
        {
            return Limit(logs);
        }

        return new PtcRunResult(
            logs,
            value is null ? null : ToJsonNode(value),
            ValuePresent: valuePresent && value is not null ? true : null);
    }

    /// <summary>把失败诊断定稿；合并字节超上限时 output-limit 优先。</summary>
    public PtcRunResult Failure(IReadOnlyList<string> logs, PtcRunFailure error)
    {
        if (JsonByteMeter.StringBytesUpTo(error.Message, _maxBytes - _bytes) is null)
        {
            return Limit(logs);
        }

        return new PtcRunResult(logs, Error: error);
    }

    /// <summary>构造显式的 output-limit 失败，同时保留最终日志中能装下的前缀。</summary>
    public PtcRunResult Limit(IReadOnlyList<string> logs)
    {
        var fullMessage = _overflowMessage ?? $"outer output exceeded {_maxBytes} bytes";
        // 固定诊断是 ASCII：每个字符 1 字节，加两侧引号。
        var messageBytes = fullMessage.Length + 2;
        var retained = new List<string>();
        var retainedBytes = 2;
        var logBudget = _maxBytes - messageBytes;
        foreach (var text in logs)
        {
            var separatorBytes = retained.Count > 0 ? 1 : 0;
            var availableBytes = logBudget - retainedBytes - separatorBytes;
            var stringBytes = JsonByteMeter.StringBytesUpTo(text, availableBytes);
            if (stringBytes is not null)
            {
                retained.Add(text);
                retainedBytes += stringBytes.Value + separatorBytes;
                continue;
            }

            var prefix = JsonByteMeter.TruncateStringBytes(text, availableBytes);
            if (prefix.Length > 0)
            {
                var prefixBytes = JsonByteMeter.StringBytesUpTo(prefix, availableBytes);
                if (prefixBytes is null)
                {
                    throw new InvalidOperationException("output ledger produced an oversized log prefix");
                }

                retained.Add(prefix);
                retainedBytes += prefixBytes.Value + separatorBytes;
            }

            break;
        }

        var availableMessageBytes = _maxBytes - retainedBytes;
        var message = JsonByteMeter.TruncateStringBytes(fullMessage, availableMessageBytes);
        return new PtcRunResult(retained, Error: new PtcRunFailure(PtcFailureKind.OutputLimit, message));
    }

    private static JsonNode? ToJsonNode(PtcJsonValue value) =>
        JsonNode.Parse(PtcJsonValueBytes.Serialize(value));

    /// <summary>
    /// 把 <see cref="JsonNode"/> 无损转成 <see cref="PtcJsonValue"/>（供调用方在边界使用）。
    /// </summary>
    /// <param name="node">要转换的 JSON 节点；<see langword="null"/> 表示 JSON null。</param>
    public static PtcJsonValue FromJsonNode(JsonNode? node)
    {
        if (node is null) return new PtcJsonNull();
        return node switch
        {
            JsonObject obj => new PtcJsonObject(obj.ToDictionary(
                pair => pair.Key,
                pair => FromJsonNode(pair.Value),
                StringComparer.Ordinal)),
            JsonArray array => new PtcJsonArray(array.Select(FromJsonNode).ToArray()),
            JsonValue value => FromJsonValue(value),
            _ => throw new InvalidOperationException($"unsupported JSON node: {node.GetType().Name}"),
        };
    }

    private static PtcJsonValue FromJsonValue(JsonValue value)
    {
        // JsonValue 底层可能是 JsonElement（来自 Parse）或原始 CLR 值；两种都要吃得下。
        if (value.TryGetValue<System.Text.Json.JsonElement>(out var element))
        {
            return element.ValueKind switch
            {
                System.Text.Json.JsonValueKind.True => new PtcJsonBool(true),
                System.Text.Json.JsonValueKind.False => new PtcJsonBool(false),
                System.Text.Json.JsonValueKind.String => new PtcJsonString(element.GetString()!),
                System.Text.Json.JsonValueKind.Number => LosslessNumber(element.GetDouble()),
                System.Text.Json.JsonValueKind.Null => new PtcJsonNull(),
                _ => throw new InvalidOperationException($"unsupported JSON element: {element.ValueKind}"),
            };
        }

        if (value.TryGetValue<bool>(out var boolean)) return new PtcJsonBool(boolean);
        if (value.TryGetValue<string>(out var text)) return new PtcJsonString(text);
        if (value.TryGetValue<double>(out var number)) return LosslessNumber(number);
        if (value.TryGetValue<int>(out var integer)) return new PtcJsonNumber(integer);
        if (value.TryGetValue<long>(out var longInteger)) return new PtcJsonNumber(longInteger);
        throw new InvalidOperationException("unsupported JSON scalar");
    }

    /// <summary>把 JSON 数字落成无损 <see cref="PtcJsonNumber"/>；<c>-0</c> 与非有限数不合法。</summary>
    private static PtcJsonNumber LosslessNumber(double value) =>
        LosslessJsonNumber.IsValid(value)
            ? new PtcJsonNumber(value)
            : throw new ArgumentException("not a lossless JSON number", nameof(value));
}
