namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>把请求头那半边编成落盘 JSON：调用配置、适配器默认、工具 schema、路由元数据。</summary>
/// <remarks>
/// <para>
/// <b>两条"形状规则"在这里生效，其余一律原样编码。</b>
/// 上游的 <c>canonicalHeader</c>（本仓 <see cref="SessionRequestHeader.CanonicalHeader"/>）
/// 有两条：空的工具列表变成缺席、什么都没物化的 <see cref="LlmCallConfigAdapterDefaults"/> 不出现。
/// 它们被照搬到这一层，原因是**这两种值在磁盘上没有可写形态**——真实日志里
/// <c>tools</c> 要么缺席要么非空，<c>adapterDefaults</c> 要么缺席要么至少一项为真。
/// 写成 <c>[]</c> / <c>{}</c> 会造出一个上游从不产生的形状，而"解码上游日志再原样编码"
/// 这条往返会因为它变得不再稳定。除此之外这一层不做任何规范化：把生产者本该做的事
/// 藏在编码器里，会让"生产者没规范化"这件事失去唯一的观测点。
/// </para>
/// <para>
/// <b><c>temperature</c> 是七条通道之一。</b> 它在本仓是 <see cref="double"/>，在 JSON 里
/// 必须过 <see cref="SessionJsonNumber.Of(double)"/>——非有限值与 <c>-0</c> 一律拒。
/// 上游同样拒（<c>walkJsonValue</c>），因为 <c>NaN</c> 一旦落盘就成了 <c>null</c>，
/// 而"这条请求的温度是 NaN"这个事实再也读不回来。
/// </para>
/// </remarks>
internal static class RequestJson
{
    /// <summary>编一个请求头。</summary>
    /// <param name="header">请求头。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// 键序照上游 <c>EpochHeader</c> 的声明顺序：<c>config</c>、<c>adapterDefaults?</c>、<c>tools?</c>。
    /// 上游在这里还留了一个 <c>system?: never</c>（系统提示词属于 <c>system/message</c>，
    /// 它是派生历史的第 0 个表面节点），"永远不可能有值"在 C# 里就是**没有这个字段**。
    /// </remarks>
    internal static SessionJsonValue EncodeHeader(EpochHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("config", EncodeCallConfig(header.Config)),
        ];

        if (header.AdapterDefaults is { } defaults && (defaults.ReasoningEffort || defaults.MaxTokens))
        {
            entries.Add(new("adapterDefaults", EncodeAdapterDefaults(defaults)));
        }

        if (header.Tools is { Count: > 0 } tools)
        {
            var items = new List<SessionJsonValue>(tools.Count);
            foreach (var tool in tools)
            {
                items.Add(EncodeToolSchema(tool));
            }

            entries.Add(new("tools", new SessionJsonArray(items)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编一份调用配置。</summary>
    /// <param name="config">配置。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// 上游的 <c>LlmCallConfig extends LlmCallControls</c>，所以顺序是
    /// <c>provider, model</c> 之后接四个可选控制项。四个控制项**有值才写**——
    /// 缺省的含义是"用所选路由自己的默认值"，写成 <c>null</c> 会把"没指定"变成"指定为空"。
    /// </remarks>
    internal static SessionJsonValue EncodeCallConfig(LlmCallConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("provider", new SessionJsonString(config.Provider)),
            new("model", new SessionJsonString(config.Model)),
        ];

        if (config.ReasoningEffort is { } effort)
        {
            entries.Add(new("reasoningEffort", new SessionJsonString(effort.Value)));
        }

        if (config.Temperature is { } temperature)
        {
            entries.Add(new("temperature", SessionJsonNumber.Of(temperature)));
        }

        if (config.MaxTokens is { } maxTokens)
        {
            entries.Add(new("maxTokens", SessionJsonNumber.Of((long)maxTokens)));
        }

        if (config.Stop is { } stop)
        {
            var items = new List<SessionJsonValue>(stop.Count);
            foreach (var value in stop)
            {
                items.Add(new SessionJsonString(value));
            }

            entries.Add(new("stop", new SessionJsonArray(items)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编一份"由适配器物化"的默认值标记。</summary>
    /// <param name="defaults">标记。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// <b>两项都是"存在即真"</b>（上游类型是 <c>true</c>，不是 <see cref="bool"/>）。
    /// 调用方保证至少一项为真——两项皆假的对象没有可写形态，见类型文档。
    /// </remarks>
    private static SessionJsonValue EncodeAdapterDefaults(LlmCallConfigAdapterDefaults defaults)
    {
        List<KeyValuePair<string, SessionJsonValue>> entries = [];

        if (defaults.ReasoningEffort)
        {
            entries.Add(new("reasoningEffort", SessionJsonBoolean.True));
        }

        if (defaults.MaxTokens)
        {
            entries.Add(new("maxTokens", SessionJsonBoolean.True));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编一个工具 schema。</summary>
    /// <param name="tool">schema。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// <b><c>deferLoading</c> 在<b>最前面</b>，不是最后。</b> 上游 <c>ToolSchema</c> 的声明顺序是
    /// <c>deferLoading?, name, description, parameters</c>——与"把可选项统一挪到末尾"的直觉相反。
    /// 键序本身不是互操作契约，但它是对账的维度，所以照声明顺序写。
    /// </remarks>
    internal static SessionJsonValue EncodeToolSchema(ToolSchema tool)
    {
        ArgumentNullException.ThrowIfNull(tool);

        List<KeyValuePair<string, SessionJsonValue>> entries = [];

        if (tool.DeferLoading)
        {
            entries.Add(new("deferLoading", SessionJsonBoolean.True));
        }

        entries.Add(new("name", new SessionJsonString(tool.Name)));
        entries.Add(new("description", new SessionJsonString(tool.Description)));
        entries.Add(new("parameters", ClrJson.ToJson(tool.Parameters)));

        return new SessionJsonObject(entries);
    }

    /// <summary>编一份路由元数据。</summary>
    /// <param name="context">元数据。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// <b>这份快照不参与请求头重建、也不参与头相等。</b> 它记录的是"这条路由当时被认为能做什么"，
    /// 而能力判定必须用绑定好的 prepared call 自身的能力。所以它只是一个普通载荷对象，
    /// 没有 <c>turn</c>/<c>step</c> 外壳（上游 <c>'request/context': RequestContext</c>）。
    /// </remarks>
    internal static SessionJsonValue EncodeRequestContext(RequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("provider", new SessionJsonString(context.Provider)),
            new("model", new SessionJsonString(context.Model)),
        ];

        if (context.ContextWindow is { } contextWindow)
        {
            entries.Add(new("contextWindow", SessionJsonNumber.Of(contextWindow)));
        }

        if (context.SystemPromptUpdate is { } update)
        {
            entries.Add(new("systemPromptUpdate", new SessionJsonString(update.ToWire())));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编一个"为什么追加这次快照"的原因。</summary>
    /// <param name="reason">原因。</param>
    /// <returns>JSON 字符串。</returns>
    /// <remarks>
    /// <b>四个字面量，没有第五个。</b> 上游曾经有过 <c>"fallback"</c>，已退役；
    /// 它在四成员的枚举上构造不出来（`C149`），所以那条判据下移到解码器：
    /// 读到 <c>"fallback"</c> 必须当场拒，**不能**宽容地落到枚举的默认成员。
    /// </remarks>
    internal static SessionJsonValue EncodeRequestHeaderReason(RequestHeaderReason reason) =>
        new SessionJsonString(reason switch
        {
            RequestHeaderReason.Initial => "initial",
            RequestHeaderReason.Resume => "resume",
            RequestHeaderReason.Change => "change",
            RequestHeaderReason.Series => "series",
            _ => throw new NotSupportedException(
                $"request header reason {reason} is not bridged (B3.1h1e); refusing to write a half-encoded row"),
        });
}
