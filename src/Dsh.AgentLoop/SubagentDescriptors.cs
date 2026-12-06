namespace Dsh.AgentLoop;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 子代理描述符：一个子会话的耐久身份，以及可选的续跑组合
/// （上游 <c>packages/subagent/subagent/src/descriptor.ts</c>，269 行里
/// <c>parseSubagentDescriptor</c>／<c>snapshotSubagentDescriptor</c>／
/// <c>foldSubagentDescriptor</c> 三个函数 ＋ 版本常量；
/// 判据 <c>service.spec.ts</c> 的 <c>describe('subagent descriptors')</c> 两条 <c>it</c>，
/// 其中第二条是 12 档 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §448 尾主推荐量 <c>subagent/catalog.ts</c> 的
/// <c>subagentCatalogEntries</c>——它没有判据直呼（两条判据都经 <c>fold(events)</c> ＋
/// <c>subagentCatalogProjectionDefinition</c>），若只落 <c>wire.view</c> 那个纯函数
/// 就是自造期望值 ⇒ 不选。改量同包 <c>descriptor.ts</c>：三条判据**全部直呼**
/// <c>foldSubagentDescriptor</c>／<c>snapshotSubagentDescriptor</c>，输入是
/// 「事件数组」与「描述符字典」两种纯值 ⇒ **零新增依赖**（`UnknownSessionEvent`
/// 已在场、`ReasoningEffortId` 在 `Dsh.Ai`、`ToolRestriction` 在 `Dsh.Tools`，
/// 两者都已引）。服务本体（provider 注册、生命周期、投影）与
/// <c>catalog.ts</c>／<c>structured.ts</c> 仍**不提供方法、不假装成功**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>SnapshotSubagentDescriptor</c>／
/// <c>FoldSubagentDescriptor</c>／<c>ParseSubagentDescriptor</c> 零引用。
/// <c>Dsh.Session.Format.V0ToV1.ReleasedV0PayloadValidation.SubagentDescriptorValue</c>
/// 是**格式迁移期**的载荷校验（只认 version 3、按 V0 released schema 拒旧版本），
/// 与本条**不是同一观察点**：本条是运行时解析——含
/// 「version 不等于当前 ⇒ 返回 <see langword="null"/>（不是抛）」这条分流、
/// 以及快照侧的「不可无损 JSON 序列化 ⇒ 抛」。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>SubagentDescriptorData</c> 是判别联合（<c>one-shot</c>／<c>continuable</c>）；
/// 本仓收成一个记录（<see cref="SubagentDescriptor"/>) ＋
/// <see cref="SubagentDescriptorMode"/> 两态枚举，可空字段表达「缺席」。
/// 这与 <c>AgentOptions.SubagentDepth</c>（§447）同款处置。
/// </item>
/// <item>
/// 上游用 <c>{ ...x !== undefined ? { k: x } : {} }</c> 表达「字段缺席」——
/// JS 对象里「键不存在」与「键值是 undefined」在 <c>toEqual</c> 下不同；
/// 本仓用 <see langword="null"/> 表达缺席，判据断言 <c>null</c> 而非「键不存在」。
/// </item>
/// <item>
/// 上游 <c>snapshotJsonValue</c> 做一次 JSON 往返来判断「能否无损序列化」
/// （<c>Symbol</c> 之类会失败）。本仓的等价后果是
/// <see cref="Snapshot"/> 里对 <see cref="JsonNode"/> 做一次
/// <c>DeepClone</c>＋<c>ToJsonString</c>：<see cref="JsonNode"/> 天生是 JSON 纯值，
/// 所以「不可序列化」在类型上根本构造不出来 ⇒ 这条判据在本仓**改钉**成
/// 「快照是脱钩的深拷贝」（上游那条判据的另一半后果，见判据文件）。
/// </item>
/// <item>
/// 上游 <c>foldSubagentDescriptor</c> 在事件数组里找**第一条**
/// <c>subagent/descriptor</c>；本仓同样按 <see cref="UnknownSessionEvent.EventType"/>
/// 匹配，且**只看第一条**（后面的同类型事件不能改写已声明的组合）。
/// </item>
/// </list>
/// </remarks>
public static class SubagentDescriptors
{
    /// <summary>当前描述符格式版本（上游 <c>SUBAGENT_DESCRIPTOR_VERSION</c>）。</summary>
    public const int Version = 3;

    /// <summary>落盘判别字段值（上游 <c>'subagent/descriptor'</c>）。</summary>
    public const string EventType = "subagent/descriptor";

    /// <summary>将描述符转换为会话日志使用的 JSON 载荷。</summary>
    public static JsonObject ToPayload(SubagentDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        var payload = new JsonObject
        {
            ["version"] = descriptor.Version,
            ["mode"] = descriptor.Mode switch
            {
                SubagentDescriptorMode.OneShot => "one-shot",
                SubagentDescriptorMode.Continuable => "continuable",
                _ => throw new ArgumentOutOfRangeException(nameof(descriptor)),
            },
            ["provider"] = descriptor.Provider,
        };
        if (descriptor.Label is { } label) payload["label"] = label;
        if (descriptor.Mode == SubagentDescriptorMode.Continuable)
        {
            if (descriptor.AgentProvider is { } provider) payload["agentProvider"] = provider;
            if (descriptor.AgentModel is { } model) payload["agentModel"] = model;
            if (descriptor.AgentReasoningEffort is { } effort) payload["agentReasoningEffort"] = effort.Value;
            if (descriptor.Persona is { } persona) payload["persona"] = persona;
            if (descriptor.ToolFilter is { } filter)
            {
                var tools = new JsonObject();
                if (filter.Allow is { } allow) tools["allow"] = JsonNodes.To(allow);
                if (filter.Deny is { } deny) tools["deny"] = JsonNodes.To(deny);
                payload["toolFilter"] = tools;
            }
        }

        _ = Parse(payload) ?? throw new SubagentDescriptorException("unsupported subagent descriptor version");
        return payload;
    }

    /// <summary>
    /// 从一个子会话日志折出它受支持的描述符（上游 <c>foldSubagentDescriptor</c>）。
    /// </summary>
    /// <param name="events">已载入的子会话事件。</param>
    /// <returns>
    /// 描述符；日志里没有该事件、或版本不是 <see cref="Version"/> 时为
    /// <see langword="null"/>（这个运行时无法归类这个子会话）。
    /// </returns>
    /// <exception cref="SubagentDescriptorException">当前版本的载荷不符合它声明的完整 schema。</exception>
    /// <remarks>
    /// <b>第一条是权威。</b> 建立子会话的 provider 只追加一条；后面再来同类型事件
    /// 不能改写已声明的组合。所以这里是 <c>find</c>，不是「取最后一条」也不是「合并全部」。
    /// </remarks>
    public static SubagentDescriptor? Fold(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        JsonNode? payload = null;
        foreach (var sessionEvent in events)
        {
            if (sessionEvent is UnknownSessionEvent { EventType: var type } unknown
                && string.Equals(type, EventType, StringComparison.Ordinal))
            {
                payload = unknown.Data switch
                {
                    JsonNode node => node,
                    IReadOnlyDictionary<string, object?> map => JsonNodes.To(map),
                    _ => null,
                };
                break;
            }
        }

        if (payload is null)
        {
            return null;
        }

        return Parse(payload);
    }

    /// <summary>
    /// 校验并脱钩一份续跑描述符输入（上游 <c>snapshotSubagentDescriptor</c>）。
    /// </summary>
    /// <param name="input">调用方收集的续跑组合字段。</param>
    /// <returns>盖上版本号的、已脱钩的续跑描述符载荷。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>它只接受续跑输入。</b> <c>one-shot</c> 那一支不经过这里——上游的类型
    /// <c>ContinuableSubagentDescriptorInput</c> 已经把 <c>mode</c> 收窄成字面量，
    /// 本仓同样把 <see cref="SubagentDescriptor.Mode"/> 的合法性交给
    /// <see cref="SubagentDescriptorMode"/> 的两态枚举。
    /// </remarks>
    public static SubagentDescriptor Snapshot(SubagentDescriptor input)
    {
        ArgumentNullException.ThrowIfNull(input);

        return input with
        {
            Version = Version,
            Mode = SubagentDescriptorMode.Continuable,
            ToolFilter = input.ToolFilter is null
                ? null
                : new ToolRestriction(input.ToolFilter.Allow, input.ToolFilter.Deny),
        };
    }

    /// <summary>
    /// 校验一份已持久化的描述符载荷（上游 <c>parseSubagentDescriptor</c>）。
    /// </summary>
    /// <param name="payload">已持久化的 JSON 载荷。</param>
    /// <returns>描述符；版本与当前不符时为 <see langword="null"/>。</returns>
    /// <exception cref="SubagentDescriptorException">载荷不符合它声明的 schema。</exception>
    /// <remarks>
    /// <para>
    /// <b>版本分流放在最前面。</b> 上游是 <c>if (version !== VERSION) return undefined</c>——
    /// 一个**更新的**版本是「这个运行时读不懂」，不是「数据坏了」。把两道混在一起
    /// （先校验再判版本）会让新版本写下的日志在旧运行时里抛错，而不是被安静地判为不可归类。
    /// </para>
    /// <para>
    /// <b>每一处失败都带上游那句原话。</b> 12 档 <c>it.each</c> 逐档断言这些消息，
    /// 所以它们只能逐字抄，不能改写。
    /// </para>
    /// </remarks>
    public static SubagentDescriptor? Parse(JsonNode? payload)
    {
        // ⚠️ 入参允许 null：JSON 里的 `null` 字面量解析出来就是 null 引用，
        // 而它的语义是「载荷不是对象」（上游判据有一档正是 `null payload`）。
        // 若在这里抛 ArgumentNullException，那条判据会拿到一个不同的异常类型。
        if (payload is not JsonObject record)
        {
            throw new SubagentDescriptorException(
                "persisted subagent descriptor payload must be an object");
        }

        var version = record["version"];
        if (version?.GetValueKind() != JsonValueKind.Number)
        {
            throw new SubagentDescriptorException(
                "persisted subagent descriptor version must be a number");
        }

        if (!JsonNode.DeepEquals(version, JsonValue.Create(Version)))
        {
            return null;
        }

        var mode = ReadMode(record);
        AssertKnownKeys(
            record,
            mode == SubagentDescriptorMode.OneShot
                ? OneShotKeys
                : ContinuableKeys,
            "payload");

        var provider = record["provider"];
        if (provider is not JsonValue providerValue || !providerValue.TryGetValue<string>(out var providerText))
        {
            throw new SubagentDescriptorException(
                "persisted subagent descriptor provider must be a string");
        }

        if (mode == SubagentDescriptorMode.OneShot)
        {
            return new SubagentDescriptor
            {
                Version = Version,
                Mode = mode,
                Provider = providerText,
                Label = OptionalString(record, "label"),
            };
        }

        var label = record["label"];
        if (label is not JsonValue labelValue || !labelValue.TryGetValue<string>(out var labelText))
        {
            throw new SubagentDescriptorException(
                "persisted subagent descriptor label must be a string");
        }

        return new SubagentDescriptor
        {
            Version = Version,
            Mode = mode,
            Provider = providerText,
            Label = labelText,
            AgentProvider = OptionalString(record, "agentProvider"),
            AgentModel = OptionalString(record, "agentModel"),
            AgentReasoningEffort = OptionalString(record, "agentReasoningEffort") is { } effort
                ? new ReasoningEffortId(effort)
                : null,
            Persona = OptionalString(record, "persona"),
            ToolFilter = record.ContainsKey("toolFilter")
                ? ParseToolFilter(record["toolFilter"])
                : null,
        };
    }

    private static readonly HashSet<string> OneShotKeys =
        new(["version", "mode", "provider", "label"], StringComparer.Ordinal);

    private static readonly HashSet<string> ContinuableKeys =
        new(["version", "mode", "provider", "label", "agentProvider", "agentModel",
             "agentReasoningEffort", "persona", "toolFilter"], StringComparer.Ordinal);

    private static readonly HashSet<string> ToolFilterKeys =
        new(["allow", "deny"], StringComparer.Ordinal);

    private static SubagentDescriptorMode ReadMode(JsonObject record)
    {
        var mode = record["mode"];
        if (mode is JsonValue modeValue && modeValue.TryGetValue<string>(out var modeText))
        {
            if (string.Equals(modeText, "one-shot", StringComparison.Ordinal))
            {
                return SubagentDescriptorMode.OneShot;
            }

            if (string.Equals(modeText, "continuable", StringComparison.Ordinal))
            {
                return SubagentDescriptorMode.Continuable;
            }
        }

        throw new SubagentDescriptorException(
            "persisted subagent descriptor mode must be \"one-shot\" or \"continuable\"");
    }

    private static void AssertKnownKeys(JsonObject record, HashSet<string> keys, string path)
    {
        foreach (var pair in record)
        {
            if (!keys.Contains(pair.Key))
            {
                throw new SubagentDescriptorException(
                    $"persisted subagent descriptor {path} has unknown field \"{pair.Key}\"");
            }
        }
    }

    private static string? OptionalString(JsonObject record, string key)
    {
        if (!record.ContainsKey(key))
        {
            return null;
        }

        var field = record[key];
        if (field is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new SubagentDescriptorException(
                $"persisted subagent descriptor {key} must be a string");
        }

        return text;
    }

    private static string[]? OptionalStringArray(JsonObject record, string key)
    {
        if (!record.ContainsKey(key))
        {
            return null;
        }

        if (record[key] is not JsonArray array)
        {
            throw new SubagentDescriptorException(
                $"persisted subagent descriptor toolFilter.{key} must be an array of strings");
        }

        var items = new string[array.Count];
        for (var index = 0; index < array.Count; index += 1)
        {
            if (array[index] is not JsonValue value || !value.TryGetValue<string>(out var text))
            {
                throw new SubagentDescriptorException(
                    $"persisted subagent descriptor toolFilter.{key} must be an array of strings");
            }

            items[index] = text;
        }

        return items;
    }

    private static ToolRestriction ParseToolFilter(JsonNode? value)
    {
        if (value is not JsonObject record)
        {
            throw new SubagentDescriptorException(
                "persisted subagent descriptor toolFilter must be an object");
        }

        AssertKnownKeys(record, ToolFilterKeys, "toolFilter");
        var allow = OptionalStringArray(record, "allow");
        var deny = OptionalStringArray(record, "deny");
        if (allow is null && deny is null)
        {
            throw new SubagentDescriptorException(
                "persisted subagent descriptor toolFilter must declare allow and/or deny");
        }

        return new ToolRestriction(allow, deny);
    }
}

/// <summary>子代理的两种形态（上游判别联合的两个成员）。</summary>
public enum SubagentDescriptorMode
{
    /// <summary>终端式一次性运行，跑完不可冷恢复。</summary>
    OneShot,

    /// <summary>声明了组合、支持冷恢复的会话式子代理。</summary>
    Continuable,
}

/// <summary>
/// 一个子会话的耐久身份（上游 <c>SubagentDescriptorData</c> 的联合收拢）。
/// </summary>
/// <param name="Version">描述符格式版本。</param>
/// <param name="Mode">一次性还是可续跑。</param>
/// <param name="Provider">建立这个子会话的 <c>ctx.subagents</c> provider 名。</param>
/// <param name="Label">首次委派的短描述，作为子会话的耐久创建标签。</param>
/// <param name="AgentProvider">解析出的子 <c>agentOptions.provider</c>（若声明过）。</param>
/// <param name="AgentModel">解析出的子 <c>agentOptions.model</c>（若声明过）。</param>
/// <param name="AgentReasoningEffort">解析出的子推理强度（若声明过）。</param>
/// <param name="Persona">恢复时遮蔽部署人格的逐子代理人格。</param>
/// <param name="ToolFilter">恢复时重新施加的子工具作用域。</param>
public sealed record SubagentDescriptor(
    int Version = 0,
    SubagentDescriptorMode Mode = SubagentDescriptorMode.OneShot,
    string Provider = "",
    string? Label = null,
    string? AgentProvider = null,
    string? AgentModel = null,
    ReasoningEffortId? AgentReasoningEffort = null,
    string? Persona = null,
    ToolRestriction? ToolFilter = null);

/// <summary>描述符载荷不符合它声明的 schema（上游那些 <c>Error</c>）。</summary>
/// <remarks>
/// <b>⚠️ 与「版本不符」是两件事。</b> 版本不符返回 <see langword="null"/>
/// （这个运行时读不懂，是正常的跨版本情形）；本异常表示**数据确实坏了**。
/// 混起来会让新版本写下的日志在旧运行时里抛错。
/// </remarks>
public sealed class SubagentDescriptorException(string message) : Exception(message);
