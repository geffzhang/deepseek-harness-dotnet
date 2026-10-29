namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Json;
using Dsh.Session.Projection;

/// <summary><c>inbox</c> 投影的状态形状（上游 <c>inboxProjectionSchema</c>）。</summary>
/// <remarks>
/// <para>
/// <b>元素形状在这一层<b>不</b>校验。</b> 上游的 schema 是
/// <c>z.array(z.custom&lt;UserMessage&gt;())</c>——<c>z.custom</c> 没有给校验器，
/// 它接受任何值。所以"待处理列表里塞了一个数字"在上游的 schema 层是**通过**的，
/// 一直到读消息那一步才炸。这里照抄同一件事：只判"是个对象、两个键都是数组"，
/// 元素原样留着——多判一格会让本仓拒掉上游读得下去的日志。
/// </para>
/// <para>
/// <b>未知键被丢掉。</b> zod 的 <c>.object()</c> 默认剥掉未声明的键（不是报错），
/// 所以规范化结果是"只有这两个键的新对象"。这也解释了为什么 <see cref="Validate"/>
/// 必须造新树而不是原样返回：把多余键放过去，检查点里就会存进上游不会存的东西。
/// </para>
/// </remarks>
internal sealed class InboxStateSchema : IConfigSchema
{
    /// <summary>唯一的实例（schema 无状态）。</summary>
    public static InboxStateSchema Instance { get; } = new();

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonNode node)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("inbox state must be a JSON object"));
        }

        if (node is not JsonObject item)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("inbox state must be a JSON object"));
        }

        var normalized = new JsonObject();
        foreach (var key in InboxProjectionUnit.TargetKeys)
        {
            if (item[key] is not JsonArray array)
            {
                return ConfigValidationResult.Invalid(new ConfigIssue($"{key} must be an array of messages"));
            }

            normalized[key] = array.DeepClone();
        }

        return ConfigValidationResult.Ok(normalized);
    }
}

/// <summary>
/// <c>inbox</c> 投影单元：把待处理输入从日志里折出来，并<b>在重建时</b>拒掉说不通的改动。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么校验全在折叠里、一条也不在追加里。</b> 上游把坐标校验、跨列表身份校验
/// 都写在 <c>apply</c> 里，于是"写坏了的日志"在读的时候被拒，而不是在写的时候被拦。
/// 这不是疏忽：追加侧拦不住**别的版本**、**别的实现**、以及**手改过的日志**写进来的东西，
/// 而读侧必须能对任何一份日志表态。若两边都校验，写侧的那一半就是永远不亮的灯。
/// </para>
/// <para>
/// <b>失败只有一个出口：<c>invalid persisted inbox splice at session seq N</c>。</b>
/// 具体原因（坐标越界 / 身份重复）做 <c>InnerException</c>。上游用
/// <c>new Error(msg, { cause })</c>；本仓用 <c>InvalidOperationException(msg, cause)</c>，
/// 两者在"外层一句话固定、内层带原因"这一点上一致。
/// </para>
/// <para>
/// <b>⚠️ 每次折叠都要深拷贝留下的元素。</b> 上游 <c>toSpliced</c> 造的新数组**共享**那些消息对象；
/// <c>JsonNode</c> 不行——一个节点只能有一个父节点，直接挂进第二个数组会抛
/// "The node already has a parent."。所以这里逐个 <see cref="JsonNode.DeepClone"/>。
/// 代价是每次改动 O(列表长度) 的拷贝，收益是"状态是不可变的"这件事在 C# 里真的成立。
/// </para>
/// </remarks>
public sealed class InboxProjectionUnit : ProjectionUnit
{
    /// <summary>投影键（上游 <c>key: 'inbox'</c>）。</summary>
    public const string ProjectionKey = "inbox";

    /// <summary>两条列表的键，顺序即规范化后的键序。</summary>
    internal static readonly string[] TargetKeys = [InboxTarget.NextTurnValue, InboxTarget.NextStepValue];

    /// <summary>唯一实例；注册表按引用去重，两个调用方拿到的是同一个单元。</summary>
    public static InboxProjectionUnit Instance { get; } = new();

    /// <inheritdoc />
    public override string Key => ProjectionKey;

    /// <inheritdoc />
    public override IConfigSchema StateSchema => InboxStateSchema.Instance;

    /// <inheritdoc />
    public override int StateVersion => 1;

    /// <inheritdoc />
    public override ProjectionWire Wire { get; } = new(InboxStateSchema.Instance, static state => state);

    /// <inheritdoc />
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => Empty();

    /// <inheritdoc />
    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);

        if (sessionEvent is not AgentInboxSplicedEvent splice)
        {
            return state;
        }

        try
        {
            return ApplySplice(state, splice);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException(
                $"invalid persisted inbox splice at session seq {splice.Seq.Value}", error);
        }
    }

    private static JsonNode ApplySplice(JsonNode? state, AgentInboxSplicedEvent splice)
    {
        if (state is not JsonObject data)
        {
            throw new InvalidOperationException("invalid inbox splice");
        }

        var target = splice.Target.Value;
        var other = string.Equals(target, InboxTarget.NextTurnValue, StringComparison.Ordinal)
            ? InboxTarget.NextStepValue
            : InboxTarget.NextTurnValue;

        if (data[target] is not JsonArray inbox || data[other] is not JsonArray untouched)
        {
            throw new InvalidOperationException("invalid inbox splice");
        }

        var removedCount = splice.RemovedCount ?? 0;
        if (splice.Start < 0
            || splice.Start > inbox.Count
            || removedCount < 0
            || splice.Start + removedCount > inbox.Count)
        {
            throw new InvalidOperationException("invalid inbox splice");
        }

        var start = (int)splice.Start;
        var deleted = (int)removedCount;

        var next = new JsonArray();
        for (var index = 0; index < start; index++)
        {
            next.Add(inbox[index]?.DeepClone());
        }

        foreach (var message in splice.Inserted)
        {
            next.Add(SessionMessageNode.Encode(message));
        }

        for (var index = start + deleted; index < inbox.Count; index++)
        {
            next.Add(inbox[index]?.DeepClone());
        }

        // 身份唯一性跨两条列表，扫描顺序是**整份状态的自然顺序**：`next-turn` 恒在前，
        // `next-step` 恒在后——不管这次改的是哪一条。报错文案取先撞上的那个 id，所以顺序
        // 不是排版：两条列表各撞一次时，换顺序会报出另一个 id。
        // ⚠️ 直觉上会写成"被改的那条在前"（我第一版就是这么写的），上游不是那个规则：
        // `apply` 的两支分别是 `[...next, ...state['next-step']]` 与
        // `[...state['next-turn'], ...next]`，**两支都是 next-turn 在前**。
        var isNextTurn = string.Equals(target, InboxTarget.NextTurnValue, StringComparison.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in isNextTurn ? next : untouched)
        {
            Unique(ids, node);
        }

        foreach (var node in isNextTurn ? untouched : next)
        {
            Unique(ids, node);
        }

        return new JsonObject
        {
            [InboxTarget.NextTurnValue] = Clone(isNextTurn ? next : untouched),
            [InboxTarget.NextStepValue] = Clone(isNextTurn ? untouched : next),
        };
    }

    /// <summary>复制一个数组（<see cref="JsonNode"/> 不能有两个父节点）。</summary>
    private static JsonArray Clone(JsonArray source)
    {
        var copy = new JsonArray();
        foreach (var node in source)
        {
            copy.Add(node?.DeepClone());
        }

        return copy;
    }

    private static void Unique(HashSet<string> ids, JsonNode? node)
    {
        if (node is not JsonObject message
            || message["id"] is not JsonValue value
            || !value.TryGetValue<string>(out var id))
        {
            throw new InvalidOperationException("invalid inbox splice");
        }

        if (!ids.Add(id))
        {
            throw new InvalidOperationException($"message \"{id}\" is already pending");
        }
    }

    private static JsonObject Empty() => new()
    {
        [InboxTarget.NextTurnValue] = new JsonArray(),
        [InboxTarget.NextStepValue] = new JsonArray(),
    };
}
