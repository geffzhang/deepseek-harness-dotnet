namespace Dsh.Session;

/// <summary>在一个确切的事件前缀上构造 fork 种子（上游 <c>fork.ts</c>，30 行）。</summary>
/// <remarks>
/// <para>
/// <b>三件事，顺序即契约。</b> 先切前缀（含边界那条），再把继承切点标出来，
/// 最后用 <c>forked</c> 原因给未闭合的尾部补合成事件。合成事件必须在标记**之后**算，
/// 因为 <see cref="SessionRepair.OpenTurnClosers"/> 是从最后一条事件往后接序号的——
/// 先算会让标记插进合成事件的中间，而那正是一条读不回来的日志。
/// </para>
/// <para>
/// <b>标记的时刻复用边界事件的时刻，不自造一个。</b> 自造要么落在过去（伪造历史），
/// 要么落在未来（比真实事件还晚）。上游这一行写得很硬：<c>time: events[boundary].time</c>。
/// </para>
/// <para>
/// <b>已闭合的步与回合原样保留。</b> 包括已经失败、本来就缺结果的工具调用——
/// 补一个"结果"上去会把一次真实的失败改写成一次成功的幻觉。
/// </para>
/// </remarks>
public static class SessionForkSeed
{
    /// <summary>复制一段含端点的事件前缀，标出继承切点，并用 fork 原因关掉未闭合的尾部。</summary>
    /// <param name="events">序号从零连续排列的源日志。</param>
    /// <param name="boundary">子会话继承到的源事件序号（含）。</param>
    /// <returns>
    /// 一份新数组：源事件对象原样保留，后面跟着继承标记，再后面跟着合成关闭事件。
    /// 合成的那几条**不**计入 <c>inheritedEventCount</c>。
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="boundary"/> 不是 <paramref name="events"/> 里的有效位置。
    /// </exception>
    /// <remarks>
    /// <b>边界由调用方先校验。</b> 上游的注释是 "The caller validates that the boundary is an
    /// existing contiguous event seq"——所以这一条不在这里编文案，而是用越界异常表达。
    /// <c>SessionStore.fork</c> 那一边（B3.1e）才把它翻译成 <c>INVALID_BOUNDARY</c>。
    /// </remarks>
    public static IReadOnlyList<SessionEvent> Build(IReadOnlyList<SessionEvent> events, SessionSeq boundary)
    {
        ArgumentNullException.ThrowIfNull(events);

        if (boundary.Value >= events.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(boundary),
                boundary.Value,
                $"fork boundary {boundary} does not exist in a {events.Count}-event log");
        }

        if (events[(int)boundary.Value].Seq != boundary)
        {
            throw new ArgumentOutOfRangeException(
                nameof(boundary),
                boundary.Value,
                $"fork boundary {boundary} does not match a contiguous event seq");
        }

        var prefix = new List<SessionEvent>((int)boundary.Value + 1);
        for (var index = 0; index <= boundary.Value; index++)
        {
            prefix.Add(events[index]);
        }

        prefix.Add(new SessionEndSeedEvent(Inherited: true)
        {
            Seq = new SessionSeq(boundary.Value + 1),
            Time = events[(int)boundary.Value].Time,
        });

        prefix.AddRange(SessionRepair.OpenTurnClosers(prefix, OpenTurnCloseCause.Forked));
        return prefix;
    }
}
