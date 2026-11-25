using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

namespace Dsh.Sdk;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:242` 的
/// `const rec = this.sessions.get(params.sessionId)` 那张「本服务拥有的会话表」。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **它是依赖倒置接缝，不是 `IAgent` 的替身。** 上游 `wait` 拿到 `rec` 之后还要
/// `agent.whenIdle()` 与 `subagents.waitForChildren`，那些仍是 `N016` 的 `gap`；
/// 本仓此刻只需要回答「这条 sessionId 在不在表里」，把「未知会话」这一格准入落到真入口。
/// 直接造一个完整 `IAgent` 测试替身（`Id`／`Options`／`Inbox`／`Status`／`Ctx`／
/// `Cancel`／`WhenIdleAsync`／维护任务…）是 §198 说的「补夹具」，刻意不做。
/// </para>
/// <para>
/// ⚠️ **【§416 时效标注】** 按 §337 保留上一段作历史：§415 已证伪
/// 「因此连 <c>agent/status</c> 通知桥都不能落」，§416 进一步把
/// <b>生产目录的真注册表在场档</b>在宿主真入口上闭合 ——
/// `test/Dsh.Sdk.Tests/SdkRegistryBackedDirectoryTests.cs` 五条判据用
/// 与 `Dsh.AgentLoop.Tests/AgentStubs.cs` 同形的轻量 `IAgent` 替身
/// 调 `AgentRegistry.Register`，逐格钉住 `Has` 确实读活表。
/// ⚠️ 本段禁的是 **`IAgent` 的生产替身**（给 `src` 造假实现），
/// 那条判据至今成立、没被推翻；被推翻的只是「测试侧也不能有轻量替身」这个推论。
/// 本片 `src` **行为 0 改动**。
/// </para>
/// <para>
/// ⚠️ **必填，没有默认值**（§396 的同一条纪律）：宿主由
/// <see cref="SdkServer.CreateHandlers(Dsh.Cordis.Context, ISdkImageStore?)"/>
/// 注入 <see cref="AgentRegistrySessionDirectory"/>；直接构造 handler 的低层缝
/// 必须显式给出目录，不让「缺省跳过」变成永久静默降级。
/// </para>
/// </remarks>
public interface ISdkSessionDirectory
{
    /// <summary>这条 SDK 会话 id 当前是否归本服务所有。</summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串。</param>
    /// <returns>在场返回 <see langword="true"/>；缺席返回 <see langword="false"/>。</returns>
    bool Has(string sessionId);

    /// <summary>取这条 SDK 会话 id 对应的活代理。</summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串。</param>
    /// <returns>活代理；不在场时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它与 <see cref="Has"/> 是同一张表的两面</b>：`Has` 回答"在不在"，
    /// 这个方法回答"是哪一个"。`session/prompt` 要后者——**光知道在场不够**，
    /// 还得拿到那个代理才能把消息投进去。
    /// </para>
    /// <para>
    /// <b>⚠️ 上游用 `rec.handle.agent` 取代理，本仓用注册表的 `Get`。</b> 形状差已在
    /// <c>N027</c> 记过（上游是**引用相等**校验，本仓只能"在表里"）；
    /// 这里沿用同一条口径，不额外包装。
    /// </para>
    /// </remarks>
    Dsh.AgentLoop.IAgent? Find(string sessionId);

    /// <summary>
    /// 这条会话当前挂着的那条**没有被后续耐久终点表示**的活失败；没有时 <see langword="null"/>。
    /// </summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串。</param>
    /// <returns>失败本身（原样那个异常），或 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它是上游 <c>SessionRecord.failure</c> 的读取面，必须和 <see cref="Has"/>／
    /// <see cref="Find"/> 放在同一个接缝上。</b> 上游那张表一条记录同时装着
    /// <c>handle</c> 与 <c>failure</c>（<c>server.ts:37-41</c> 的 <c>SessionRecord</c>），
    /// <c>wait</c> 拿到的 <c>rec</c> 一次就带出两者：
    /// <c>const rec = this.sessions.get(id)</c> → <c>rec.handle.agent</c> ＋ <c>rec.failure</c>。
    /// 把失败拆到第二个接缝上，会让"记录还在、失败丢了"成为一种**能编译**的状态——
    /// 那正是本片之前的退化形态（见 <c>N031</c>）。
    /// </para>
    /// <para>
    /// <b>⚠️ 代价是这条接口从"纯查询"变成"查询＋一张活表"。</b> 这是刻意的：上游那张
    /// <c>sessions</c> 也是一张有状态的表，它同样被构造函数里的订阅写。本仓只是把
    /// "写"留在 <see cref="SdkWaitFailureTable"/> 里，接口这面只出"读"。
    /// </para>
    /// </remarks>
    Exception? PendingFailure(string sessionId);

    /// <summary>
    /// <c>shutdown</c> 时释放**本层自己挂上去的**东西（订阅），并交出收集到的失败。
    /// </summary>
    /// <returns>按发生顺序收集到的失败；没有失败时为空列表。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它是上游 <c>this.disposers</c> 排空那一件事的落点（<c>performShutdown</c> 的第 3 件）。</b>
    /// 上游的写法是
    /// <c>while (this.disposers.length &gt; 0) { try { this.disposers.pop()?.() } catch (e) { failures.push(e) } }</c>；
    /// 本仓的等价物是 <see cref="SdkDisposers.DrainAsync"/>。
    /// </para>
    /// <para>
    /// <b>⚠️ 为什么放在这条接缝上，而不是给 <c>SdkInitializeHandler</c> 加一个 <c>Context</c> 参数。</b>
    /// 上游那个数组是服务器对象的字段；本仓没有服务器对象，而 <c>shutdown</c> 是 handler 的方法，
    /// 它唯一能碰到宿主上下文的路径就是自己已有的注入。这条目录是其中**唯一由宿主造、与上下文同生**
    /// 的那一个（<see cref="AgentRegistrySessionDirectory"/> 的构造函数收的就是 <c>Context</c>）。
    /// 给它加必填参数会牵动仓内 <b>51 个</b>构造点，加可选参数则会把"忘了接线"变成永久静默降级
    /// —— 那正是 §396 明确否掉的那条路。
    /// </para>
    /// <para>
    /// <b>⚠️ 这是形状差，不是一比一。</b> 上游的 <c>sessions</c>（一张会话表）与 <c>disposers</c>
    /// （一个待排空数组）是**同一个对象的两个字段**，本仓把后者也压到了前者的替身上。
    /// 记在 <c>N020</c>：接缝由一条变成"一条承载两件事"，代价是这条接口的语义从
    /// "会话表的查询面"扩成"会话表 ＋ 本层生命周期"。换来的是**注入面一个没动**。
    /// </para>
    /// <para>
    /// <b>⚠️ 它必须幂等（第二次调用返回空）。</b> <c>shutdown</c> 的 once 合并保证只跑一次，
    /// 但 <c>ReleaseAsync</c> 自身不该依赖那件事——两次调用的可观察后果应是"只排空一次"。
    /// </para>
    /// </remarks>
    Task<IReadOnlyList<Exception>> ReleaseAsync();
}

/// <summary>
/// 打开一条 SDK 会话：把持久化的会话装载成活代理（上游 <c>openSession</c> 的 resume 一支）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么是一条独立的接缝，而不是给 <see cref="ISdkSessionDirectory"/> 加方法。</b>
/// 目录回答的是"这条 id 归不归本服务"（一个**查询**）；开一条会话是**动作**，
/// 它会写日志、会创建代理、会失败。把动作混进查询接口，会让每个只想判在场的装配点
/// 都被迫提供一个能造代理的东西。
/// </para>
/// <para>
/// <b>⚠️ 路由参数是必填的。</b> 上游 <c>createSession</c> 把 <c>provider</c>／<c>model</c>／
/// <c>reasoningEffort</c>／<c>maxTokens</c> 从**握手时确定的路由**里取——恢复出来的代理
/// 必须用与握手同一个模型，否则一次 <c>resume</c> 会悄悄换掉模型。
/// </para>
/// </remarks>
public interface ISdkSessionOpener
{
    /// <summary>
    /// 恢复一条持久化会话，并把它登记成活代理。
    /// </summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串（同时是持久化会话 id）。</param>
    /// <param name="route">握手时确定的路由。</param>
    /// <returns>一条已完成装载的异步任务。</returns>
    /// <exception cref="InvalidOperationException">会话无法装载（不存在、不可读、已被占用）。</exception>
    Task OpenAsync(string sessionId, SdkInitializeRoute route);
}

/// <summary>
/// 生产实现：把「拥有会话」这件事交给本仓已有的 <see cref="AgentRegistry"/>，
/// 而不是在 SDK 层再维护一张平行表（上游 `this.sessions` 里装的正是活着的
/// `AgentHandle`，`assertLiveAgent` 也查 `ctx.agents.get(...)`）。
/// </summary>
/// <remarks>
/// <para>
/// **服务表是活的**：每次 `Has` 当场 `Get`，不缓存 `AgentRegistry`；
/// 与 §396 的 `SdkLlmRouteValidator` 同一条理由（晚挂载的正对照才钉得住）。
/// `AgentRegistry` 缺席（宿主还没挂 agent-loop）时返回 `false`、不抛 —— 
/// 这正是上游「`sessions` Map 是空的」那个真实初始状态。
/// </para>
/// <para>
/// ⚠️ `SessionId` 是 brand 值类型，构造时不校验存在性；
/// `AgentRegistry.Get` 只按字典键查，不会因此创建任何东西。
/// </para>
/// </remarks>
public sealed class AgentRegistrySessionDirectory : ISdkSessionDirectory
{
    private readonly Context _ctx;
    private readonly SdkWaitFailureTable _failures;
    private readonly SdkDisposers _disposers;

    /// <summary>绑定宿主上下文，并把 <c>session/wait</c> 的失败表挂上。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 构造即挂载（§638）。</b> 上游那张 <c>sessions</c> 表的 <c>failure</c> 字段由
    /// <c>HarnessSdkJsonRpcServer</c> 的**构造函数**订阅 <c>agent/error</c> 与
    /// <c>session/event</c> 来维持——表与订阅同生。本仓没有"服务器对象"，这张目录就是
    /// 那张表，于是"造目录"就是"造表"，两个订阅跟着它一起挂到 <paramref name="ctx"/> 的 fiber 上。
    /// </para>
    /// <para>
    /// <b>⚠️ 为什么不是又一个独立 <c>Mount*</c> 入口。</b> §411／§412／§415 那三条桥是独立入口，
    /// 因为它们需要宿主显式决定"通知往哪写"（`sink` 必填）；这张表**没有出口参数**，
    /// 它就是 <see cref="PendingFailure"/> 的数据源。做成独立入口只会得到一只手能挂、另一只手忘了挂，
    /// 而症状是 <c>wait</c> 静默吞掉失败——本片要消灭的正是这个。
    /// </para>
    /// <para>
    /// <see cref="SdkWaitFailureTable.Attach"/> 幂等：同一个上下文上造两个目录不会订阅两遍。
    /// </para>
    /// </remarks>
    public AgentRegistrySessionDirectory(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _failures = SdkWaitFailureTable.Attach(ctx);

        // ⚠️ 排空集合与失败表同生（上游两者都是服务器构造函数的字段）。
        //    `Attach` 幂等：三个通知桥也各自 Attach 一次，得到的是同一个集合。
        _disposers = SdkDisposers.Attach(ctx);
    }

    /// <inheritdoc />
    public bool Has(string sessionId) => Find(sessionId) is not null;

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ 只有这一处真的碰注册表。</b> `Has` 现在由它派生——两条路走同一个
    /// <c>Get</c>，不会出现"`Has` 说在、`Find` 说不在"的分裂。
    /// </remarks>
    public Dsh.AgentLoop.IAgent? Find(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?.Get(new SessionId(sessionId));
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ 它读的是构造时挂上的那张表，不重新查服务。</b> 表在 <see cref="Attach"/> 里
    /// 已经保证"只有一份"，这里再查一次服务只会得到同一个实例，却多了一条"服务被换掉
    /// 就读到另一张表"的可能路径。
    /// </remarks>
    public Exception? PendingFailure(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _failures.Find(sessionId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ 只排空本层挂的订阅，绝不碰代理。</b> 上游那一段里 `handle.dispose()` 拆的是
    /// **服务器自己创建的**代理；本仓的代理归 <see cref="AgentRegistry"/>（创建者就交给它），
    /// 替它做主会把整个宿主的代理拆掉。所以这里只 `DrainAsync` 待排空集合——
    /// 那里面全是本层自己 <c>ctx.On(...)</c> 出来的句柄。
    /// </remarks>
    public Task<IReadOnlyList<Exception>> ReleaseAsync() => _disposers.DrainAsync();
}

/// <summary>
/// 生产实现：把「恢复会话」交给 <see cref="AgentRegistry.ResumeAsync"/>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 恢复与创建共用注册表那条路，不另建。</b> 上游 <c>createSession</c> 里
/// <c>resume ? ctx.agents.resume(...) : ctx.agents.create(...)</c>——两条支路都在
/// 同一个注册表上。本仓照做，于是"恢复出来的代理"与"创建出来的代理"拥有**同一套**
/// 登记、公告、销毁语义。
/// </para>
/// <para>
/// <b>⚠️ 失败原样冒出去。</b> 上游不包装恢复失败——一个不存在的会话 id
/// 会带着它自己的错误冒到 wire 上。折成一句"恢复失败"会让调用方分不清
/// "没有这条会话"与"会话被别的进程占着"。
/// </para>
/// </remarks>
public sealed class AgentRegistrySessionOpener : ISdkSessionOpener
{
    private readonly Context _ctx;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    public AgentRegistrySessionOpener(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public async Task OpenAsync(string sessionId, SdkInitializeRoute route)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(route);

        var agents = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "session/resume requires an agent registry");

        var handle = await agents.ResumeAsync(_ctx, new ResumeAgentOptions
        {
            ResumeSessionId = new SessionId(sessionId),
            AgentOptions = ToAgentOptions(route),
        }).ConfigureAwait(false);

        // ⚠️ 句柄不留在这一层：`agents.get(id)` 才是本仓的"读代理"入口，
        //    而持有句柄意味着持有销毁能力——SDK 服务器不该拥有"拆掉这个代理"的权力。
        _ = handle;
    }

    /// <summary>
    /// 把线上路由转成代理选项。
    /// </summary>
    /// <param name="route">握手时确定的路由。</param>
    /// <returns>恢复该代理时要用的选项。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="route"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException"><c>maxTokens</c> 超出单次请求的范围。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 单拎成一个公开静态方法，是为了让它能被直接判。</b> 这个转换嵌在
    /// <see cref="OpenAsync"/> 里时，判据只能观察"替身收到了什么路由"——
    /// 而那**打不到转换本身**：把 <c>maxTokens</c> 静默截断，替身照样收到原值。
    /// 抽出来之后，"截断"这个变异才会真的红。
    /// </para>
    /// <para>
    /// <b>⚠️ <c>long? → int?</c> 必须显式校验，不能静默截断。</b> 截断会让每次请求的
    /// token 上限悄悄变成一个用户没要求的数——而那个数不会报错，只会让长回答被莫名其妙地切短。
    /// </para>
    /// <para>
    /// <b>⚠️ <c>reasoningEffort</c> 只是 brand，不校验取值。</b> 它是一个**适配器解释**的
    /// 不透明字符串（上游注释：<c>Adapter-owned reasoning effort</c>）——在这一层校验
    /// 等于把某个 provider 的词表硬编码进协议层。
    /// </para>
    /// </remarks>
    public static AgentOptions ToAgentOptions(SdkInitializeRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);

        return new AgentOptions
        {
            Provider = route.Provider,
            Model = route.Model,
            ReasoningEffort = route.ReasoningEffort is { } effort
                ? new Dsh.Ai.ReasoningEffortId(effort)
                : null,
            MaxTokens = route.MaxTokens is { } limit
                ? limit is > int.MaxValue or < 0
                    ? throw new InvalidOperationException(
                        $"session/resume: maxTokens {limit} is out of range for one request")
                    : (int)limit
                : null,
        };
    }
}

