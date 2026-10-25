namespace Dsh.TestSupport.Fixtures;

using Dsh.TestSupport.Json;
using Dsh.TestSupport.Normalization;

/// <summary>
/// 把持久化的压缩流展开成逐 delta 的 chunk 序列。
/// </summary>
/// <remarks>
/// <para>
/// 移植自 <c>packages/llm/llm/src/assistant-stream.ts</c> 的 <c>expandAssistantStream</c>。
/// 这是整套回放里唯一"必须逐字节正确"的逆运算：写侧 <c>AssistantStreamAccumulator</c>
/// 把连续 delta 压成 <c>{time0, index, dt[], texts[]}</c>，读侧要能还原成原来那一串 chunk。
/// 压错一处，回放出来的流就与录制不同——而流不同，token 计数、截断判定、工具参数解析全都会跟着偏。
/// </para>
/// <para>
/// <b>只还原 chunk，不还原时间。</b> 上游返回 <c>TimedStreamChunk</c>，这里返回裸 chunk：
/// 调用方（<see cref="DshSessionFixtureImporter"/>）只消费 chunk 序列，
/// 时间戳在回放侧由 <c>paceMs</c> 重新决定。少一个字段就少一个被误用的机会。
/// </para>
/// <para>
/// 三种 packed 记录各对应一组 chunk，字段顺序**就是契约**——回放比对的是字节，
/// 不是"语义相同的 JSON"。
/// </para>
/// </remarks>
public static class AssistantStreamExpander
{
    /// <summary>展开一个持久化 Assistant 流。</summary>
    /// <param name="stream">日志里的 <c>data.stream</c>。</param>
    /// <returns>逐 delta 的 chunk 序列（<see cref="JsonObject"/>），保持原顺序。</returns>
    /// <exception cref="SessionLogFixtureException">记录形状不合规。</exception>
    public static IReadOnlyList<JsonValue> Expand(JsonValue stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream is not JsonArray records)
        {
            throw new SessionLogFixtureException("assistant stream must be an array");
        }

        var chunks = new List<JsonValue>();
        foreach (var candidate in records.Items)
        {
            if (candidate is not JsonObject record || record.GetString("type") is not { } type)
            {
                throw new SessionLogFixtureException("assistant stream record must be an object with a type");
            }

            if (type == "chunk")
            {
                chunks.Add(RequireObject(record, "chunk"));
                continue;
            }

            var members = type switch
            {
                "text-chunks" or "reasoning-chunks" => RequireStrings(record, "texts", type),
                "tool-call-chunks" => RequireStrings(record, "args", type),
                _ => throw new SessionLogFixtureException(
                    $"assistant stream record type '{type}' is not a known packed run"),
            };

            RequireDeltas(record, type, members.Count);
            var index = RequireIndex(record, type);
            var toolCallId = type == "tool-call-chunks"
                ? record.GetString("id") ?? throw new SessionLogFixtureException(
                    "tool-call-chunks id must be a string")
                : null;

            // name 的有无本身是语义：用 default 补齐会凭空造出一个 "name": "" 的 chunk。
            var hasName = type == "tool-call-chunks" && record.ContainsKey("name");
            var name = hasName ? record.GetString("name") : null;

            for (var offset = 0; offset < members.Count; offset++)
            {
                var chunk = JsonObject.Create().Set("type", new JsonString(
                    type switch
                    {
                        "text-chunks" => "text-delta",
                        "reasoning-chunks" => "reasoning-delta",
                        _ => "tool-call-delta",
                    }));

                chunk.Set("index", index);
                if (type == "tool-call-chunks")
                {
                    chunk.Set("id", new JsonString(toolCallId!));
                    if (hasName)
                    {
                        chunk.Set("name", new JsonString(name!));
                    }

                    chunk.Set("argumentsDelta", new JsonString(members[offset]));
                }
                else
                {
                    chunk.Set("text", new JsonString(members[offset]));
                }

                chunks.Add(chunk);
            }
        }

        return chunks;
    }

    private static JsonValue RequireObject(JsonObject record, string key) =>
        record.Get(key) ?? throw new SessionLogFixtureException(
            $"assistant stream record '{record.GetString("type")}' must carry '{key}'");

    private static JsonNumber RequireIndex(JsonObject record, string type) =>
        record.Get("index") is JsonNumber index && index.TryGetInt64(out var value) && value >= 0
            ? index
            : throw new SessionLogFixtureException(
                $"{type} index must be a non-negative safe integer");

    private static List<string> RequireStrings(JsonObject record, string key, string type)
    {
        if (record.Get(key) is not JsonArray items)
        {
            throw new SessionLogFixtureException($"{type} {key} must be an array of strings");
        }

        var values = new List<string>(items.Count);
        foreach (var item in items.Items)
        {
            values.Add(item is JsonString text
                ? text.Value
                : throw new SessionLogFixtureException($"{type} {key} must be an array of strings"));
        }

        return values;
    }

    /// <summary>
    /// 读取 delta 间隔数组，并校验它和成员数量自洽。
    /// </summary>
    /// <remarks>
    /// 写侧只为第 2 个及以后的成员记录间隔，所以 <c>dt.Length == members.Length - 1</c> 恒成立。
    /// 校验这一条不是为了"更严格"，而是因为不自洽意味着日志已经坏了：
    /// 继续展开会得到一条时间轴对不上的流，症状要到很久以后才显现。
    /// <b>间隔值本身不参与输出</b>——回放的时间由 <c>paceMs</c> 现定，只在一致性校验时看长度。
    /// </remarks>
    private static JsonArray RequireDeltas(JsonObject record, string type, int memberCount)
    {
        if (record.Get("dt") is not JsonArray deltas)
        {
            throw new SessionLogFixtureException($"{type} dt must be an array");
        }

        if (deltas.Count != Math.Max(0, memberCount - 1))
        {
            throw new SessionLogFixtureException(
                $"{type} dt must carry one gap per delta after the first "
                + $"(expected {Math.Max(0, memberCount - 1)}, got {deltas.Count})");
        }

        return deltas;
    }
}
