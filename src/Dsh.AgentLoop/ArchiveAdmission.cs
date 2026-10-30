namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Session;

/// <summary>归档准入的 <c>turn</c> 一族（上游 <c>src/archive-admission.ts</c>，38 行）。</summary>
/// <remarks>
/// <para>
/// <b>它回答两件事，而两件事的方向相反。</b> <c>workspace/session-activity</c> 问"还能不能归档"，
/// 答"跑着就报一条 <c>turn</c>"；<c>workspace/session-stop</c> 是调用方已经决定"连活一起停"，
/// 于是这个提供方替它按一次停止键。<b>回答与动作是两条事件</b>，把它们合成一条会让
/// "只问不停"这条路径无处可写。
/// </para>
/// <para>
/// <b>取消不带 <see cref="CancelOptions.KeepInbox"/>，这是与用户按停止键唯一的差别。</b>
/// 用户按停止是"这一回合停下，排队的活留着"；归档是"这个会话要走了，排队的活跟着走"——
/// 后者会落一条 <c>canceled</c> 的 inbox 拼接，前者不会。两种取消的**日志形状**不同，
/// 所以这里必须传 <see langword="null"/> 而不是 <c>new CancelOptions()</c>
/// （那个的 <c>KeepInbox</c> 默认是 <see langword="false"/>，值一样，但"我没提这件事"
/// 与"我明确说不要保留"在读代码时不是一件事）。
/// </para>
/// <para>
/// <b>两处都不等结算。</b> 上游的注释写得很直白：<c>Nothing is awaited to settlement</c>。
/// 归档这条路是"文档已经落盘了才来问要不要停"，等它结算就等于把一次归档挂在
/// 一个可能永不结束的回合上。
/// </para>
/// </remarks>
public static class ArchiveAdmission
{
    /// <summary>把 <c>turn</c> 一族的两个监听器挂到 <paramref name="ctx"/> 的 fiber 上。</summary>
    /// <param name="ctx">注册上下文；两个监听器活得和它的 fiber 一样久。</param>
    /// <param name="lookup">按会话 id 找活着代理的查询。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>收一个查询委托，而不是一个注册表。</b> 上游的签名就是这样，本仓保留它：
    /// 于是这一片的三条判据**不需要一个真的注册表就能立住**（给一个字典当查询即可），
    /// 而注册表本体那 14 条判据才需要它。这也是本片能从 <c>AgentRegistry</c> 里先切出来的原因。
    /// </para>
    /// <para>
    /// <b>查不到、或者查到的代理不 <see cref="AgentStatus.Running"/>，都算"没有活"。</b>
    /// 没有活代理的冷会话是最常见的情形，它必须静默地放行归档。
    /// </para>
    /// </remarks>
    public static void InstallTurnArchiveAdmission(Context ctx, Func<SessionId, IAgent?> lookup)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(lookup);

        ctx.On(WorkspaceEventNames.SessionActivity, args => AnswerAsync(lookup, args));

        ctx.On(
            WorkspaceEventNames.SessionStop,
            args =>
            {
                var request = (SessionActivityRequest)args[0]!;
                var agent = lookup(request.SessionId);
                if (agent?.Status == AgentStatus.Running)
                {
                    agent.Cancel(new UserAgentCancel());
                }

                return null;
            });
    }

    /// <summary>答一次"还能不能归档"，把自己的 <c>turn</c> 条目前置到后面那些条目之前。</summary>
    /// <param name="lookup">按会话 id 找活着代理的查询。</param>
    /// <param name="args">监听器参数：请求在前，<c>next</c> 在最后。</param>
    /// <returns>合成的活动清单。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 状态快照在读 <c>next()</c> <u>之前</u>。</b> 上游写的是
    /// <c>const running = lookup(...)?.status === 'running'</c> 然后才 <c>await next()</c>。
    /// 这个顺序不是随手写的：内层提供方跑起来之后状态可能已经变了（它自己可能就是那个
    /// 把回合收掉的人），而这次答复讲的是"**问到这一刻**还有什么在跑"。
    /// 把查询挪到 <c>next()</c> 之后，答案会随内层实现而漂移——不报错，只是偶尔少报一条。
    /// </para>
    /// <para>
    /// <b>不跑的时候也要 <c>await next()</c>。</b> 早返回会让内层提供方的条目整批消失，
    /// 于是"这个会话没有代理在跑"被读成"这个会话什么在跑都没有"——而它的任务可能正在跑。
    /// </para>
    /// <para>
    /// <b>用 <see cref="AgentEvents.SettleAsync{T}"/> 摊平内层的返回值。</b> 那条瀑布的内层
    /// 交回来的既可能是 <c>Task&lt;IReadOnlyList&lt;SessionActivity&gt;&gt;</c>（一个真的异步提供方），
    /// 也可能就是清单本身（一个直接返回值的提供方），还可能是别的监听器包过的
    /// <c>Task&lt;object&gt;</c>。三种形状在这里都要认——这与一个代理事件瀑布遇到的是同一个问题，
    /// 所以共用那个三分支的摊平器，而不是再抄第四份。
    /// </para>
    /// </remarks>
    private static object? AnswerAsync(Func<SessionId, IAgent?> lookup, object?[] args)
    {
        var request = (SessionActivityRequest)args[0]!;
        var next = (Func<object?>)args[^1]!;

        var running = lookup(request.SessionId)?.Status == AgentStatus.Running;

        return Answer(running, next);
    }

    /// <summary>先把内层的清单等回来，再决定要不要前置自己那一条。</summary>
    /// <param name="running">快照下来的"在跑"。</param>
    /// <param name="next">内层行为。</param>
    /// <returns>合成的清单。</returns>
    private static async Task<object?> Answer(bool running, Func<object?> next)
    {
        var rest = await AgentEvents
            .SettleAsync<IReadOnlyList<SessionActivity>>(next())
            .ConfigureAwait(false);

        if (!running)
        {
            return rest;
        }

        var composed = new List<SessionActivity>(rest.Count + 1)
        {
            new() { Kind = SessionActivityKinds.Turn },
        };
        composed.AddRange(rest);
        return composed;
    }
}
