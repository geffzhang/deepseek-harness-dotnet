namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cosmokit;
using Dsh.Session;

/// <summary>启动器给某个配置代理指定的会话身份（上游 <c>LauncherAgentIdentity</c>）。</summary>
/// <param name="Id">要新建（<c>sessionId</c>）或恢复（<c>resumeSessionId</c>）的精确会话 id。</param>
/// <param name="Resume">是恢复已持久化的历史，还是在那个精确 id 上新建。</param>
/// <remarks>
/// <b>两个键合在这里，是因为它们互斥。</b> 上游配置里 <c>sessionId</c> 与
/// <c>resumeSessionId</c> 只能有一个（另一个出现就报错），而"启动器要哪一个"就是这一个布尔——
/// 让它同时决定"填哪个键"和"清掉哪个键"，就没有第三种状态可写。
/// </remarks>
public sealed record LauncherAgentIdentity(SessionId Id, bool Resume);

/// <summary>一条声明式的代理配置（上游 <c>Config['agents'][number]</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游是扁平交叉类型，本仓把 <see cref="Options"/> 收成一层。</b>
/// 上游那条 `AgentOptions &amp; { id, sessionId?, cwd?, resumeSessionId? }` 展开之后
/// 有九个平级键；本仓九个字段里四个属于 <see cref="AgentOptions"/>，
/// 于是它们是 <see cref="Options"/> 的格而不是本记录的格。**判据不受影响**：
/// 那四条判的都是身份键（`sessionId` / `resumeSessionId` 谁被填、谁被清），
/// 而"其余原样留着"这句话在两种写法下都成立。
/// </para>
/// <para>
/// <b><see cref="ConfigId"/> 是配置标签，不是会话身份。</b> 它出现在两条消息里
/// （互斥、重复）并作为新会话 id 的前缀，但**不进**注册表。上游把它声明成 <c>string</c>；
/// 测试里传 <c>SessionId('main')</c> 能过，是因为带牌子的字符串在运行时就是字符串。
/// </para>
/// </remarks>
public sealed record ConfiguredAgent
{
    /// <summary>稳定的配置标签：日志里用它，新会话 id 也用它当前缀。</summary>
    public required string ConfigId { get; init; }

    /// <summary>精确的会话身份：首次使用时新建；重挂载时恢复它已物化的历史。</summary>
    public SessionId? SessionId { get; init; }

    /// <summary>新会话的工作目录。</summary>
    public string? Cwd { get; init; }

    /// <summary>要恢复的持久化会话；与 <see cref="SessionId"/> 互斥。</summary>
    public SessionId? ResumeSessionId { get; init; }

    /// <summary>这一条代理的循环选项。</summary>
    public AgentOptions Options { get; init; } = new();
}

/// <summary>代理循环插件的配置（上游 <c>Config</c>）。</summary>
/// <remarks>
/// <para>
/// <b>形状是全部，校验在 <see cref="AgentLoopConfigSchema"/> 上。</b> 上游的数值范围
/// （<c>maxParallelToolCalls</c> 的 <c>step(1)</c>/<c>min(1)</c>、<c>sessionId</c> 的
/// <c>min(1)</c>）挂在 schemastery 声明上；本仓的声明与解析入口在
/// <see cref="AgentLoopConfigSchema"/>（B3.4h），判据直接驱动它。
/// 「装载层还没调用 <see cref="AgentLoopConfigSchema.Parse"/>」那半句仍记在差异账的
/// <c>gap</c>（C264）里——B4 的插件装载管线把它接进加载路径。
/// ⚠️ **§369 时效标注**：上面两句是 B3.4h 时点的快照，按 §337 保留作历史。
/// 「<c>Parse</c> 没有生产调用方」已由 <see cref="AgentLoop.Plugin"/> 收口：
/// <c>ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync()</c> 就是装载期过 schema 那一步，
/// 规范化结果由新构造重载读走；<b>不需要</b>等整条 B4 管线（本仓
/// <c>SandboxPolicyService.Plugin</c> 早已给出同款装载接缝）。
    /// 但上游 <c>static inject</c> 的整套工厂装载仍没落地，<c>C264</c> 保持 <c>gap</c>。
    /// ⚠️ **§422 时效标注**：上面「<c>C264</c> 保持 <c>gap</c>」是 §369 时点快照，
    /// 按 §337 逐字保留；§419／§420 已把它推到 <c>resolved</c>。本片另收掉最后一个形状差：
    /// <see cref="MaxParallelToolCalls"/> 不再是一份 init-only <see cref="int"/> 快照，
    /// 而是经 <see cref="VolatileRef"/> 读活引用，让 Loader 的 <c>CommitVolatile</c>
    /// 热更新能反映到已经发出去的 <see cref="AgentLoop.Config"/> 与调度器预算。
    /// </para>
    /// </remarks>
    /// </remarks>
public sealed record AgentLoopConfig
{
    private readonly int _maxParallelToolCalls = DefaultMaxParallelToolCalls;

    /// <summary>
    /// 装载层交给本配置的<b>稳定引用</b>（上游 <c>Volatile&lt;number&gt;</c>）。
    /// 为 <see langword="null"/> 时 <see cref="MaxParallelToolCalls"/> 读 <c>init</c> 写下的快照。
    /// </summary>
    /// <remarks>
    /// <b>必须留着引用本身，不能留 <c>Get()</c> 的结果。</b> Loader 的
    /// <c>Entry.CommitVolatile</c> 用 <c>VolatileRef.Update(target, source)</c> 在<b>原对象</b>上换快照；
    /// 插件已经把这个引用交给 <see cref="AgentLoop.Config"/> 与每个
    /// <c>ReactLoopAgent.Config</c>，只有同一个实例才能看见热更新后的值。
    /// §422 之前 <c>AgentLoopConfigSchema.FromResolved</c> 把引用压平成 init-only
    /// <see cref="int"/>：探针实测 <c>Fiber.Config</c> 的 <c>VolatileRef</c> 已从
    /// <c>4 → 1 → 2</c> 换过三趟，而 <c>AgentLoop.Config.MaxParallelToolCalls</c> 一路停在 4。
    /// </remarks>
    internal VolatileRef? LiveMaxParallelToolCalls { get; init; }

    /// <summary>每步最多同时在飞的安全并行调用数；省略时为 <see cref="DefaultMaxParallelToolCalls"/>。</summary>
    /// <remarks>
    /// <b>读的是当前快照，不是构造时的值。</b> <c>ToolCallScheduler</c> 每组开跑前调一次
    /// <c>() =&gt; Config.MaxParallelToolCalls</c>，与上游 <c>tool-calls.ts:132</c> 的
    /// <c>ctx.agentLoop.config.maxParallelToolCalls.get()</c> 同形；本片之前那句「活委托」
    /// <b>只有委托是活的</b>，委托读到的却是被压平的 int。
    /// <c>agents</c> 仍是启动配置（见上游 <c>settings.spec.ts:34</c>），不在活引用里。
    /// </remarks>
    public int MaxParallelToolCalls
    {
        get => LiveMaxParallelToolCalls is { } live
            ? AgentLoopConfigSchema.ReadInt(live.Get(), "maxParallelToolCalls")
            : _maxParallelToolCalls;
        init => _maxParallelToolCalls = value;
    }

    /// <summary>插件启动时创建或恢复的代理。</summary>
    public IReadOnlyList<ConfiguredAgent> Agents { get; init; } = [];

    /// <summary>上游 <c>DEFAULT_MAX_PARALLEL_TOOL_CALLS</c>。</summary>
    public const int DefaultMaxParallelToolCalls = 10;
}

/// <summary>配置准入的那三件事（上游 <c>agent-loop/index.ts</c> 的三个模块级函数）。</summary>
public static class AgentLoopAdmission
{
    /// <summary>启动器用来固定配置代理身份的那个服务键。</summary>
    /// <remarks>
    /// <b>它必须在任何 Loader 条目挂载之前由启动器 <c>provide</c>。</b> 上游把这句话写进注释：
    /// 启动器知道会话是否已经存在，而 <c>cordis.yml</c> 那一行只管模型路由、是可被覆盖的普通配置——
    /// 把身份放在配置里，一次 overlay 就能把它丢掉。
    /// </remarks>
    public const string ConfiguredAgentIdentitiesKey = "configuredAgentIdentities";

    /// <summary>把启动器给的身份盖到配置代理上。</summary>
    /// <param name="agents">配置里的代理。</param>
    /// <param name="identities">按配置标签索引的启动器身份；<see langword="null"/> 表示没有。</param>
    /// <returns>盖好身份的代理列表。</returns>
    /// <remarks>
    /// <para>
    /// <b>被点名的条目<b>两个</b>身份键都被重写，不是只填一个。</b> 上游先把
    /// <c>sessionId</c> 与 <c>resumeSessionId</c> 一起解构出去再拼回来，于是
    /// "配置里写了一个、启动器又给了另一个"这件事不可能同时成立。
    /// 只填一个的写法能过前四条判据，只有在"配置写了 resume、启动器给的是 fresh"
    /// 时才会留下一条**同时**有 `sessionId` 与 `resumeSessionId` 的条目——
    /// 而那条会在下一步被互斥检查拒掉，看起来像"启动器给的身份不合法"。
    /// </para>
    /// <para>
    /// <b>没被点名的条目原样返回同一个对象。</b> 上游 <c>agents.map</c> 在未命中时
    /// <c>return agent</c>——不是"内容相等的新对象"。这条在判据里按引用比。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ConfiguredAgent> ApplyLauncherIdentities(
        IReadOnlyList<ConfiguredAgent> agents,
        IReadOnlyDictionary<string, LauncherAgentIdentity>? identities)
    {
        ArgumentNullException.ThrowIfNull(agents);

        if (identities is null)
        {
            return agents;
        }

        var applied = new List<ConfiguredAgent>(agents.Count);
        foreach (var agent in agents)
        {
            if (!identities.TryGetValue(agent.ConfigId, out var identity))
            {
                applied.Add(agent);
                continue;
            }

            applied.Add(identity.Resume
                ? agent with { SessionId = null, ResumeSessionId = identity.Id }
                : agent with { SessionId = identity.Id, ResumeSessionId = null });
        }

        return applied;
    }

    /// <summary>在任何配置代理开始启动之前拒掉自相矛盾的身份。</summary>
    /// <param name="agents">盖好身份的代理。</param>
    /// <exception cref="InvalidOperationException">两个身份键同时出现，或两条配置抢同一个精确身份。</exception>
    /// <remarks>
    /// <para>
    /// <b>"空串的 resume 等于没写，空串的 session 不是。"</b> 上游那两行的差别是刻意的：
    /// <c>hasResumeId = resumeSessionId !== undefined &amp;&amp; resumeSessionId !== ''</c>，
    /// 而 <c>exactIdentity</c> 在另一个分支上直接取 <c>sessionId</c>，空串照样算一个身份。
    /// 于是两条 <c>sessionId: ''</c> 会撞成"重复身份"，而 <c>resumeSessionId: ''</c> 是"没有"。
    /// （空串的 <c>sessionId</c> 在加载时就被 schema 的 <c>min(1)</c> 拒了，所以这条只在
    /// schema 那一层缺席时才可达——两种情况下本函数的规则都是这个。）
    /// </para>
    /// <para>
    /// <b>先报互斥、再报重复。</b> 同一条条目两个键都写、而那个身份又和别人撞了时，
    /// 报的是互斥——因为那一件事本身已经自相矛盾，重复只是它的后果。
    /// </para>
    /// </remarks>
    public static void ValidateConfiguredAgents(IReadOnlyList<ConfiguredAgent> agents)
    {
        ArgumentNullException.ThrowIfNull(agents);

        var exactIdentities = new Dictionary<SessionId, string>();
        foreach (var agent in agents)
        {
            var hasResumeId = agent.ResumeSessionId is { IsEmpty: false };

            if (agent.SessionId is not null && hasResumeId)
            {
                throw new InvalidOperationException(
                    $"agent \"{agent.ConfigId}\": sessionId and resumeSessionId are mutually exclusive");
            }

            SessionId? exactIdentity = hasResumeId ? agent.ResumeSessionId : agent.SessionId;
            if (exactIdentity is not { } identity)
            {
                continue;
            }

            if (exactIdentities.TryGetValue(identity, out var firstId))
            {
                throw new InvalidOperationException(
                    $"agents \"{firstId}\" and \"{agent.ConfigId}\" use duplicate exact session identity \"{identity}\"");
            }

            exactIdentities.Add(identity, agent.ConfigId);
        }
    }

    /// <summary>拒掉在请求线路上无法精确表达的输出 token 上限。</summary>
    /// <param name="options">循环选项。</param>
    /// <exception cref="ArgumentException">上限不是正数。</exception>
    /// <remarks>
    /// <para>
    /// <b>上游判两件事，本仓只判得到一件（<c>C263</c>）。</b> 上游是
    /// <c>!Number.isSafeInteger(maxTokens) || maxTokens &lt;= 0</c>；"安全整数"那条在
    /// <see cref="int"/> 上恒真——`2^53` 根本装不进 <see cref="int"/>。
    /// 于是"传了 1e300"在上游被拒、在本仓编译不过。方向是**更严**，可以接受。
    /// </para>
    /// <para>
    /// <b>消息逐字照抄。</b> 上游 <c>TypeError('agent maxTokens must be a positive safe integer')</c>，
    /// 判据比的就是这一句。
    /// </para>
    /// </remarks>
    public static void AssertAgentOptions(AgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.MaxTokens is { } maxTokens && maxTokens <= 0)
        {
            // 不给 paramName：BLCL 会把 "(Parameter 'options')" 追加进 Message，
            // 而这句话是被整句断言的。
            throw new ArgumentException("agent maxTokens must be a positive safe integer");
        }
    }
}
