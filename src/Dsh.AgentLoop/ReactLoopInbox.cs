namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Json;
using Dsh.Session.Projection;

/// <summary>
/// 循环自己的待处理输入实现：**读共享的投影单元、每次改动都落一条事件**。
/// （上游 <c>ReactLoopInbox</c>，`ReactLoopAgent` 与聚焦的 provider 测试都用它。）
/// </summary>
/// <remarks>
/// <para>
/// <b>它不拥有注册。</b> 单元由 <c>AgentLoop</c> 注册一次，所有 id 相同的 <c>ReactLoopInbox</c>
/// 共享同一份状态；注册被收走之后每次读都抛——"注册没了还继续读"在本仓必须是当场可见的错，
/// 而不是读到一份空队列（那会让调用方以为输入被消费掉了）。
/// </para>
/// <para>
/// <b>顺序契约：先落日志、再发通知。</b> 见 <see cref="IInbox"/> 的类说明。
/// 判据是"在 <c>session/event</c> 的监听器里读投影，读到的是新值"——上游那条
/// <c>updates the projection cell before session observers run</c> 判的就是这一格。
/// </para>
/// <para>
/// <b>删除与替换都是"同一个 splice"，只是收不收删除结果。</b> <c>clear</c> / <c>replace</c> /
/// <c>splice</c> 走 <c>discardRemoved: true</c>（删掉的东西要按丢弃通知出去），而
/// <c>claim</c> 走 <c>false</c>（那批东西是被领走的，不是被丢弃的）。这一位写反，
/// 症状是"用户看到自己发出去的消息被吞了"。
/// </para>
/// </remarks>
public sealed class ReactLoopInbox : IInbox
{
    /// <summary>
    /// 罩住"读状态 → 算坐标 → 落日志 → 发通知"整段的锁。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游不需要它，因为上游是单线程的。</b> 上游 <c>inbox.ts</c> 的
    /// <c>mutate</c>／<c>claim</c>／<c>clear</c> 全是同步函数，读状态与落日志之间
    /// 没有 await 点，于是"读到的长度"与"落盘时该有的长度"必然一致。
    /// </para>
    /// <para>
    /// <b>本仓有 await 点，而那正是交错发生的地方。</b> 驱动器在
    /// <c>Claim</c>（领走一批）与 <c>Clear</c>（取消时清空）之间会 await，
    /// 于是两次改动可能落在**同一个坐标区间**上：后一条 splice 的
    /// <c>start</c> 是按前一条改动**之前**的长度算的，而折叠时那份长度已经变了——
    /// 投影读回时直接抛 <c>invalid persisted inbox splice</c>。
    /// </para>
    /// <para>
    /// <b>锁罩住的是整个改动，不是单条落盘。</b> 只锁 <c>Append</c> 没用：坐标是在
    /// 锁**外面**算的，落进去的仍然是过期的数字。
    /// </para>
    /// </remarks>
    private readonly Lock _gate = new();

    private readonly SessionProjectionRegistry _projections;
    private readonly Session _session;
    private readonly IAgentEventDispatch _dispatch;

    /// <summary>构造一个读写某个会话 <c>inbox</c> 投影的门面。</summary>
    /// <param name="projections">已注册 <c>inbox</c> 单元的投影注册表。</param>
    /// <param name="session">待处理输入存在它的事件日志里。</param>
    /// <param name="dispatch">代理级通知的去处。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public ReactLoopInbox(
        SessionProjectionRegistry projections,
        Session session,
        IAgentEventDispatch dispatch)
    {
        ArgumentNullException.ThrowIfNull(projections);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dispatch);

        _projections = projections;
        _session = session;
        _dispatch = dispatch;
    }

    /// <inheritdoc />
    public IReadOnlyList<UserMessage> NextTurn => Current().NextTurn;

    /// <inheritdoc />
    public IReadOnlyList<UserMessage> NextStep => Current().NextStep;

    /// <inheritdoc />
    public bool HasPending
    {
        get
        {
            var state = Current();
            return state.NextTurn.Count > 0 || state.NextStep.Count > 0;
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_gate)
        {
            // 顺序是契约：先 next-step 后 next-turn。上游这么做是因为"丢弃通知"的到达顺序
            // 要与用户看到的队列层次一致（步内的输入比下一个回合的更"靠前"）。
            _ = Splice(InboxTarget.NextStep, 0, NextStep.Count, []);
            _ = Splice(InboxTarget.NextTurn, 0, NextTurn.Count, []);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<UserMessage> Claim(InboxTarget target, long turn)
    {
        lock (_gate)
        {
            var claimed = new List<UserMessage>(Mutate(InboxTarget.NextStep, 0, NextStep.Count, [], discardRemoved: false));
            if (target == InboxTarget.NextTurn)
            {
                claimed.AddRange(Mutate(InboxTarget.NextTurn, 0, 1, [], discardRemoved: false));
            }

            foreach (var message in claimed)
            {
                _dispatch.Emit(AgentInboxEvents.Claimed, message, turn);
            }

            return claimed;
        }
    }

    /// <inheritdoc />
    public void Append(InboxTarget target, UserMessage message)
    {
        lock (_gate)
        {
            // ⚠️ 坐标必须在**锁内**读：它要跟落盘那一条 splice 落在同一个临界区里，
            // 否则算出来的长度可能已经被另一条改动带走了。
            _ = Splice(target, Current().ListFor(target).Count, 0, [message]);
        }
    }

    /// <inheritdoc />
    public void Prepend(InboxTarget target, UserMessage message) =>
        _ = Splice(target, 0, 0, [message]);

    /// <inheritdoc />
    public bool Replace(MessageId messageId, UserMessage newMessage)
    {
        ArgumentNullException.ThrowIfNull(newMessage);

        if (Locate(messageId) is not { } location)
        {
            return false;
        }

        _ = Splice(location.Target, location.Index, 1, [newMessage]);
        return true;
    }

    /// <inheritdoc />
    public bool Remove(MessageId messageId)
    {
        if (Locate(messageId) is not { } location)
        {
            return false;
        }

        _ = Splice(location.Target, location.Index, 1, []);
        return true;
    }

    /// <inheritdoc />
    public IReadOnlyList<UserMessage> Splice(
        InboxTarget target,
        int start,
        int deleteCount,
        IReadOnlyList<UserMessage> inserted) =>
        Mutate(target, start, deleteCount, inserted, discardRemoved: true);

    /// <summary>在两条列表里按身份找一条消息（先 next-turn 后 next-step）。</summary>
    private (InboxTarget Target, int Index)? Locate(MessageId messageId)
    {
        var state = Current();
        foreach (var target in new[] { InboxTarget.NextTurn, InboxTarget.NextStep })
        {
            var list = state.ListFor(target);
            for (var index = 0; index < list.Count; index++)
            {
                if (list[index].Id == messageId)
                {
                    return (target, index);
                }
            }
        }

        return null;
    }

    /// <summary>读当前状态并解码成消息（每次都是新的快照，见 `C238`）。</summary>
    /// <exception cref="InvalidOperationException">这个键的注册没在生效。</exception>
    private InboxState Current()
    {
        if (!_projections.TryGetState(_session, InboxProjectionUnit.ProjectionKey, out var node))
        {
            throw new InvalidOperationException(
                $"agent \"{_session.Id.Value}\" cannot read inbox state: "
                + "its projection registration is not active");
        }

        if (node is not JsonObject state)
        {
            throw new InvalidOperationException("inbox projection state must be a JSON object");
        }

        return new InboxState(
            ReadMessages(state, InboxTarget.NextTurnValue),
            ReadMessages(state, InboxTarget.NextStepValue));
    }

    private static IReadOnlyList<UserMessage> ReadMessages(JsonObject state, string key)
    {
        if (state[key] is not JsonArray array)
        {
            throw new InvalidOperationException($"inbox projection state is missing {key}");
        }

        var messages = new List<UserMessage>(array.Count);
        for (var index = 0; index < array.Count; index++)
        {
            messages.Add(SessionMessageNode.ReadUser(
                array[index] ?? throw new InvalidOperationException($"inbox {key}[{index}] is null"),
                $"inbox {key}[{index}]"));
        }

        return messages;
    }

    /// <summary>归一化一次改动、校验身份、落日志、发通知。</summary>
    private IReadOnlyList<UserMessage> Mutate(
        InboxTarget target,
        int start,
        int deleteCount,
        IReadOnlyList<UserMessage> inserted,
        bool discardRemoved)
    {
        ArgumentNullException.ThrowIfNull(inserted);

        lock (_gate)
        {
            var state = Current();
            var inbox = state.ListFor(target);

            // 归一化只有两支：负数从尾部数、两端夹紧。上游还有 Math.trunc 与 NaN→0 两支，
            // 那是 JS 的数字语义；本仓的参数是 int，"1.5 条"根本表达不出来（`C238`）。
            var actualStart = start < 0 ? Math.Max(inbox.Count + start, 0) : Math.Min(start, inbox.Count);
            var actualDeleteCount = Math.Min(Math.Max(deleteCount, 0), inbox.Count - actualStart);
            if (actualDeleteCount == 0 && inserted.Count == 0)
            {
                return [];
            }

            var candidate = new List<UserMessage>(inbox);
            candidate.RemoveRange(actualStart, actualDeleteCount);
            candidate.InsertRange(actualStart, inserted);

            // 身份唯一性跨两条列表：扫描顺序是**整份状态的自然顺序**（`next-turn` 恒在前），
            // 不是"被改的那条在前"。报错取先撞上的那个 id，所以顺序会改变报出的是哪一个。
            // ⚠️ 这条我在实现时写反过一次，注释跟着写反了——上游 `mutate` 的两支
            // （`[...candidate, ...state['next-step']]` 与 `[...state['next-turn'], ...candidate]`）
            // 都是 `next-turn` 在前。
            var other = state.ListFor(Other(target));
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var message in target == InboxTarget.NextTurn ? candidate : other)
            {
                Unique(ids, message);
            }

            foreach (var message in target == InboxTarget.NextTurn ? other : candidate)
            {
                Unique(ids, message);
            }

            var removed = new List<UserMessage>(actualDeleteCount);
            for (var index = 0; index < actualDeleteCount; index++)
            {
                removed.Add(inbox[actualStart + index]);
            }

            var splice = new AgentInboxSplicedEvent(target, actualStart, inserted)
            {
                RemovedCount = actualDeleteCount == 0 ? null : actualDeleteCount,
                Canceled = discardRemoved && actualDeleteCount > 0,
            };

            var committed = _session.Append(splice);

            if (discardRemoved)
            {
                foreach (var message in removed)
                {
                    _dispatch.Emit(AgentInboxEvents.Discarded, message);
                }
            }

            foreach (var message in committed.Inserted)
            {
                _dispatch.Emit(AgentInboxEvents.Inserted, message);
            }

            return removed;
        }
    }

    private static void Unique(HashSet<string> ids, UserMessage message)
    {
        if (!ids.Add(message.Id.Value))
        {
            throw new InvalidOperationException($"message \"{message.Id.Value}\" is already pending");
        }
    }

    private static InboxTarget Other(InboxTarget target) =>
        target == InboxTarget.NextTurn ? InboxTarget.NextStep : InboxTarget.NextTurn;
}

/// <summary>按目标取列表的小工具（两条列表只有两个名字，别在四处各写一次三元表达式）。</summary>
internal static class InboxStateExtensions
{
    /// <summary>取一条列表。</summary>
    /// <param name="state">状态。</param>
    /// <param name="target">目标。</param>
    /// <returns>消息列表。</returns>
    public static IReadOnlyList<UserMessage> ListFor(this InboxState state, InboxTarget target)
    {
        ArgumentNullException.ThrowIfNull(state);

        return target == InboxTarget.NextTurn ? state.NextTurn : state.NextStep;
    }
}
