namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary><c>turnBoundary</c> 投影的状态形状（上游 <c>turnBoundaryProjectionSchema</c>）。</summary>
/// <remarks>
/// <para>
/// <b>四个键，一个都不许缺。</b> 上游是 <c>zod.object({...})</c>：缺键是错，多余键被剥掉。
/// "剥掉"必须真的造一棵新树——把多余键放过去，检查点里就会存进上游不会存的东西，
/// 下次还原时那段 JSON 就成了"本仓独有"的形状。
/// </para>
/// <para>
/// <b>三个位置键的判据完全一样：非负整数。</b> 上游写作
/// <c>number().int().nonnegative().transform(SessionSeq)</c>；`transform` 不改运行时值
/// （`SessionSeq` 在运行时就是一个 number），所以这一层只判"非负整数"。
/// 差别只有一处：本仓的 <see cref="SessionSeq"/> 上界是 <c>2^53 - 1</c>，
/// 而 zod 的 <c>nonnegative()</c> 没有上界——越界值到折叠那一步才会炸。
/// 这里**不提前拦**：拦在这里会让"日志里有个荒唐序号"变成"检查点读不出来"，
/// 而前者本来就该在折叠时拒绝。
/// </para>
/// <para>
/// <b>数字有两种背书，必须都认。</b> <c>JsonValue.Create(1L)</c> 给的是 <see cref="long"/>、
/// <c>JsonNode.Parse("1")</c> 给的是 <see cref="System.Text.Json.JsonElement"/>；
/// <c>TryGetValue&lt;long&gt;</c> 对后者**不一定成立**。检查点是"写出去再读回来"的东西，
/// 只认其中一种的症状是"同一份状态，重启前后读出两个结果"。
/// </para>
/// </remarks>
internal sealed class TurnBoundaryStateSchema : IConfigSchema
{
    /// <summary>唯一的实例（schema 无状态）。</summary>
    public static TurnBoundaryStateSchema Instance { get; } = new();

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonObject state)
        {
            return ConfigValidationResult.Invalid(
                new ConfigIssue("turnBoundary state must be a JSON object"));
        }

        // ⚠️ 「键缺席」与「键是 null」是两件事：上游那四格都是**必需**的，只是三格
        // 允许 `<c>null</c>`。用索引器读会把这个区别抹平（缺席也回 null），于是
        // 一棵少了 `lastTurn` 的状态能过校验、然后在下一次折叠时把 0 悄悄补上。
        if (!state.TryGetPropertyValue(TurnBoundaryProjectionUnit.OpenTurnStartSeq, out var openNode)
            || !TryReadPosition(openNode, out var openTurnStartSeq))
        {
            return Invalid(TurnBoundaryProjectionUnit.OpenTurnStartSeq);
        }

        if (!state.TryGetPropertyValue(TurnBoundaryProjectionUnit.LastStepStartSeq, out var stepNode)
            || !TryReadPosition(stepNode, out var lastStepStartSeq))
        {
            return Invalid(TurnBoundaryProjectionUnit.LastStepStartSeq);
        }

        JsonObject? boundary;
        if (!state.TryGetPropertyValue(TurnBoundaryProjectionUnit.LastStepBoundary, out var boundaryNode))
        {
            return Invalid(TurnBoundaryProjectionUnit.LastStepBoundary);
        }
        else if (boundaryNode is null)
        {
            boundary = null;
        }
        else if (boundaryNode is JsonObject raw
            && raw.TryGetPropertyValue("kind", out var kindNode)
            && kindNode is JsonValue kind
            && kind.TryGetValue<string>(out var kindValue)
            && (string.Equals(kindValue, TurnBoundaryProjectionUnit.BoundaryStart, StringComparison.Ordinal)
                || string.Equals(kindValue, TurnBoundaryProjectionUnit.BoundaryEnd, StringComparison.Ordinal))
            && raw.TryGetPropertyValue("seq", out var seqNode)
            && TryReadPosition(seqNode, out var boundarySeq)
            && boundarySeq is { } seq)
        {
            // 内层对象同样要剥键：上游那个 `zod.object` 也是默认剥掉未声明的键。
            boundary = new JsonObject
            {
                ["kind"] = kindValue,
                ["seq"] = JsonValue.Create(seq),
            };
        }
        else
        {
            return Invalid(TurnBoundaryProjectionUnit.LastStepBoundary);
        }

        if (!state.TryGetPropertyValue(TurnBoundaryProjectionUnit.LastTurn, out var lastTurnNode)
            || lastTurnNode is null
            || !TryReadPosition(lastTurnNode, out var lastTurn))
        {
            return Invalid(TurnBoundaryProjectionUnit.LastTurn);
        }

        // 键序＝声明序，与 Init 造出来的那棵树逐键相同。
        return ConfigValidationResult.Ok(new JsonObject
        {
            [TurnBoundaryProjectionUnit.OpenTurnStartSeq] = openTurnStartSeq is { } open ? JsonValue.Create(open) : null,
            [TurnBoundaryProjectionUnit.LastStepStartSeq] = lastStepStartSeq is { } step ? JsonValue.Create(step) : null,
            [TurnBoundaryProjectionUnit.LastStepBoundary] = boundary,
            [TurnBoundaryProjectionUnit.LastTurn] = JsonValue.Create(lastTurn.GetValueOrDefault()),
        });
    }

    /// <summary>这个键要么缺席/为 <see langword="null"/>，要么是一个非负整数。</summary>
    /// <param name="node">待判的节点。</param>
    /// <param name="value">读出来的非负整数；缺席或为 null 时是 <see langword="null"/>。</param>
    /// <returns>是否通过。</returns>
    private static bool TryReadPosition(JsonNode? node, out long? value)
    {
        value = null;
        if (node is null)
        {
            return true;
        }

        if (!TryReadInteger(node, out var integer) || integer < 0)
        {
            return false;
        }

        value = integer;
        return true;
    }

    /// <summary>从一棵 JSON 树里读一个整数，两种数字背书都认。</summary>
    /// <param name="node">待读的节点。</param>
    /// <param name="value">读出来的整数。</param>
    /// <returns>是不是一个整数值。</returns>
    /// <remarks>
    /// <b>小数一律拒。</b> zod 的 <c>.int()</c> 对 <c>1.5</c> 报错；对 <c>1.0</c> 通过
    /// （JS 里只有一个 number）。本仓的 <see cref="long"/> 分支天然只收整数，
    /// 走 <see cref="double"/> 的那一支要自己判"没有小数部分"——否则 <c>1.5</c> 会被截成 1。
    /// </remarks>
    private static bool TryReadInteger(JsonNode node, out long value)
    {
        value = 0;
        if (node is not JsonValue json)
        {
            return false;
        }

        if (json.TryGetValue<long>(out var integer))
        {
            value = integer;
            return true;
        }

        if (!json.TryGetValue<double>(out var real)
            || double.IsNaN(real)
            || double.IsInfinity(real)
            || Math.Floor(real) != real
            || real < long.MinValue
            || real > long.MaxValue)
        {
            return false;
        }

        value = (long)real;
        return true;
    }

    private static ConfigValidationResult Invalid(string key) =>
        ConfigValidationResult.Invalid(new ConfigIssue($"{key} must be a non-negative integer"));
}

/// <summary>
/// <c>turnBoundary</c> 投影单元：把回合与步的边界事实从日志里折出来（上游
/// <c>turnBoundaryProjectionDefinition</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是循环里唯一一个"纯宿主"投影。</b> 它没有 <c>wire</c>（客户端不看它），
/// 四个字段全部供服务端使用：`agent.ts` 靠 <see cref="LastTurn"/> 判断"这一回合是第几个"，
/// 而恢复路径靠"有没有开着回合"决定要不要补 <c>turn/end</c>。
/// 没有客户端视图意味着**没有第二处消费者能替你发现它折错了**。
/// </para>
/// <para>
/// <b>只有四类事件改变它，其余一律返回<b>同一个引用</b>。</b> 上游那句注释是
/// "an unchanged reference produces zero downstream work"：视图计算、通知、检查点的脏标记
/// 全都挂在引用相等上。返回一棵"内容相同的新树"在功能上等价、在开销上等于让每一条
/// 消息事件都触发一次全量折叠。
/// </para>
/// <para>
/// <b>"有关"的四类事件<b>总是</b>造新树，哪怕值没变。</b> 上游
/// <c>{...state, openTurnStartSeq: null}</c> 在已经为 null 时照样是一个新对象——
/// 判据不该比"值变了没"，而该比"状态对象换没换"。
/// </para>
/// <para>
/// <b>步边界与步起点是两格。</b> <c>lastStepStartSeq</c> 只被 <c>step/start</c> 写，
/// 而 <c>lastStepBoundary</c> 被 <c>step/start</c> 与 <c>step/end</c> 都写——
/// 合成一格会让"最后一步已经结束"和"最后一步还在跑"变得不可区分，而那正是
/// "这一步要不要等工具"的判断依据。
/// </para>
/// </remarks>
public sealed class TurnBoundaryProjectionUnit : ProjectionUnit
{
    /// <summary>投影键（上游 <c>key: 'turnBoundary'</c>）。</summary>
    public const string ProjectionKey = "turnBoundary";

    /// <summary>开着的那一回合的 <c>turn/start</c> 序号；回合之间为 <see langword="null"/>。</summary>
    public const string OpenTurnStartSeq = "openTurnStartSeq";

    /// <summary>最近一条 <c>step/start</c> 的序号；第一步之前为 <see langword="null"/>。</summary>
    public const string LastStepStartSeq = "lastStepStartSeq";

    /// <summary>最近一条步边界（起或止）与它的序号；第一条步边界之前为 <see langword="null"/>。</summary>
    public const string LastStepBoundary = "lastStepBoundary";

    /// <summary>最近一条 <c>turn/start</c> 的回合号；第一回合之前是 <c>0</c>。</summary>
    public const string LastTurn = "lastTurn";

    /// <summary>步边界是"起"。</summary>
    public const string BoundaryStart = "start";

    /// <summary>步边界是"止"。</summary>
    public const string BoundaryEnd = "end";

    /// <summary>唯一实例；注册表按引用去重，两个调用方拿到的是同一个单元。</summary>
    public static TurnBoundaryProjectionUnit Instance { get; } = new();

    /// <inheritdoc />
    public override string Key => ProjectionKey;

    /// <inheritdoc />
    public override IConfigSchema StateSchema => TurnBoundaryStateSchema.Instance;

    /// <summary>状态版本；上游是 <c>2</c>。</summary>
    /// <remarks>
    /// <b><c>2</c> 不是"第二个版本"，是一个已经发出去的号。</b> 加一意味着所有
    /// 持久化检查点被判失效、从头重折——那是正确的代价，但只有在折叠语义真的变了时才付。
    /// 本仓照抄这个数，因为检查点是**跨实现共享**的：自己从 1 数起会让
    /// 上游写下的 <c>ver=2</c> 行被当成"版本不符"丢掉，恢复一次就多折一遍全量日志。
    /// </remarks>
    public override int StateVersion => 2;

    /// <inheritdoc />
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => new JsonObject
    {
        [OpenTurnStartSeq] = null,
        [LastStepStartSeq] = null,
        [LastStepBoundary] = null,
        [LastTurn] = JsonValue.Create(0L),
    };

    /// <inheritdoc />
    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);

        return sessionEvent switch
        {
            TurnStartEvent turnStart => Replace(state, copy =>
            {
                copy[OpenTurnStartSeq] = JsonValue.Create(turnStart.Seq.Value);
                copy[LastTurn] = JsonValue.Create(turnStart.Turn);
            }),
            TurnEndEvent => Replace(state, copy => copy[OpenTurnStartSeq] = null),
            StepStartEvent stepStart => Replace(state, copy =>
            {
                copy[LastStepStartSeq] = JsonValue.Create(stepStart.Seq.Value);
                copy[LastStepBoundary] = Boundary(BoundaryStart, stepStart.Seq.Value);
            }),
            StepEndEvent stepEnd => Replace(
                state,
                copy => copy[LastStepBoundary] = Boundary(BoundaryEnd, stepEnd.Seq.Value)),
            _ => state,
        };
    }

    private static JsonObject Boundary(string kind, long seq) => new()
    {
        ["kind"] = kind,
        ["seq"] = JsonValue.Create(seq),
    };

    /// <summary>在旧状态上改几格，<b>造一棵新树</b>。</summary>
    /// <remarks>
    /// <b>复制必须深拷贝。</b> <see cref="JsonNode"/> 一个节点只能有一个父节点：
    /// 把旧树的子节点直接挂进新树会抛 "The node already has a parent."。
    /// 上游 <c>{...state}</c> 是浅拷贝，共享那些值毫无问题——这里不行，
    /// 这也是 InboxProjectionUnit 逐元素 DeepClone 的同一个理由。
    /// 代价是每次折叠 O(状态形状) 的拷贝，而这个状态只有四个键。
    /// </remarks>
    private static JsonObject Replace(JsonNode? state, Action<JsonObject> mutate)
    {
        // `{...undefined}` 在 JS 里是 `{}`，所以 null 不是错误、是"空状态"。
        // 一支只管一格：`turn/end` 落到空状态上得到 `{openTurnStartSeq: null}`，
        // 与上游逐键相同（它是一棵不完整的树，schema 会在下一道关口拒它）。
        var copy = new JsonObject();
        if (state is JsonObject current)
        {
            foreach (var (key, value) in current)
            {
                copy[key] = value?.DeepClone();
            }
        }

        mutate(copy);
        return copy;
    }
}
