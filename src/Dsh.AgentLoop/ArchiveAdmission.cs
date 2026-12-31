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

    /// <summary>
    /// 归档准入的 <c>subagent</c> 一族（上游 <c>archive-admission.ts</c> 的
    /// <c>installSubagentArchiveAdmission</c>）：回答 <c>workspace/session-activity</c> 时报出
    /// 这个会话还在跑的子代理后代，回答 <c>workspace/session-stop</c> 时把它们像父代理那样逐个取消。
    /// </summary>
    /// <param name="ctx">注册上下文；两个监听器活得和它的 fiber 一样久。</param>
    /// <param name="list">枚举全部活代理的查询（上游读 <c>ctx.agents.list()</c>）。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>收一个枚举委托，而不是一个注册表</b>——与 <see cref="InstallTurnArchiveAdmission"/>
    /// 收查询委托是同一个理由：这一片判的每一件事只跟"给一列代理、给一个根"有关，
    /// 注册表只是它的装配者。生产装配在 <see cref="SubagentRuntime"/> 的构造里
    /// （上游是 <c>ctx.inject(['agents'], agentsCtx => install(agentsCtx))</c>），运行时惰性解析注册表。
    /// </para>
    /// <para>
    /// <b>血缘按耐久头字段走，深度不限。</b> 子会话的头写着父会话并带 <c>origin: subagent</c>；
    /// fork 共享血缘字段而不带 origin，是独立会话，永远不拖住它的来源。血缘按数据读，
    /// 损坏的头链成环也只访问一次——报告要终止，不能挂死。
    /// </para>
    /// </remarks>
    public static void InstallSubagentArchiveAdmission(Context ctx, Func<IReadOnlyList<IAgent>> list)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(list);

        ctx.On(WorkspaceEventNames.SessionActivity, args => AnswerSubagentsAsync(list, args));
        ctx.On(
            WorkspaceEventNames.SessionStop,
            args =>
            {
                var request = (SessionActivityRequest)args[0]!;
                foreach (var child in RunningDescendants(list(), request.SessionId))
                {
                    try
                    {
                        child.Cancel(new ParentAgentCancel());
                    }
                    catch (Exception error)
                    {
                        // 一个孩子拒绝取消，不能让它的兄弟替一个已归档的父继续跑。
                        ctx.Logger.Log(
                            LogLevel.Warning,
                            $"subagent: cancelling \"{child.Id}\" for an archived Session failed: {error}");
                    }
                }

                return null;
            });
    }

    /// <summary>答一次"还有什么子代理在跑"，把自己的条目前置到后面那些条目之前。</summary>
    /// <remarks>
    /// <b>状态快照同样在读 <c>next()</c> 之前。</b> 与 <c>turn</c> 族同一条纪律：这次答复讲的是
    /// "问到这一刻"还有什么在跑。没有在跑的后代时只放行内层，不报一条空族。
    /// </remarks>
    private static async Task<object?> AnswerSubagentsAsync(Func<IReadOnlyList<IAgent>> list, object?[] args)
    {
        var request = (SessionActivityRequest)args[0]!;
        var next = (Func<object?>)args[^1]!;

        var running = RunningDescendants(list(), request.SessionId);

        var rest = await AgentEvents
            .SettleAsync<IReadOnlyList<SessionActivity>>(next())
            .ConfigureAwait(false);
        if (running.Count == 0)
        {
            return rest;
        }

        var composed = new List<SessionActivity>(rest.Count + 1)
        {
            new()
            {
                Kind = SessionActivityKinds.Subagent,
                Items = running.Select(Describe).ToList(),
            },
        };
        composed.AddRange(rest);
        return composed;
    }

    /// <summary>
    /// 按耐久血缘找还在回合里的子代理后代：头写着父会话并带 subagent origin 的活代理，
    /// 任意深度；只有 <see cref="AgentStatus.Running"/> 的进报告。
    /// </summary>
    private static IReadOnlyList<IAgent> RunningDescendants(IReadOnlyList<IAgent> agents, SessionId rootId)
    {
        var childrenOf = new Dictionary<SessionId, List<IAgent>>();
        foreach (var agent in agents)
        {
            var header = agent.Session.Header;
            if (header.ParentSession is not { } parent || !header.IsSubagentOrigin)
            {
                continue;
            }

            if (!childrenOf.TryGetValue(parent, out var siblings))
            {
                childrenOf[parent] = siblings = [];
            }

            siblings.Add(agent);
        }

        var running = new List<IAgent>();
        var pending = new Queue<SessionId>();
        var visited = new HashSet<SessionId>();
        pending.Enqueue(rootId);
        while (pending.Count > 0)
        {
            var parentId = pending.Dequeue();
            if (!visited.Add(parentId) || !childrenOf.TryGetValue(parentId, out var children))
            {
                continue;
            }

            foreach (var child in children)
            {
                if (child.Status == AgentStatus.Running)
                {
                    running.Add(child);
                }

                pending.Enqueue(child.Id);
            }
        }

        return running;
    }

    /// <summary>
    /// 活动条目：子代理的 id，加上它描述符里的耐久创建标签。描述符缺席或损坏时只报 id——
    /// 损坏的描述符是子会话的数据损伤，报告仍然要能点名这个孩子。
    /// </summary>
    /// <remarks>
    /// <b>标签直接读活会话自己的事件。</b> 上游经 <c>sessionQuery.observeSession(...)</c> 取一份
    /// 观察再按继承切点切片；本仓手里已经是活代理，<see cref="Session.OwnEvents"/> 就是
    /// "切掉继承前缀之后的自己"，等价后果相同（形态差，不新增号）。
    /// </remarks>
    private static SessionActivityItem Describe(IAgent child)
    {
        try
        {
            var label = SubagentDescriptors.Fold(child.Session.OwnEvents())?.Label;
            return label is { } name
                ? new SessionActivityItem(child.Id.Value) { Label = name }
                : new SessionActivityItem(child.Id.Value);
        }
        catch (Exception)
        {
            return new SessionActivityItem(child.Id.Value);
        }
    }
}
