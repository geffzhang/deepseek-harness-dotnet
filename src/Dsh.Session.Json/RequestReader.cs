namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>把落盘 JSON 读回请求头那半边：调用配置、适配器默认、工具 schema、路由元数据、快照原因。</summary>
/// <remarks>
/// <para>
/// <b>退役的 <c>reason: "fallback"</c> 在这里当场拒。</b> 上游把这条判据写在
/// <c>validateStoredEvents</c> 的第一遍扫描里（"已知类型下面藏着的唯一一个退役形状"），
/// 但本仓的 <see cref="RequestHeaderReason"/> 只有四个成员，读进枚举之后就再也看不出
/// "这条原本写的是 fallback"。所以判据必须前移到"读"这一步——而且**不能**宽容地落到
/// 默认成员 <see cref="RequestHeaderReason.Initial"/> 上：那会把一份退役的 pre-release 日志
/// 读成一份语义不同的当代日志，而且读出来的东西看起来完全正常（`C149`）。
/// </para>
/// <para>
/// <b>为什么拒绝文案里要有会话 id 与序号。</b> 它是这条判据唯一的可观察行为——上游的
/// spec 用正则断言 /unsupported legacy reason "fallback"/，而人看到的完整句子要做两件事：
/// 指出是哪一份日志的哪一条，并且说清"不是你坏了，是它太旧了"。
/// </para>
/// </remarks>
internal static class RequestReader
{
    /// <summary>读一个请求头。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>请求头。</returns>
    /// <exception cref="SessionFormatException">带了 <c>system</c> 键（系统提示词属于 <c>system/message</c>）。</exception>
    internal static EpochHeader ReadHeader(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " request header");

        // 上游把它声明成 `system?: never`：不是"暂时没填"，是"这个位置永远不该有值"。
        // 本仓的 EpochHeader 没有对应字段，所以那条"读到了就要拒"的判据只能在这里落地。
        if (SessionJsonRead.Present(source, "system"))
        {
            throw new SessionFormatException($"{subject} must omit header.system; use system/message");
        }

        LlmCallConfigAdapterDefaults? defaults = null;
        if (SessionJsonRead.Optional(source, "adapterDefaults") is { } declared)
        {
            var markers = SessionJsonRead.Object(declared, subject + " request header adapterDefaults");
            defaults = new LlmCallConfigAdapterDefaults
            {
                ReasoningEffort = SessionJsonRead.Materialized(markers, "reasoningEffort"),
                MaxTokens = SessionJsonRead.Materialized(markers, "maxTokens"),
            };
        }

        IReadOnlyList<ToolSchema>? tools = null;
        if (SessionJsonRead.Optional(source, "tools") is { } declaredTools)
        {
            var items = SessionJsonRead.Array(declaredTools, subject + " request header tools");
            var schemas = new List<ToolSchema>(items.Count);
            foreach (var item in items)
            {
                schemas.Add(ReadToolSchema(item, subject));
            }

            tools = schemas;
        }

        return new EpochHeader
        {
            Config = ReadCallConfig(
                SessionJsonRead.Required(source, "config", subject + " request header"),
                subject),
            AdapterDefaults = defaults,
            Tools = tools,
        };
    }

    /// <summary>读一份调用配置。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>配置。</returns>
    internal static LlmCallConfig ReadCallConfig(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " call config");

        IReadOnlyList<string>? stop = null;
        if (SessionJsonRead.Optional(source, "stop") is { } declared)
        {
            var items = SessionJsonRead.Array(declared, subject + " call config stop");
            var values = new List<string>(items.Count);
            foreach (var item in items)
            {
                values.Add(SessionJsonRead.Text(item, subject + " call config stop"));
            }

            stop = values;
        }

        return new LlmCallConfig
        {
            Provider = SessionJsonRead.Text(SessionJsonRead.Required(source, "provider", subject), subject + " provider"),
            Model = SessionJsonRead.Text(SessionJsonRead.Required(source, "model", subject), subject + " model"),
            ReasoningEffort = SessionJsonRead.Optional(source, "reasoningEffort") is { } effort
                ? new ReasoningEffortId(SessionJsonRead.Text(effort, subject + " reasoningEffort"))
                : null,
            Temperature = SessionJsonRead.Optional(source, "temperature") is { } temperature
                ? SessionJsonRead.Number(temperature, subject + " temperature")
                : null,
            MaxTokens = SessionJsonRead.OptionalInt32(source, "maxTokens", subject + " maxTokens"),

            // stop 的一侧为 null 与空列表是**不同的配置**（上游同样是 `a.stop === b.stop`），
            // 所以这里不把空数组折成 null——那会让"显式清空停止序列"与"没设过"变成同一件事。
            Stop = stop,
        };
    }

    /// <summary>读一个工具 schema。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>schema。</returns>
    /// <exception cref="SessionFormatException"><c>parameters</c> 不是对象。</exception>
    internal static ToolSchema ReadToolSchema(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " tool schema");
        var parameters = SessionJsonRead.Object(
            SessionJsonRead.Required(source, "parameters", subject),
            subject + " tool schema parameters");

        return new ToolSchema(
            SessionJsonRead.Text(SessionJsonRead.Required(source, "name", subject), subject + " tool name"),
            SessionJsonRead.Text(SessionJsonRead.Required(source, "description", subject), subject + " tool description"),
            // §363：JsonObjectMap 只搭壳，值统一由 ToClr 的显式栈回填。
            (IReadOnlyDictionary<string, object?>)SessionJsonRead.ToClr(parameters)!,
            SessionJsonRead.Materialized(source, "deferLoading"));
    }

    /// <summary>读一份路由元数据。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>元数据。</returns>
    /// <exception cref="SessionFormatException">系统提示词更新模式不是 <c>in-history</c>。</exception>
    internal static RequestContext ReadRequestContext(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " request context");

        SystemPromptUpdate? update = null;
        if (SessionJsonRead.Optional(source, "systemPromptUpdate") is { } declared)
        {
            var wire = SessionJsonRead.Text(declared, subject + " systemPromptUpdate");
            update = wire switch
            {
                "in-history" => SystemPromptUpdate.InHistory,

                // 上游这个位置是一个单成员字符串联合，第二个取值在类型里就不存在。
                // 读到一个别的值只能是"更新的 harness 加了一种模式"，而本仓的枚举装不下它；
                // 猜成 InHistory 会让"提示词可以跟在缓存历史之后"这个判断悄悄生效。
                _ => throw new SessionFormatException(
                    $"system prompt update mode \"{wire}\" is not bridged (C074)"),
            };
        }

        return new RequestContext(
            SessionJsonRead.Text(SessionJsonRead.Required(source, "provider", subject), subject + " request context provider"),
            SessionJsonRead.Text(SessionJsonRead.Required(source, "model", subject), subject + " request context model"),
            SessionJsonRead.OptionalInteger(source, "contextWindow", subject + " contextWindow"),
            update);
    }

    /// <summary>读"为什么追加这次快照"，并拒掉退役的 <c>"fallback"</c>。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="seq">这条事件的序号（拒绝文案里要指出是哪一条）。</param>
    /// <param name="sessionId">这份日志属于哪个会话（拒绝文案里要指出是哪一份）。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>原因。</returns>
    /// <exception cref="SessionEventUnsupportedException">读到退役的 <c>"fallback"</c>。</exception>
    /// <exception cref="SessionFormatException">读到四个已知字面量之外的取值。</exception>
    /// <remarks>
    /// <para>
    /// <b>两种拒绝分开，因为动作不同。</b> <c>"fallback"</c> 是**一份退出版本的 harness 写下的
    /// 合法日志**——没有坏，只是本构建没有解释它的路径；用户能做的是"用当时的版本读它"。
    /// 其余未知取值是**更新的 harness 加了一个原因**——本构建读不懂，用户能做的是升级。
    /// 两者的共同点是都**不能**回落到 <see cref="RequestHeaderReason.Initial"/>。
    /// </para>
    /// <para>
    /// <b>用 <c>—</c>（em dash）而不是连字符。</b> 上游那条文案里就是 em dash，
    /// 而它是被 spec 逐字断言的一段文本；换成 ASCII 连字符不会让任何测试报错，
    /// 只会让两边的诊断在被并排比较时对不上。
    /// </para>
    /// </remarks>
    internal static RequestHeaderReason ReadHeaderReason(
        SessionJsonValue value,
        long seq,
        SessionId sessionId,
        string subject)
    {
        var reason = SessionJsonRead.Text(value, subject + " request header reason");

        return reason switch
        {
            "initial" => RequestHeaderReason.Initial,
            "resume" => RequestHeaderReason.Resume,
            "change" => RequestHeaderReason.Change,
            "series" => RequestHeaderReason.Series,

            "fallback" => throw new SessionEventUnsupportedException(
                $"session \"{sessionId}\" contains a request/header event (seq {seq}) with the unsupported legacy reason \"fallback\"; refusing to interpret the log — it was written by a retired pre-release harness"),

            _ => throw new SessionFormatException(
                $"request/header at seq {seq} has an invalid reason \"{reason}\""),
        };
    }
}
