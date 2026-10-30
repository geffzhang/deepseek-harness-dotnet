namespace Dsh.AgentLoop;

using Dsh.Session;

/// <summary>一份代理日志怎么交代它消耗掉的那些活（上游 <c>ConsumedWork</c>）。</summary>
/// <param name="End">最后那个对消耗掉的活有交代的已关闭回合；没有任何回合关在活上时缺席。</param>
/// <param name="DroppedUnrun">那个回合之后，有没有被接受的活被取消出队、一次都没跑。</param>
public sealed record ConsumedWork(TurnEndEvent? End, bool DroppedUnrun);

/// <summary>把一份代理日志折成"它怎么交代消耗掉的活"（上游 <c>foldConsumedWork</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么光看回合与步的词汇答不出这件事。</b> 一个在第一步之前就停下来的回合，
/// 留下的 <c>turn/end</c> 与"拒绝"或"空认领"产生的平衡空回合**形状完全一样**。
/// 只看回合，要么把被砍短的活记成做完了，要么把每一个空操作都判成有罪。
/// 缺的那个事实在 inbox 自己的记录里：<c>agent/inbox/spliced</c> 带着
/// <c>removedCount</c>，而一次取消带着 <c>outcome: 'canceled'</c>——
/// 前者把"回合领走了输入"与"活被丢下没跑"分开。
/// </para>
/// <para>
/// <b>单趟，而且每个输入都是日志本身。</b> 上游特意把这条写进注释：调用方**不必**在取消之前
/// 先采样活状态。于是"谁发起的取消"（属主的拆除、祖先的打断、卸载中的插件）
/// 读出来的都是同一份交代。反过来说，任何一处"取消前先读一眼内存"的实现都会在
/// 恰好那一刻没有观察者时给出另一个答案。
/// </para>
/// <para>
/// <b>可以喂整份日志，也可以喂一个被拥有的后缀。</b> 后缀从回合中间开始时，
/// 那条认领会落在"没有开着的回合"上——那一支必须记成**不属于任何回合**，
/// 而不是记到最近那个已关闭的回合头上。
/// </para>
/// </remarks>
public static class ConsumedWorkFold
{
    /// <summary>折一份日志。</summary>
    /// <param name="events">要折的日志，或一个被拥有的后缀。</param>
    /// <returns>关在活上的那个交代回合，以及它之后有没有活被丢下没跑。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> 为 <see langword="null"/>。</exception>
    public static ConsumedWork Fold(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        var stepped = new HashSet<long>();
        var claimed = new HashSet<long>();
        long? open = null;
        TurnEndEvent? end = null;
        var droppedUnrun = false;

        foreach (var sessionEvent in events)
        {
            switch (sessionEvent)
            {
                case TurnStartEvent start:
                    open = start.Turn;
                    break;

                case StepStartEvent step:
                    stepped.Add(step.Turn);
                    break;

                case AgentInboxSplicedEvent spliced:
                {
                    // 只插不删的拼接（入队）不交代任何活的去向。
                    if (spliced.RemovedCount is null)
                    {
                        break;
                    }

                    if (spliced.Canceled)
                    {
                        // 替换会把活换个身份继续待着，所以只有"什么都没留下"的取消才算丢下。
                        droppedUnrun |= spliced.Inserted.Count == 0;
                    }
                    else if (open is { } turn)
                    {
                        // 认领是循环自己在步边界上的读，永远发生在某个回合里面。
                        claimed.Add(turn);
                    }

                    break;
                }

                case TurnEndEvent closing:
                {
                    open = null;

                    // ⚠️ 短路求值是有意的：走进过一步的回合无条件算交代，
                    // 于是"它有没有认领过"这件事不必再问。
                    if (stepped.Remove(closing.Turn)
                        || (claimed.Remove(closing.Turn) && AccountsForClaim(closing.Reason)))
                    {
                        end = closing;

                        // 这个回合关闭之前丢下的活，由它自己的结束方式交代；
                        // 只有**之后**再丢的才仍然没人认。
                        droppedUnrun = false;
                    }

                    break;
                }
            }
        }

        return new ConsumedWork(end, droppedUnrun);
    }

    /// <summary>一个领过输入、却一步都没走到的回合，它的结束方式算不算交代了那份输入。</summary>
    /// <param name="reason">日志里记下的结束方式。</param>
    /// <returns>算不算。</returns>
    /// <remarks>
    /// <para>
    /// <b>只有 <c>completed</c> 不算。</b> 它的认领在关闭之前被改写过，于是它手上已经没有要跑的活。
    /// <c>blocked</c> 算：那次前步否决把领到的消息丢掉了，那份活永远不会跑。
    /// </para>
    /// <para>
    /// <b>其余一律算，包括本仓枚举里那两个"到不了"的变体。</b> 上游的 <c>default</c> 分支写着
    /// <c>return true</c>：<c>max-tokens</c> 需要一步、会在调用之前短路；<c>forked</c> 只出现在
    /// 种子历史里。更要紧的是那句"<c>TurnEndReasonMap</c> 可合并扩展，于是后端加进来的变体
    /// 列不出来"——**一个叫不出名字的结束方式压在消耗掉的活上，绝不能读成成功**。
    /// 本仓把它写成"除了 <see cref="CompletedTurnEnd"/> 都算"，与上游同一条口径。
    /// </para>
    /// </remarks>
    private static bool AccountsForClaim(TurnEndReason reason) => reason is not CompletedTurnEnd;
}
