namespace Dsh.Session.Projection.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Schema;

/// <summary>一行 JSON 校验器（上游 spec 用 <c>zod</c>，本仓用 <see cref="IConfigSchema"/> 的替身）。</summary>
/// <remarks>
/// <b>这个替身不是"简化"，它就是那条接缝本身。</b> 投影单元只要求"校验并规范化"，
/// 上游用 zod、本仓用 <see cref="IConfigSchema"/>（`C039` 把 standard-schema 的契约搬了过来）。
/// 于是判据可以精确地指向"哪一个值为空、哪一处不合格"，而不是去断言某条错误文案。
/// </remarks>
internal sealed class ProbeSchema(Func<JsonNode?, string?> accept) : IConfigSchema
{
    public ConfigValidationResult Validate(object? value)
    {
        if (value is null)
        {
            return accept(null) is { } nullIssue
                ? ConfigValidationResult.Invalid(new ConfigIssue(nullIssue))
                : ConfigValidationResult.Ok(null);
        }

        if (value is not JsonNode node)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue($"expected JSON, got {value.GetType().Name}"));
        }

        return accept(node) is { } issue
            ? ConfigValidationResult.Invalid(new ConfigIssue(issue))
            : ConfigValidationResult.Ok(node);
    }
}

/// <summary>spec 里用到的几个 schema。</summary>
internal static class Schemas
{
    /// <summary><c>{ marks: string[] }</c>；不允许 <c>null</c>。</summary>
    public static IConfigSchema Marks { get; } = new ProbeSchema(static node =>
        MarksIssue(node) ?? (node is JsonObject ? null : "not an object"));

    /// <summary><c>{ marks: string[] } | null</c>。</summary>
    public static IConfigSchema NullableMarks { get; } = new ProbeSchema(static node => MarksIssue(node));

    /// <summary>非负整数。</summary>
    public static IConfigSchema NonNegativeInteger { get; } = new ProbeSchema(static node =>
        node is JsonValue value && value.TryGetValue<long>(out var number) && number >= 0
            ? null
            : "not a non-negative integer");

    /// <summary><c>{ revision: int, token: string | null }</c>。</summary>
    public static IConfigSchema Stable { get; } = new ProbeSchema(static node =>
    {
        if (node is not JsonObject item)
        {
            return "not an object";
        }

        if (item["revision"] is not JsonValue revision || !revision.TryGetValue<long>(out var number) || number < 0)
        {
            return "revision must be a non-negative integer";
        }

        return item["token"] is null or JsonValue ? null : "token must be a string";
    });

    private static string? MarksIssue(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject item)
        {
            return "not an object";
        }

        if (item["marks"] is not JsonArray marks)
        {
            return "marks must be an array";
        }

        foreach (var mark in marks)
        {
            if (mark is not JsonValue value || !value.TryGetValue<string>(out _))
            {
                return "marks must be strings";
            }
        }

        return null;
    }
}

/// <summary>整值单元：最后一条 <c>turn/start</c> 赢；别的事件返回同一个引用（上游 <c>marksUnit</c>）。</summary>
internal sealed class WholeValueUnit : ProjectionUnit
{
    public override string Key => "test/marks";

    public override IConfigSchema StateSchema => Schemas.NullableMarks;

    public override int StateVersion => 1;

    public override ProjectionWire Wire { get; } = new(Schemas.Marks, static state => state ?? EmptyMarks());

    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => null;

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) =>
        sessionEvent is TurnStartEvent turn ? Marks(turn.Turn) : state;

    /// <summary>造一份整值状态（<c>{ marks: [token] }</c>）。</summary>
    /// <param name="token">整值内容。</param>
    /// <returns>新的 JSON 对象。</returns>
    public static JsonObject Marks(long token) =>
        new() { ["marks"] = new JsonArray(token.ToString()) };

    /// <summary>空整值的视图值。</summary>
    /// <returns>新的 JSON 对象。</returns>
    /// <remarks>
    /// <b>每次都是新实例</b>，与上游 <c>state =&gt; state ?? { marks: [] }</c> 一致：
    /// 空状态上的视图**不**复用引用，于是"同一状态被再算一次"仍然会通知。
    /// 复用引用的那一档由 <see cref="StableViewUnit"/> 负责——两件事分开造，判据才分得清。
    /// </remarks>
    public static JsonObject EmptyMarks() => new() { ["marks"] = new JsonArray() };
}

/// <summary>纯宿主单元：状态是数字，每条事件都加一（上游 <c>countUnit</c>）。</summary>
/// <remarks>
/// <b>整数字面量必须带 <c>L</c>。</b> <c>JsonValue.Create(0)</c> 造出来的是
/// <see cref="int"/> 背书的 <see cref="JsonValue"/>，而 <c>GetValue&lt;long&gt;()</c>
/// 在 <see cref="JsonValue"/> 上是**精确类型**转换，不是数值提升——
/// 报错是 <c>A value of type 'System.Int32' cannot be converted to a 'System.Int64'</c>。
/// 上游是 JS 的 <c>number</c>，没有这个台阶；本仓的等价物统一用 <see cref="long"/>。
/// </remarks>
internal sealed class CountingUnit : ProjectionUnit
{
    public override string Key => "test/count";

    public override IConfigSchema StateSchema => Schemas.NonNegativeInteger;

    public override int StateVersion => 1;

    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => JsonValue.Create(0L);

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) =>
        JsonValue.Create(state!.GetValue<long>() + 1);
}

/// <summary>视图按 token 复用实例的单元（上游 <c>stableViewUnit</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游的做法是"状态对象里那个 <c>value</c> 字段引用不变"</b>：
/// <c>apply</c> 对 <c>turn/start</c> 返回 <c>{...state, revision: +1}</c>，浅拷贝保留了
/// <c>value</c> 的引用，于是视图算出来还是同一个对象。本仓状态是 <see cref="JsonNode"/>，
/// <b>节点带父指针，不能同时挂在两棵树上</b>，所以那个写法在这里根本编译不出来形状。
/// 于是换成等价构造：状态里存一个 <c>token</c>，<see cref="View"/> 用 token 去一张表里取
/// **同一个实例**。要判的事情一模一样——"内部字段变了、对外视图没变"不许发通知。
/// </para>
/// <para>
/// <b>哪条事件改 token 必须与上游逐条对上。</b> 上游：<c>turn/start</c> 只加 <c>revision</c>
/// （视图引用**不变**），<c>test/mark</c> 换 <c>value</c>（视图引用**变**）。本仓的替身是
/// <see cref="StepStartEvent"/>（只加 <c>revision</c>）与 <see cref="TurnStartEvent"/>（换 token）。
/// 一开始这里把两条都写成了"换 token"，于是"同引用被压掉"那格期望值永远对不上——
/// 判据没错，是夹具把要判的那件事本身抹掉了。
/// </para>
/// <para>
/// <see cref="ViewCalls"/> 用来判"没人在听的时候一次都不算视图"（上游用 <c>vi.fn()</c>）。
/// </para>
/// </remarks>
internal sealed class StableViewUnit : ProjectionUnit
{
    private readonly Dictionary<string, JsonObject> _views = new(StringComparer.Ordinal);

    /// <summary>没有 token 时的那份视图：**同一个实例**，对应上游"<c>value</c> 引用不变"。</summary>
    private readonly JsonObject _emptyView = new() { ["marks"] = new JsonArray() };

    public override string Key => "test/stable-view";

    public override IConfigSchema StateSchema => Schemas.Stable;

    public override int StateVersion => 1;

    public int ViewCalls { get; private set; }

    public override ProjectionWire Wire => new(Schemas.Marks, View);

    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        new JsonObject { ["revision"] = 0L, ["token"] = null };

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        var item = state!.AsObject();
        var revision = item["revision"]!.GetValue<long>() + 1;
        return sessionEvent switch
        {
            // 上游 turn/start：只加 revision，value 引用不变。
            StepStartEvent => new JsonObject { ["revision"] = revision, ["token"] = item["token"]?.GetValue<string>() },
            // 上游 test/mark：换 value。
            TurnStartEvent turn => new JsonObject { ["revision"] = revision, ["token"] = turn.Turn.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            _ => state,
        };
    }

    private JsonNode View(JsonNode? state)
    {
        ViewCalls += 1;
        var token = state!.AsObject()["token"]?.GetValue<string>();
        if (token is null)
        {
            return _emptyView;
        }

        if (!_views.TryGetValue(token, out var view))
        {
            view = new JsonObject { ["marks"] = new JsonArray(token) };
            _views[token] = view;
        }

        return view;
    }
}

/// <summary>纯宿主单元，初始状态就是"继承切口"（上游 <c>cutUnit</c>）。</summary>
internal sealed class InheritedCutUnit : ProjectionUnit
{
    public override string Key => "test/cut";

    public override IConfigSchema StateSchema => Schemas.NonNegativeInteger;

    public override int StateVersion => 1;

    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        JsonValue.Create(inheritedEventCount.Value);

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) => state;
}

/// <summary>测试用的会话与注册表。</summary>
internal static class Harness
{
    /// <summary>整套夹具：上下文、存储、注册表。</summary>
    public sealed record Rig(Context Ctx, SessionStore Store, SessionProjectionRegistry Projections, Session Session);

    /// <summary>装载存储与注册表，再建一个空会话。</summary>
    /// <returns>夹具。</returns>
    public static async Task<Rig> StartAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));

        return new Rig(ctx, store, projections, store.Create());
    }

    /// <summary>追加一条"整值"事件（本仓的事件词表是闭的，用 <c>turn/start</c> 的 Turn 当整值）。</summary>
    /// <param name="session">会话。</param>
    /// <param name="token">整值。</param>
    /// <returns>进了日志的那条事件。</returns>
    public static SessionEvent Mark(Session session, long token) => session.Append(new TurnStartEvent(token));

    /// <summary>追加一条"与整值无关"的事件。</summary>
    /// <param name="session">会话。</param>
    /// <param name="step">步号。</param>
    /// <returns>进了日志的那条事件。</returns>
    public static SessionEvent Step(Session session, long step) => session.Append(new StepStartEvent(0, step));

    /// <summary>读一份 JSON 值的紧凑文本（<see cref="JsonNode"/> 的相等是引用相等，判据要比文本）。</summary>
    /// <param name="node">值。</param>
    /// <returns>紧凑 JSON；<see langword="null"/> 返回 <c>null</c>。</returns>
    public static string? Text(JsonNode? node) => node?.ToJsonString();
}
