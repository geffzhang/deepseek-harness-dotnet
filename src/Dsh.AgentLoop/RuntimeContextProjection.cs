namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 跟着"最后一条留存的运行时上下文快照"走，但**不拥有那次提交**
/// （上游 <c>packages/core/agent-loop/src/runtime-context.ts</c> 的 <c>RuntimeContextProjection</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三态，不是两态。</b> 上游的 <c>retained</c> 是
/// <c>{seq,text} | null | undefined</c>：<c>undefined</c> 表示"这份日志里从来没有过一条快照"，
/// <c>null</c> 表示"有过，但现在没有留存的"。这一位差别全在 <c>project</c> 的第一行：
/// 从来没有过、且这次渲染出来也是空 ⇒ **什么都不做**（第一次进入时不该往日志里写一句
/// "没有运行时上下文"）；已经有过、现在渲染为空 ⇒ 要写那句 <see cref="Cleared"/>。
/// 本仓用 <c>_seen</c> ＋ <c>Retained?</c> 两个字段表达，合并成一个可空值就表达不出来。
/// </para>
/// <para>
/// <b>⚠️ 恢复阶段的扫描方向是"新到旧"，而且第一条命中就停。</b> 表面上有多个留存节点时，
/// 生效的是**最新**那条（后面那条遮蔽前面那条）。写成"旧到新"会挑中最老的那条，
/// 于是第一次 <c>project</c> 就判定"文本变了"，多写一条快照——不报错，只是日志里多了一行。
/// </para>
/// <para>
/// <b>订阅在构造里发生，句柄由本对象持有。</b> 上游的 <c>ctx.on</c> 把 effect 挂在调用方的
/// fiber 上，谁也不需要显式摘；C# 里没有这样的所有权，于是本对象实现 <see cref="IDisposable"/>
/// 并在里面摘掉监听器（<c>C240</c>）。这与 <c>SessionPreparation</c> 的做法一致：
/// 上游"随 fiber 卸载"在这里就是 <c>using</c>。
/// </para>
/// </remarks>
public sealed class RuntimeContextProjection : IDisposable
{
    /// <summary>渲染为空时写进日志的那句话（上游字面量）。</summary>
    public const string Cleared = "Current runtime context: none. Earlier runtime-context snapshots no longer apply.";

    private readonly Session _session;
    private readonly IEffectHandle _subscription;

    /// <summary>这份日志里是否出现过至少一条归本投影管的快照（上游的"不是 undefined"）。</summary>
    private bool _seen;

    /// <summary>最后一条留存快照；<see langword="null"/> 表示有过但现在不留存。</summary>
    private Retained? _retained;

    /// <summary>先恢复一次状态，然后跟着权威的会话事件走。</summary>
    /// <param name="ctx">代理级的事件上下文。</param>
    /// <param name="session">接收投影消息的会话。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>恢复写在订阅之前（照上游），但本仓**测不出**这个顺序的差别。</b> 恢复阶段一条事件都不产生，
    /// 所以两条顺序给出同一份状态——变异 M22（先订阅再恢复）实测**绿**，脚本里明写"不可观测"。
    /// 之所以照抄上游而不是随便挑一个：真出现"构造期间有事件在别的线程进来"时，
    /// 先恢复能让"日志里的最新"不覆盖"刚来的那条"；而现在没有这样的输入，
    /// 这里的顺序与那句理由都是**未经实测的**，不当判据用。
    /// </remarks>
    public RuntimeContextProjection(Context ctx, Session session)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        Restore(session);
        _subscription = ctx.On(SessionStore.EventEvent, OnSessionEvent);
    }

    /// <summary>只在留存值真的不同时造一条未提交的快照。</summary>
    /// <param name="current">完整渲染出来的动态上下文。</param>
    /// <param name="sections">形成本次快照的具名贡献。</param>
    /// <returns>候选的用户消息；不需要更新时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>"清空"那句话本身也要落一条消息。</b> 从没写过快照的会话在清空时不能被写成
    /// "没有运行时上下文"——那会让模型收到一句它从来没被告知过的事件的结论。
    /// 反过来，清空之后再清空**不重复写**：留存值这时就是那句话，比较相等即返回。
    /// </remarks>
    public UserMessage? Project(string current, IReadOnlyList<ContextSnapshotSection> sections)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(sections);

        if (!_seen && current.Length == 0)
        {
            return null;
        }

        var snapshot = current.Length == 0 ? Cleared : current;
        if (string.Equals(_retained?.Text, snapshot, StringComparison.Ordinal))
        {
            return null;
        }

        // 清空那句话没有贡献方可归属，所以不带 form；有贡献时 form 是 `snapshot`。
        var source = sections.Count == 0
            ? new RuntimeContextMessageSource()
            : new RuntimeContextMessageSource { Form = new SnapshotMessageSourceForm(sections) };

        return Messages.CreateUserMessage([new TextBlock(snapshot)], source);
    }

    /// <inheritdoc />
    public void Dispose() => _subscription.Dispose();

    /// <summary>从日志里挑出最后一条仍然在表面上的快照。</summary>
    /// <param name="session">会话。</param>
    private void Restore(Session session)
    {
        var surface = new HashSet<SessionSeq>(session.Surface.Nodes);
        var events = session.SnapshotEvents();

        for (var index = events.Count - 1; index >= 0; index--)
        {
            if (events[index] is not UserMessageEvent user || !IsOwned(user.Message))
            {
                continue;
            }

            // ⚠️ 这一行在"在不在表面上"之前。被遮蔽的快照也要把 undefined 变成 null：
            // 上游问的是"有没有过"，不是"现在还能不能看见"。放到后面去，一次压缩之后的
            // 会话就会被当成"从没有过快照"，于是清空时不写那句话。
            _seen = true;

            if (surface.Contains(events[index].Seq))
            {
                _retained = new Retained(events[index].Seq, TextOf(user.Message));
                break;
            }
        }
    }

    /// <summary>跟着一条 <c>session/event</c> 更新留存值。</summary>
    /// <param name="args"><c>[session, event]</c>。</param>
    /// <returns>恒为 <see langword="null"/>（这是通知，不是可拦截的钩子）。</returns>
    /// <remarks>
    /// <b>身份过滤不是可选的。</b> 监听器挂在上下文上，同一个上下文里所有会话的事件都会到这里；
    /// 不滤掉别的会话，症状是"另一个窗口的活动把本窗口的快照状态改了"——而它只在
    /// **下一次** <c>project</c> 时表现为"莫名其妙的重复快照"。
    /// </remarks>
    private object? OnSessionEvent(object?[] args)
    {
        if (args.Length < 2 || !ReferenceEquals(args[0], _session) || args[1] is not SessionEvent sessionEvent)
        {
            return null;
        }

        if (sessionEvent is UserMessageEvent user && IsOwned(user.Message))
        {
            _seen = true;
            _retained = new Retained(sessionEvent.Seq, TextOf(user.Message));
        }
        else if (_retained is { } retained
            && SessionSurfaceGuards.IsReplacementSurfaceEvent(sessionEvent)
            && (sessionEvent as CitingSurfaceSessionEvent)?.SourceEventSeqs?.Contains(retained.Seq) == true)
        {
            // 遮蔽了留存节点 ⇒ 不再留存，但**不是**"从没有过"（`_seen` 保持不变）。
            _retained = null;
        }

        return null;
    }

    /// <summary>这条用户消息是不是本投影产出的。</summary>
    /// <param name="message">消息。</param>
    /// <returns>它是不是运行时上下文快照。</returns>
    /// <remarks>
    /// <b>按 <c>kind</c> 认，不按类型认。</b> 上游判的是 <c>message.source.kind === 'runtime-context'</c>；
    /// 本仓的 <see cref="OpaqueMessageSource"/> 在读到一份不认识的来源时也保留原始
    /// <c>kind</c>，于是"读回来的一份迁移产物"与"刚写进去的那条"会被同样认出来——
    /// 这正是恢复阶段需要的：它读的全是日志里反序列化出来的对象。
    /// </remarks>
    private static bool IsOwned(UserMessage message) =>
        string.Equals(message.Source.Kind, RuntimeContextMessageSource.KindValue, StringComparison.Ordinal);

    /// <summary>一条消息唯一那个文本块的内容；不是"恰好一个文本块"时为 <see langword="null"/>。</summary>
    /// <param name="message">消息。</param>
    /// <returns>那句话，或 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>多块快照的文本是 <see langword="null"/>，于是它永远不等于任何渲染结果。</b>
    /// 后果是下一次 <c>project</c> 一定再写一条——这是上游的行为，不是本仓的疏漏：
    /// 快照本来就只有一块，多块的只可能来自别人手写的日志。
    /// </remarks>
    private static string? TextOf(Message message) =>
        message.Content is [TextBlock { Text: var text }] ? text : null;

    /// <summary>一条留存快照：序号与它读得出的一句话。</summary>
    /// <param name="Seq">它在日志里的位置。</param>
    /// <param name="Text">那句话；读不出时为 <see langword="null"/>。</param>
    private readonly record struct Retained(SessionSeq Seq, string? Text);
}
