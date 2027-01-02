namespace Dsh.Session.Stats;

using System.Text.Json.Nodes;

using Dsh.Schema;

/// <summary><c>sessionStats</c> 的 JSON 读取小工具：两种数字背书都认，负值与小数拒。</summary>
internal static class SessionStatsJson
{
    /// <summary>八格合计的键与声明序（上游 <c>sessionStatsSchema</c>）。</summary>
    public static readonly string[] TotalsKeys =
        ["turns", "steps", "llmMs", "toolMs", "ttftMs", "ttftSteps", "decodeMs", "decodeTokens"];

    /// <summary>状态十一格的键与声明序（上游 <c>sessionStatsStateSchema</c>）。</summary>
    public static readonly string[] StateKeys =
    [
        "turns", "steps", "llmMs", "toolMs", "ttftMs", "ttftSteps", "decodeMs", "decodeTokens",
        "lastTurn", "openStep", "pendingCalls",
    ];

    /// <summary>开着的那一步的四格键（上游 <c>openStep</c> 的内部对象）。</summary>
    public static readonly string[] OpenStepKeys = ["turn", "step", "startTime", "firstTokenTime"];

    /// <summary>读一个非负整数值；小数、负数、非数字一律拒。</summary>
    /// <param name="node">待读的节点。</param>
    /// <param name="value">读出来的值；不合规时是 <c>0</c>。</param>
    /// <returns>是否通过。</returns>
    /// <remarks>
    /// <b>小数一律拒。</b> 上游 <c>.int()</c> 对 <c>1.5</c> 报错、对 <c>1.0</c> 通过
    /// （JS 里只有一个 number）。本仓统一用 <see cref="long"/> 承载值，走
    /// <see cref="double"/> 的那一支必须自己判「没有小数部分」，否则 <c>1.5</c> 会被截成 1。
    /// <b>两种数字背书都认</b>：<see cref="JsonValue.Create(long)"/> 给 <see cref="long"/>，
    /// <see cref="JsonNode.Parse(string)"/> 给 <see cref="System.Text.Json.JsonElement"/> 背书的数字；
    /// 只认一种，同一份检查点重启前后就会读出两个结果。
    /// </remarks>
    public static bool TryReadNonNegativeInteger(JsonNode? node, out long value)
    {
        value = 0;
        if (node is not JsonValue json)
        {
            return false;
        }

        if (json.TryGetValue<long>(out var integer))
        {
            if (integer < 0)
            {
                return false;
            }

            value = integer;
            return true;
        }

        if (!json.TryGetValue<double>(out var real)
            || double.IsNaN(real)
            || double.IsInfinity(real)
            || Math.Floor(real) != real
            || real < 0
            || real > long.MaxValue)
        {
            return false;
        }

        value = (long)real;
        return true;
    }
}

/// <summary>
/// <c>sessionStats</c> 的客户端视图校验器（上游 <c>sessionStatsSchema</c>，<c>.strict()</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>严格：缺少任一格是错，多出任何一格也是错。</b> 上游 <c>zod.object({...}).strict()</c>
/// 不剥未知键而是拒绝它们——视图离开宿主前是最后一道关口，多出来的键意味着写方与读方
/// 版本不一致，静默剥掉会让「同一帧」在两个客户端读起来不一样。
/// </para>
/// <para>
/// <b>归一化后返回一棵新的规范树。</b> 键序＝声明序、数字统一成 <see cref="long"/> 背书，
/// 于是走 <see cref="JsonValue.Create(long)"/> 写出来的视图与从文本解析来的视图在引用之外完全一致。
/// </para>
/// </remarks>
public sealed class SessionStatsViewSchema : IConfigSchema
{
    /// <summary>唯一的实例（schema 无状态）。</summary>
    public static SessionStatsViewSchema Instance { get; } = new();

    private SessionStatsViewSchema()
    {
    }

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonObject view)
        {
            return Invalid("sessionStats view must be a JSON object");
        }

        if (!HasExactKeys(view, SessionStatsJson.TotalsKeys))
        {
            return Invalid("sessionStats view must declare exactly the eight totals keys");
        }

        var totals = new long[SessionStatsJson.TotalsKeys.Length];
        for (var index = 0; index < SessionStatsJson.TotalsKeys.Length; index++)
        {
            var key = SessionStatsJson.TotalsKeys[index];
            if (!view.TryGetPropertyValue(key, out var node)
                || !SessionStatsJson.TryReadNonNegativeInteger(node, out totals[index]))
            {
                return Invalid($"sessionStats view {key} must be a non-negative integer");
            }
        }

        var normalized = new JsonObject();
        for (var index = 0; index < SessionStatsJson.TotalsKeys.Length; index++)
        {
            normalized[SessionStatsJson.TotalsKeys[index]] = JsonValue.Create(totals[index]);
        }

        return ConfigValidationResult.Ok(normalized);
    }

    private static bool HasExactKeys(JsonObject record, string[] keys)
    {
        if (record.Count != keys.Length)
        {
            return false;
        }

        foreach (var key in keys)
        {
            if (!record.ContainsKey(key))
            {
                return false;
            }
        }

        return true;
    }

    private static ConfigValidationResult Invalid(string message) =>
        ConfigValidationResult.Invalid(new ConfigIssue(message));
}

/// <summary>
/// <c>sessionStats</c> 的折叠状态校验器（上游 <c>sessionStatsStateSchema</c>，严格对象）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是持久化缓存行喂进折叠之前的输入边界。</b> 上游状态 schema 由视图 schema
/// <c>.extend(...)</c> 而来，<c>.strict()</c> 的严格性随继承保留：十一个键一个不多一个不少。
/// 一份写着十二个键、或 <c>openStep</c> 少一格、或 <c>pendingCalls</c> 值为负的行必须在这里被拒，
/// 而不是带到折叠里把合计算成负数或丢掉键。
/// </para>
/// <para>
/// <b><c>lastTurn</c> 与 <c>openStep.firstTokenTime</c> 的「可为 null」不等于「可缺席」。</b>
/// 键缺席与键为 <c>null</c> 是两件事：前者在 zod 里是必需键缺失，后者是合法的可空值。
/// </para>
/// <para>
/// <b>形状差（本仓）</b>：上游 <c>llmMs</c>/<c>toolMs</c>/<c>ttftMs</c>/<c>decodeMs</c>/<c>decodeTokens</c>
/// 是 <c>z.number().nonnegative()</c>，理论接受小数；本仓合计与 token 数一律用 <see cref="long"/>
/// 承载（事件时间与 <c>TokenUsage.OutputTokens</c> 都是整数），所以 schema 只收整数值。
/// 折叠本身只会产出整数，这一格拦的是磁盘上被写坏或跨版本写进来的一行。
/// </para>
/// </remarks>
public sealed class SessionStatsStateSchema : IConfigSchema
{
    /// <summary>唯一的实例（schema 无状态）。</summary>
    public static SessionStatsStateSchema Instance { get; } = new();

    private SessionStatsStateSchema()
    {
    }

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonObject state)
        {
            return Invalid("sessionStats state must be a JSON object");
        }

        if (!HasExactKeys(state, SessionStatsJson.StateKeys))
        {
            return Invalid("sessionStats state must declare exactly the eleven declared keys");
        }

        var totals = new long[SessionStatsJson.TotalsKeys.Length];
        for (var index = 0; index < SessionStatsJson.TotalsKeys.Length; index++)
        {
            var key = SessionStatsJson.TotalsKeys[index];
            if (!state.TryGetPropertyValue(key, out var node)
                || !SessionStatsJson.TryReadNonNegativeInteger(node, out totals[index]))
            {
                return Invalid($"sessionStats state {key} must be a non-negative integer");
            }
        }

        long? lastTurn = null;
        if (!state.TryGetPropertyValue("lastTurn", out var lastTurnNode))
        {
            return Invalid("sessionStats state lastTurn is required");
        }

        if (lastTurnNode is not null)
        {
            if (!SessionStatsJson.TryReadNonNegativeInteger(lastTurnNode, out var turn))
            {
                return Invalid("sessionStats state lastTurn must be a non-negative integer or null");
            }

            lastTurn = turn;
        }

        SessionStatsOpenStep? openStep = null;
        if (!state.TryGetPropertyValue("openStep", out var openStepNode))
        {
            return Invalid("sessionStats state openStep is required");
        }

        if (openStepNode is not null)
        {
            var open = ValidateOpenStep(openStepNode);
            if (open is null)
            {
                return Invalid("sessionStats state openStep must be null or an object with turn, step, startTime and firstTokenTime");
            }

            openStep = open;
        }

        if (!state.TryGetPropertyValue("pendingCalls", out var pendingNode) || pendingNode is null)
        {
            return Invalid("sessionStats state pendingCalls must be an object");
        }

        if (pendingNode is not JsonObject calls)
        {
            return Invalid("sessionStats state pendingCalls must be an object");
        }

        var pendingCalls = new List<KeyValuePair<string, long>>();
        foreach (var (callId, dispatchedNode) in calls)
        {
            if (!SessionStatsJson.TryReadNonNegativeInteger(dispatchedNode, out var dispatchedAt))
            {
                return Invalid("sessionStats state pendingCalls values must be non-negative numbers");
            }

            pendingCalls.Add(new KeyValuePair<string, long>(callId, dispatchedAt));
        }

        var canonical = new SessionStatsState(
            new SessionStatsProjection(
                totals[0], totals[1], totals[2], totals[3], totals[4], totals[5], totals[6], totals[7]),
            lastTurn,
            openStep,
            pendingCalls);

        return ConfigValidationResult.Ok(SessionStatsStateCodec.ToJson(canonical));
    }

    private static SessionStatsOpenStep? ValidateOpenStep(JsonNode node)
    {
        if (node is not JsonObject open || !HasExactKeys(open, SessionStatsJson.OpenStepKeys))
        {
            return null;
        }

        if (!open.TryGetPropertyValue("turn", out var turnNode)
            || !SessionStatsJson.TryReadNonNegativeInteger(turnNode, out var turn)
            || !open.TryGetPropertyValue("step", out var stepNode)
            || !SessionStatsJson.TryReadNonNegativeInteger(stepNode, out var step)
            || !open.TryGetPropertyValue("startTime", out var startNode)
            || !SessionStatsJson.TryReadNonNegativeInteger(startNode, out var startTime)
            || !open.TryGetPropertyValue("firstTokenTime", out var firstNode))
        {
            return null;
        }

        long? firstTokenTime = null;
        if (firstNode is not null)
        {
            if (!SessionStatsJson.TryReadNonNegativeInteger(firstNode, out var first))
            {
                return null;
            }

            firstTokenTime = first;
        }

        return new SessionStatsOpenStep(turn, step, startTime, firstTokenTime);
    }

    private static bool HasExactKeys(JsonObject record, string[] keys)
    {
        if (record.Count != keys.Length)
        {
            return false;
        }

        foreach (var key in keys)
        {
            if (!record.ContainsKey(key))
            {
                return false;
            }
        }

        return true;
    }

    private static ConfigValidationResult Invalid(string message) =>
        ConfigValidationResult.Invalid(new ConfigIssue(message));
}
