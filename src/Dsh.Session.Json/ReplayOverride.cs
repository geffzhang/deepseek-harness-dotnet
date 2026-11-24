namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>
/// 回放脚本的 override sidecar（上游 <c>ReplayOverrideDoc</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它解决"录下来的脚本不够用"的场景：</b>一条流当时是抛出去的（没有 <c>finish</c>）、
/// 或者某个场景要故意挂住不动——这些**从会话日志推不出来**，必须由人写一份 sidecar 补上。
/// </para>
/// <para>
/// <b>⚠️ 两种文档形态，语义完全不同：</b>
/// </para>
/// <list type="number">
/// <item><b>整体替换</b>（一份 <c>ReplayEntry[]</c>）：<em>完全不用</em>推导出来的脚本。</item>
/// <item><b>增补</b>（<c>{"patches": [{"at": N, "entry": …}]}</c>）：保留推导脚本，
/// 只把第 <c>N</c> 条换掉——"第 N 轮报错、其余照录的重放"就是这个形状。</item>
/// </list>
/// <para>
/// <b>⚠️ <c>at == 长度</c> 是**追加**，不是越界。</b> 它对应"录完之后又补的一条"，
/// 比如注入一次瞬时错误之后的那次重试。判据是 <c>at &gt; 长度</c> 才算越界。
/// </para>
/// <para>
/// <b>⚠️ 同一个 <c>at</c> 出现两次必须拒绝。</b> 静默让后者赢会让"我想覆盖第 2 条"
/// 的意图变成"我覆盖了两次，不知道为什么只生效一次"——而两处写法看起来都对。
/// </para>
/// </remarks>
public static class ReplayOverride
{
    /// <summary>解析一份 override sidecar 文档。</summary>
    /// <param name="value">文档 JSON。</param>
    /// <param name="source">诊断里点名的来源（文件名）。</param>
    /// <returns>整体替换的脚本，或一组增补。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">文档形状不成立。</exception>
    public static ReplayOverrideDoc Parse(SessionJsonValue value, string source)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(source);

        if (value is SessionJsonArray array)
        {
            var entries = new List<ReplayEntry>(array.Items.Count);
            for (var index = 0; index < array.Items.Count; index++)
            {
                entries.Add(ReadEntry(array.Items[index], source, $"entry {index}"));
            }

            return new ReplayOverrideDoc.WholeScript(entries);
        }

        if (value is not SessionJsonObject @object
            || !HasExactKeys(@object, ["patches"])
            || @object.Get("patches") is not SessionJsonArray patches)
        {
            throw Invalid(source, "document", "must be a ReplayEntry[] or { patches: [...] }");
        }

        var list = new List<ReplayOverridePatch>(patches.Items.Count);
        for (var index = 0; index < patches.Items.Count; index++)
        {
            var location = $"patch {index}";
            if (patches.Items[index] is not SessionJsonObject patch
                || !HasExactKeys(patch, ["at", "entry"]))
            {
                throw Invalid(source, location, "must contain exactly at and entry");
            }

            if (patch.Get("at") is not SessionJsonNumber atValue
                || atValue.Value < 0
                || atValue.Value != Math.Floor(atValue.Value))
            {
                throw Invalid(source, location, "at must be a non-negative safe integer");
            }

            list.Add(new ReplayOverridePatch(
                (int)atValue.Value,
                ReadEntry(patch.Get("entry")!, source, $"{location}.entry")));
        }

        return new ReplayOverrideDoc.Patches(list);
    }

    /// <summary>把增补打在一份推导脚本上。</summary>
    /// <param name="derived">推导出来的脚本。</param>
    /// <param name="patches">增补。</param>
    /// <param name="source">诊断里点名的来源。</param>
    /// <returns>打完补丁的脚本（新列表，不改入参）。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException"><c>at</c> 越界或重复。</exception>
    public static IReadOnlyList<ReplayEntry> Apply(
        IReadOnlyList<ReplayEntry> derived,
        IReadOnlyList<ReplayOverridePatch> patches,
        string source)
    {
        ArgumentNullException.ThrowIfNull(derived);
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentNullException.ThrowIfNull(source);

        var script = new List<ReplayEntry>(derived);
        var seen = new HashSet<int>();

        foreach (var patch in patches)
        {
            // ⚠️ `at == 长度` 是**追加**，所以判据是「大于」而不是「大于等于」。
            if (patch.At > script.Count)
            {
                throw new InvalidOperationException(
                    $"llm-replay: override patch index {patch.At} out of range "
                    + $"(derived script has {script.Count} call(s); == length appends): {source}");
            }

            if (!seen.Add(patch.At))
            {
                throw new InvalidOperationException(
                    $"llm-replay: duplicate override patch index {patch.At}: {source}");
            }

            if (patch.At == script.Count)
            {
                script.Add(patch.Entry);
            }
            else
            {
                script[patch.At] = patch.Entry;
            }
        }

        return script;
    }

    /// <summary>读一条脚本条目（上游 <c>readReplayEntry</c>）。</summary>
    /// <param name="value">条目 JSON。</param>
    /// <param name="source">来源。</param>
    /// <param name="location">位置。</param>
    /// <returns>条目。</returns>
    /// <exception cref="InvalidOperationException">形状不成立。</exception>
    private static ReplayEntry ReadEntry(SessionJsonValue value, string source, string location)
    {
        if (value is not SessionJsonObject entry)
        {
            throw Invalid(source, location, "must be an object");
        }

        var kind = entry.Get("kind") is SessionJsonString kindText ? kindText.Value : null;

        switch (kind)
        {
            case "chunks":
                if (!HasExactKeys(entry, ReplayScript.ChunksEntryKeys))
                {
                    throw Invalid(source, location, "has invalid chunks-entry fields");
                }

                return new ReplayEntry.ChunksEntry(ReadChunks(entry.Get("chunks")!, source, location));

            case "throw":
            {
                var hasAccepted = entry.ContainsKey("accepted");
                var keys = hasAccepted
                    ? ReplayScript.ThrowEntryKeysWithAccepted
                    : ReplayScript.ThrowEntryKeys;
                if (!HasExactKeys(entry, keys))
                {
                    throw Invalid(source, location, "has invalid throw-entry fields");
                }

                var message = RequireNonEmptyString(entry, "message", source, location);
                var code = RequireNonEmptyString(entry, "code", source, location);
                bool? accepted = null;
                if (hasAccepted)
                {
                    if (entry.Get("accepted") is not SessionJsonBoolean acceptedValue)
                    {
                        throw Invalid(source, location, "accepted must be a boolean");
                    }

                    accepted = acceptedValue.Value;
                }

                return new ReplayEntry.ThrowEntry(
                    ReadChunks(entry.Get("chunks")!, source, location), message, code, accepted);
            }

            case "hang":
            {
                var hasReady = entry.ContainsKey("readyFile");
                var keys = hasReady
                    ? ReplayScript.HangEntryKeysWithReadyFile
                    : ReplayScript.HangEntryKeys;
                if (!HasExactKeys(entry, keys))
                {
                    throw Invalid(source, location, "has invalid hang-entry fields");
                }

                string? readyFile = null;
                if (hasReady)
                {
                    readyFile = RequireNonEmptyString(entry, "readyFile", source, location);
                }

                return new ReplayEntry.HangEntry(readyFile);
            }

            default:
                throw Invalid(
                    source,
                    location,
                    $"has unknown kind {(kind is null ? "null" : "\"" + kind + "\"")}");
        }
    }

    /// <summary>读一串 chunk。</summary>
    /// <param name="value">chunk 数组 JSON。</param>
    /// <param name="source">来源。</param>
    /// <param name="location">位置。</param>
    /// <returns>chunk 序列。</returns>
    /// <exception cref="InvalidOperationException">形状不成立。</exception>
    /// <remarks>
    /// <b>⚠️ 这里只校验 <c>type</c> 是不是已知流 chunk 类型，不逐字段解码。</b>
    /// 上游同样只查到 <c>type</c> 这一层（<c>REPLAY_CHUNK_TYPES.has(...)</c>）——
    /// 再往下的形状由重放时的消费方负责。多查一层会与上游产生**能力差异**：
    /// 一条上游能接受的 sidecar，在本仓会变成非法。
    /// </remarks>
    private static IReadOnlyList<StreamChunk> ReadChunks(SessionJsonValue value, string source, string location)
    {
        if (value is not SessionJsonArray array)
        {
            throw Invalid(source, location, "chunks must be an array");
        }

        var chunks = new List<StreamChunk>(array.Items.Count);
        for (var index = 0; index < array.Items.Count; index++)
        {
            if (array.Items[index] is not SessionJsonObject chunk
                || chunk.Get("type") is not SessionJsonString type
                || !ReplayChunkTypes.Contains(type.Value))
            {
                throw Invalid(
                    source,
                    $"{location}.chunks[{index}]",
                    "must have a known StreamChunk type");
            }

            chunks.Add(AssistantStreamBridge.ReadChunk(array.Items[index], $"{location}.chunks[{index}]"));
        }

        return chunks;
    }

    /// <summary>要求一个非空字符串字段。</summary>
    /// <param name="entry">条目对象。</param>
    /// <param name="key">键名。</param>
    /// <param name="source">来源。</param>
    /// <param name="location">位置。</param>
    /// <returns>字段值。</returns>
    /// <exception cref="InvalidOperationException">不是非空字符串。</exception>
    private static string RequireNonEmptyString(
        SessionJsonObject entry, string key, string source, string location) =>
        entry.Get(key) is SessionJsonString text && text.Value.Length > 0
            ? text.Value
            : throw Invalid(source, location, $"{key} must be a non-empty string");

    /// <summary>判断一个对象是否**恰好**只有这些键。</summary>
    /// <param name="value">对象。</param>
    /// <param name="keys">允许的键集。</param>
    /// <returns>键集完全相等时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 是"恰好"而不是"包含"。</b> 上游用 <c>hasExactKeys</c>——多一个键就是非法。
    /// 宽松一点会让"拼错字段名"变成静默忽略：写 <c>messsage</c> 的人会看到
    /// "message must be a non-empty string"，而不是"你多了一个键"。
    /// </remarks>
    private static bool HasExactKeys(SessionJsonObject value, IReadOnlyList<string> keys)
    {
        if (value.Entries.Count != keys.Count)
        {
            return false;
        }

        foreach (var key in keys)
        {
            if (!value.ContainsKey(key))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>造一条形状错误。</summary>
    /// <param name="source">来源文件。</param>
    /// <param name="location">位置。</param>
    /// <param name="detail">说明。</param>
    /// <returns>异常。</returns>
    private static InvalidOperationException Invalid(string source, string location, string detail) =>
        new($"llm-replay: invalid override {location} in {source}: {detail}");

    /// <summary>回放脚本里允许出现的 chunk 类型（上游 <c>REPLAY_CHUNK_TYPES</c>）。</summary>
    private static readonly HashSet<string> ReplayChunkTypes = new(
        ["block-start", "text-delta", "reasoning-delta", "tool-call-delta", "block-end", "usage", "finish"],
        StringComparer.Ordinal);
}

/// <summary>一条增补：把第 <see cref="At"/> 条换成 <see cref="Entry"/>。</summary>
/// <param name="At">0 基调用下标；等于脚本长度时表示追加。</param>
/// <param name="Entry">替换（或追加）的条目。</param>
public readonly record struct ReplayOverridePatch(int At, ReplayEntry Entry);

/// <summary>override sidecar 文档的两种形态。</summary>
public abstract record ReplayOverrideDoc
{
    /// <summary>整体替换：完全不用推导脚本。</summary>
    /// <param name="Entries">替换用的脚本。</param>
    public sealed record WholeScript(IReadOnlyList<ReplayEntry> Entries) : ReplayOverrideDoc;

    /// <summary>增补：保留推导脚本，只换掉指定下标。</summary>
    /// <param name="Patches">增补列表。</param>
    public sealed record Patches(IReadOnlyList<ReplayOverridePatch> Items) : ReplayOverrideDoc;
}
