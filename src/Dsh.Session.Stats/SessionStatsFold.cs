namespace Dsh.Session.Stats;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session;

/// <summary>打开着的一步的边界事实（上游 <c>openStep</c>）。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
/// <param name="StartTime"><c>step/start</c> 的事件时间（毫秒）。</param>
/// <param name="FirstTokenTime">首个非空 delta 的时间；还没记到时是 <see langword="null"/>。</param>
internal sealed record SessionStatsOpenStep(long Turn, long Step, long StartTime, long? FirstTokenTime);

/// <summary>
/// 折叠状态：八格合计，加上它们从何处累积的在途边界（上游 <c>SessionStatsState</c>）。
/// </summary>
/// <param name="Totals">八格合计（客户端视图就是这八格）。</param>
/// <param name="LastTurn">最近一条计数的 <c>step/end</c> 的回合号；第一条之前是 <see langword="null"/>。</param>
/// <param name="OpenStep">开着的那一步的边界；步外或消息装配后是 <see langword="null"/>。</param>
/// <param name="PendingCalls">
/// 尚未落结果的工具调用：callId → 派发时间，按首次出现序排列。
/// <b>顺序是语义</b>：上游 <c>pendingCalls</c> 是普通对象，键的枚举序＝插入序，
/// 同键重写保留原位、结算删除后其余键的相对顺序不变。
/// </param>
internal sealed record SessionStatsState(
    SessionStatsProjection Totals,
    long? LastTurn,
    SessionStatsOpenStep? OpenStep,
    IReadOnlyList<KeyValuePair<string, long>> PendingCalls)
{
    /// <summary>空日志的初始状态（上游 <c>init()</c>）。</summary>
    public static SessionStatsState Empty { get; } = new(SessionStatsProjection.Zero, null, null, []);
}

/// <summary>
/// 折叠状态的 JSON 编解码（上游 <c>sessionStatsStateSchema</c> 的「值形状」半边）。
/// </summary>
/// <remarks>
/// <para>
/// <b>键序＝声明序。</b> 检查点跨实现共享：本仓写出的行与上游写出的行读回来必须是同一棵树，
/// 于是 <see cref="ToJson"/> 的键序逐字照抄上游 <c>init()</c> 的对象字面量。
/// </para>
/// <para>
/// <b>每次都是深拷贝出来的新树。</b> <see cref="JsonNode"/> 一个节点只能有一个父节点，
/// 把旧树的子节点直接挂进新树会抛 "The node already has a parent."；这里从 POCO 重建，
/// 天然不共享节点，也就没有 <c>DeepClone</c> 的 O(树) 拷贝。
/// </para>
/// </remarks>
internal static class SessionStatsStateCodec
{
    /// <summary>把折叠状态编码成检查点 JSON 树。</summary>
    /// <param name="state">折叠状态。</param>
    /// <returns>键恰好十一个的 JSON 对象。</returns>
    public static JsonObject ToJson(SessionStatsState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        JsonObject? openStep = null;
        if (state.OpenStep is { } open)
        {
            JsonNode? firstTokenTime = open.FirstTokenTime is { } first ? JsonValue.Create(first) : null;
            openStep = new JsonObject
            {
                ["turn"] = JsonValue.Create(open.Turn),
                ["step"] = JsonValue.Create(open.Step),
                ["startTime"] = JsonValue.Create(open.StartTime),
                ["firstTokenTime"] = firstTokenTime,
            };
        }

        var pendingCalls = new JsonObject();
        foreach (var (callId, dispatchedAt) in state.PendingCalls)
        {
            pendingCalls[callId] = JsonValue.Create(dispatchedAt);
        }

        JsonNode? lastTurn = state.LastTurn is { } turn ? JsonValue.Create(turn) : null;

        return new JsonObject
        {
            ["turns"] = JsonValue.Create(state.Totals.Turns),
            ["steps"] = JsonValue.Create(state.Totals.Steps),
            ["llmMs"] = JsonValue.Create(state.Totals.LlmMs),
            ["toolMs"] = JsonValue.Create(state.Totals.ToolMs),
            ["ttftMs"] = JsonValue.Create(state.Totals.TtftMs),
            ["ttftSteps"] = JsonValue.Create(state.Totals.TtftSteps),
            ["decodeMs"] = JsonValue.Create(state.Totals.DecodeMs),
            ["decodeTokens"] = JsonValue.Create(state.Totals.DecodeTokens),
            ["lastTurn"] = lastTurn,
            ["openStep"] = openStep,
            ["pendingCalls"] = pendingCalls,
        };
    }

    /// <summary>把检查点 JSON 树解码成折叠状态；形状坏抛 <see cref="FormatException"/>。</summary>
    /// <param name="node">JSON 树。</param>
    /// <returns>折叠状态。</returns>
    /// <remarks>调用方必须先过 <see cref="SessionStatsStateSchema"/>；这里只做「已验形状」的读取。</remarks>
    public static SessionStatsState FromJson(JsonNode? node)
    {
        if (node is not JsonObject state)
        {
            throw new FormatException("sessionStats state must be a JSON object");
        }

        var totals = new SessionStatsProjection(
            ReadNumber(state, "turns"),
            ReadNumber(state, "steps"),
            ReadNumber(state, "llmMs"),
            ReadNumber(state, "toolMs"),
            ReadNumber(state, "ttftMs"),
            ReadNumber(state, "ttftSteps"),
            ReadNumber(state, "decodeMs"),
            ReadNumber(state, "decodeTokens"));

        long? lastTurn = null;
        if (state.TryGetPropertyValue("lastTurn", out var lastTurnNode) && lastTurnNode is not null)
        {
            if (!SessionStatsJson.TryReadNonNegativeInteger(lastTurnNode, out var value))
            {
                throw new FormatException("sessionStats state lastTurn must be a non-negative integer or null");
            }

            lastTurn = value;
        }

        SessionStatsOpenStep? openStep = null;
        if (state.TryGetPropertyValue("openStep", out var openStepNode) && openStepNode is not null)
        {
            if (openStepNode is not JsonObject open)
            {
                throw new FormatException("sessionStats state openStep must be an object or null");
            }

            long? firstTokenTime = null;
            if (open.TryGetPropertyValue("firstTokenTime", out var firstNode) && firstNode is not null)
            {
                if (!SessionStatsJson.TryReadNonNegativeInteger(firstNode, out var first))
                {
                    throw new FormatException("sessionStats state openStep.firstTokenTime must be a non-negative integer or null");
                }

                firstTokenTime = first;
            }

            openStep = new SessionStatsOpenStep(
                ReadNumber(open, "turn"),
                ReadNumber(open, "step"),
                ReadNumber(open, "startTime"),
                firstTokenTime);
        }

        var pendingCalls = new List<KeyValuePair<string, long>>();
        if (state.TryGetPropertyValue("pendingCalls", out var pendingNode) && pendingNode is not null)
        {
            if (pendingNode is not JsonObject calls)
            {
                throw new FormatException("sessionStats state pendingCalls must be an object");
            }

            foreach (var (callId, value) in calls)
            {
                if (!SessionStatsJson.TryReadNonNegativeInteger(value, out var dispatchedAt))
                {
                    throw new FormatException("sessionStats state pendingCalls values must be non-negative numbers");
                }

                pendingCalls.Add(new KeyValuePair<string, long>(callId, dispatchedAt));
            }
        }

        return new SessionStatsState(totals, lastTurn, openStep, pendingCalls);
    }

    /// <summary>从状态树直接取客户端视图（上游 <c>wire.view</c> 的八格投影）。</summary>
    /// <param name="state">折叠状态 JSON；<see langword="null"/> 视作空状态。</param>
    /// <returns>八格视图 JSON。</returns>
    public static JsonObject View(JsonNode? state) =>
        (state is null ? SessionStatsState.Empty : FromJson(state)).Totals.ToJson();

    private static long ReadNumber(JsonObject record, string key)
    {
        if (!record.TryGetPropertyValue(key, out var node)
            || !SessionStatsJson.TryReadNonNegativeInteger(node, out var value))
        {
            throw new FormatException($"sessionStats state {key} must be a non-negative integer");
        }

        return value;
    }
}

/// <summary>
/// <c>sessionStats</c> 的纯折叠（上游 <c>sessionStatsProjectionDefinition.apply</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>计步的是 <c>step/end</c>，不是 <c>assistant/message</c>。</b> <c>step/end</c> 才是步生命周期的
/// 权威：循环在 <c>finally</c> 里给每个进入过的步恰好追加一条，于是完成、失败、被取消、
/// 触到输出上限的步都算一条。数装配出来的助手消息会多计 max-tokens 的用量宿主消息
/// （空内容、不进表面）、少计被取消的步（没等到消息装配就中止）。
/// </para>
/// <para>
/// <b>墙钟折叠逐格对齐客户端窗口折叠（`ChatStats.DeriveStats`）。</b> 模型时间是
/// <c>step/start</c> → <c>assistant/message</c>；首 token 是首个非空 delta chunk，跨步内重试
/// 保留首次边界；解码跨度是首 token → 装配消息，只对同时报了输出 token 的步累计；
/// 工具时间按 callId 配对 <c>tool/call</c> → <c>tool/result</c>。被取消的步不装配消息，
/// 于是它那一截流时间在所有时间格里都不计——与窗口折叠里它渲染成无计时的中断节点一致。
/// </para>
/// <para>
/// <b>不感兴趣的事件必须返回同一个引用。</b> 上游原文 "an unchanged reference produces zero
/// downstream work"：本仓 <see cref="SessionProjectionRegistry"/> 同样按引用判变更。
/// 返回内容相同的新对象会让每个无关事件都凭空广播一条变更通知并触发一次视图计算。
/// </para>
/// </remarks>
internal static class SessionStatsFold
{
    /// <summary>折叠一条事件；无关事件或没有改变的状态返回原引用。</summary>
    /// <param name="state">此前所有事件的折叠结果。</param>
    /// <param name="sessionEvent">下一条已提交事件。</param>
    /// <returns>新状态，或 <paramref name="state"/> 本身。</returns>
    public static SessionStatsState Apply(SessionStatsState state, SessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case StepStartEvent stepStart:
                return state with
                {
                    OpenStep = new SessionStatsOpenStep(stepStart.Turn, stepStart.Step, sessionEvent.Time, null),
                };

            case AssistantAttemptEvent attempt:
            {
                var open = state.OpenStep;
                if (open is null || open.Turn != attempt.Turn || open.Step != attempt.Step)
                {
                    return state;
                }

                var first = AssistantStreams.FirstTokenTime(attempt.Stream);
                if (open.FirstTokenTime is not null || first is null)
                {
                    return state;
                }

                return state with { OpenStep = open with { FirstTokenTime = first } };
            }

            case AssistantMessageEvent message:
            {
                var open = state.OpenStep;
                if (open is null || open.Turn != message.Turn || open.Step != message.Step)
                {
                    return state;
                }

                var firstToken = open.FirstTokenTime ?? AssistantStreams.FirstTokenTime(message.Stream);
                // 一步只装配一条消息：关掉边界意味着防御性的重复消息不能二次累计。
                var totals = state.Totals with
                {
                    LlmMs = state.Totals.LlmMs + Math.Max(0L, sessionEvent.Time - open.StartTime),
                };
                if (firstToken is { } first)
                {
                    totals = totals with
                    {
                        TtftMs = totals.TtftMs + Math.Max(0L, first - open.StartTime),
                        TtftSteps = totals.TtftSteps + 1,
                    };
                    if (UsageOutputTokens(message.Usage) is { } outputTokens)
                    {
                        totals = totals with
                        {
                            DecodeMs = totals.DecodeMs + Math.Max(0L, sessionEvent.Time - first),
                            DecodeTokens = totals.DecodeTokens + outputTokens,
                        };
                    }
                }

                return state with { Totals = totals, OpenStep = null };
            }

            case ToolCallEvent call:
            {
                var callId = call.CallId.Value;
                var index = IndexOf(state.PendingCalls, callId);
                var pending = new List<KeyValuePair<string, long>>(state.PendingCalls);
                if (index >= 0)
                {
                    pending[index] = new KeyValuePair<string, long>(callId, sessionEvent.Time);
                }
                else
                {
                    pending.Add(new KeyValuePair<string, long>(callId, sessionEvent.Time));
                }

                return state with { PendingCalls = pending };
            }

            case ToolResultEvent result:
            {
                // 只认自有键：callId 来自提供方（模型/工具 JSON 边界），于是结果里出现
                // 'constructor'、'toString' 这样没有先导调用的原型名时必须读作"未配对"，
                // 而不是读成一个继承下来的函数把 toolMs 污染成 NaN。
                var callId = result.Message.ToolCallId.Value;
                var index = IndexOf(state.PendingCalls, callId);
                if (index < 0)
                {
                    return state;
                }

                var dispatchedAt = state.PendingCalls[index].Value;
                var pending = new List<KeyValuePair<string, long>>(state.PendingCalls.Count - 1);
                for (var position = 0; position < state.PendingCalls.Count; position++)
                {
                    if (position != index)
                    {
                        pending.Add(state.PendingCalls[position]);
                    }
                }

                return state with
                {
                    Totals = state.Totals with
                    {
                        ToolMs = state.Totals.ToolMs + Math.Max(0L, sessionEvent.Time - dispatchedAt),
                    },
                    PendingCalls = pending,
                };
            }

            case StepEndEvent stepEnd:
                return state with
                {
                    Totals = state.Totals with
                    {
                        Turns = state.LastTurn == stepEnd.Turn ? state.Totals.Turns : state.Totals.Turns + 1,
                        Steps = state.Totals.Steps + 1,
                    },
                    LastTurn = stepEnd.Turn,
                    OpenStep = null,
                };

            case TurnEndEvent:
                // 结果没落地的调用属于被取消或失败的回合；结果总在回合内落地，
                // 于是丢掉遗留项，而不是让持久化状态永远长下去。
                return state.PendingCalls.Count == 0 ? state : state with { PendingCalls = [] };

            default:
                return state;
        }
    }

    /// <summary>提供方报告的输出 token，按窗口折叠守卫节点用量的同一方式守卫。</summary>
    /// <param name="usage">装配消息的事件上的可选用量记录。</param>
    /// <returns>输出 token 数；未报告或非法时是 <see langword="null"/>。</returns>
    /// <remarks>
    /// 上游守卫是 <c>typeof value === 'number' &amp;&amp; Number.isFinite(value) &amp;&amp; value &gt;= 0</c>。
    /// 本仓的 <see cref="TokenUsage.OutputTokens"/> 是 <see cref="long"/>，有限性天然成立，
    /// 剩下要守的只有负值一档（构造器不拦，旧日志或测试能造出来）。
    /// </remarks>
    private static long? UsageOutputTokens(TokenUsage? usage)
    {
        if (usage is null || usage.OutputTokens < 0)
        {
            return null;
        }

        return usage.OutputTokens;
    }

    private static int IndexOf(IReadOnlyList<KeyValuePair<string, long>> pending, string callId)
    {
        for (var index = 0; index < pending.Count; index++)
        {
            if (string.Equals(pending[index].Key, callId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }
}
