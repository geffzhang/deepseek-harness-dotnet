namespace Dsh.Approval.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 会话策略的折叠、<c>never</c> 闸门、切换通知与运行时上下文那一面（上游 <c>approval/policy</c> 那一族）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 12 条，逐条 1:1。</b> 这 12 条里有 5 条判的是**同一件危险事**的不同侧面：
/// <c>never</c> 必须"连问都不问"。它们不是重复——每一条封的是另一条绕过路径
/// （先注册的应答者、后挂载的应答者、<c>prepend</c> 的应答者、会话覆盖的两个方向、
/// 以及"闸门要是被写成监听器"这一整类实现方式）。
/// </para>
/// <para>
/// <b>两句话在这里各抄一遍，不从源码 import。</b> 上游把 <c>NEVER_SENTENCE</c> 与
/// <c>ASK_SENTENCE</c> 的字面量直接写在 spec 里（第 358–359 行），于是"模型看到的话变了"
/// 是一条会红的判据；改判 <c>ApprovalService.NeverSentence</c> 就等于什么都没判。
/// </para>
/// </remarks>
public sealed class ApprovalPolicyTests
{
    /// <summary>上游 spec 第 358 行逐字。</summary>
    private const string NeverSentence =
        "Approval prompts are disabled in this session: actions that require approval are rejected "
        + "automatically — do not request sandbox escalation (do not set `sandbox_permissions`).";

    /// <summary>上游 spec 第 359 行逐字。</summary>
    private const string AskSentence =
        "Approval policy: ask. Operations that require approval may ask through the configured answerers; "
        + "without an available answerer, the request fails closed.";

    /// <summary>第 1 条：折到最后一条；一条都没有时是"没有覆盖"。</summary>
    /// <remarks>
    /// <b>"最后一条赢"要靠两次切换才判得出来。</b> 只切一次的判据在"第一条赢"的实现上也是绿的。
    /// </remarks>
    [Fact]
    public void OverrideOf_FoldsToTheLastEventOrNullWithoutOne()
    {
        var service = new ApprovalService(new Context(), new ApprovalConfig(ApprovalPolicy.Ask));
        var agent = Harness.Agent("sess-fold");

        Assert.Null(service.OverrideOf(agent.Session));

        ApprovalService.SetApprovalPolicy(agent.Session, ApprovalPolicy.Never);
        ApprovalService.SetApprovalPolicy(agent.Session, ApprovalPolicy.Ask);

        Assert.Equal(ApprovalPolicy.Ask, service.OverrideOf(agent.Session));
        var last = Assert.IsType<ApprovalPolicyEvent>(agent.Session.SnapshotEvents()[^1]);
        Assert.Equal(ApprovalPolicy.Ask, last.Policy);
        Assert.False(last.IsDelegation);
    }

    /// <summary>第 2 条：词表之外的策略在写日志**之前**被拒。</summary>
    /// <remarks>
    /// <b>拒的那一侧抛的是上游那句原话，而它把词表又写了一遍。</b> 那句话只能由判据钉住（`C244`）：
    /// 一条只判"抛了"的判据，在文案被改成"invalid policy"时仍是绿的。
    /// </remarks>
    [Fact]
    public void SetApprovalPolicy_RejectsAPolicyOutsideTheClosedVocabularyBeforeAppending()
    {
        var session = Session.Create(new SessionId("sess-vocabulary"));

        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => ApprovalService.SetApprovalPolicy(session, (ApprovalPolicy)2));

        Assert.StartsWith(
            "approval policy must be one of \"ask\" or \"never\"",
            error.Message,
            StringComparison.Ordinal);
        Assert.Empty(session.SnapshotEvents());
    }

    /// <summary>第 3 条：schema 里没写 <c>policy</c> ⇒ 缺省 <c>ask</c>，而且这条服务照样能作答。</summary>
    /// <remarks>
    /// <b>上游这条判的是 <c>??</c> 只收窄类型，不是第二个默认值。</b> C# 没有可空配置字段，
    /// 于是对等的事实是"<c>policy</c> 缺席时 schema 给出 <c>ask</c>"——判据落在
    /// <see cref="ApprovalConfigSchema.Parse"/> 的返回值上，再用一次真实提问证明这个值真的生效。
    /// </remarks>
    [Fact]
    public async Task Config_DefaultsASchemalessConstructionToAsk()
    {
        var config = ApprovalConfigSchema.Parse(new Dictionary<string, object?>(StringComparer.Ordinal));
        Assert.Equal(ApprovalPolicy.Ask, config.Policy);
        Assert.Equal(ApprovalPolicy.Ask, ApprovalConfig.Empty.Policy);

        var ctx = new Context();
        var service = new ApprovalService(ctx, config);
        var agent = Harness.Agent("sess-bare-config");
        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.AllowedOnce));

        Assert.Equal(
            ApprovalOutcome.AllowedOnce,
            await service.RequestAsync(Harness.Request(agent)));
    }

    /// <summary>第 4 条：**同步**抛的应答者同样失败关闭。</summary>
    /// <remarks>
    /// <b>这是与第 13 条（异步抛）不同的一条路径。</b> 上游为此把派发放进
    /// <c>Promise.resolve().then(...)</c>，注释写明"否则一个在第一个 await 之前就抛的监听器会逃出容纳"。
    /// 本仓的 <c>Waterfall</c> 是同步调用，<c>try/catch</c> 天然两种都接住——但"天然"是当前实现的
    /// 性质，不是接口的承诺，所以这条判据必须存在。
    /// </remarks>
    [Fact]
    public async Task Request_ContainsAnAnswererThatThrowsSynchronouslyAsUnavailable()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent("sess-syncthrow");

        ctx.On(ApprovalService.RequestEvent, _ => throw new InvalidOperationException("sync bug"));

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
    }

    /// <summary>第 5 条：<c>never</c> 确定性地拒绝，而且**一个应答者都不咨询**。</summary>
    [Fact]
    public async Task Request_UnderNeverRejectsDeterministicallyWithoutConsultingAnyAnswerer()
    {
        var ctx = await Harness.MountedAsync(ApprovalPolicy.Never);
        var consulted = false;
        ctx.On(ApprovalService.RequestEvent, args =>
        {
            consulted = true;
            return Harness.Next(args)();
        });
        var agent = Harness.Agent("sess-gate-1");

        Assert.Equal(
            ApprovalOutcome.Rejected,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent, "bash")));

        Assert.False(consulted);

        var audit = Harness.Audit(agent.Session, 2);
        Assert.Single(audit, @event => @event is ApprovalAskedEvent);
        Assert.Single(audit, @event => @event is ApprovalDecidedEvent);
    }

    /// <summary>第 6 条：应答者**先于服务**注册，闸门仍然先判。</summary>
    /// <remarks>
    /// <b>"先注册的应答者会赢"是这条判据要否掉的那件事。</b> 它也是"闸门为什么不能做成监听器"
    /// 的第一半证据：在这条装配里，一个监听器形状的闸门会排在应答者后面。
    /// </remarks>
    [Fact]
    public async Task Request_UnderNeverDecidesFirstEvenAgainstAnAnswererRegisteredBeforeTheService()
    {
        var ctx = new Context();
        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.AllowedOnce));
        await ctx.Plugin(ApprovalService.Plugin, Harness.ConfigOf(ApprovalPolicy.Never)).AwaitAsync();
        var agent = Harness.Agent("sess-gate-2");

        Assert.Equal(
            ApprovalOutcome.Rejected,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent, "bash")));
    }

    /// <summary>第 7 条：<c>never</c> 连 <c>prepend</c> 的应答者都绕不过去。</summary>
    /// <remarks>
    /// <b>这条是整族的牙齿。</b> cordis 的 <c>prepend</c> 会把监听器插到**所有**已有监听器之前——
    /// 包括一个"闸门形状的监听器"。所以闸门只能住在 <c>request()</c> 自己的路径上；
    /// 把它挪成一个监听器，这条判据立刻红（而第 5、6 条都还是绿的）。
    /// </remarks>
    [Fact]
    public async Task Request_UnderNeverIsUnbypassableEvenByAPrependedAnswerer()
    {
        var ctx = await Harness.MountedAsync(ApprovalPolicy.Never);
        var consulted = false;
        ctx.On(
            ApprovalService.RequestEvent,
            _ =>
            {
                consulted = true;
                return Task.FromResult(ApprovalOutcome.AllowedOnce);
            },
            prepend: true);
        var agent = Harness.Agent();

        Assert.Equal(
            ApprovalOutcome.Rejected,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        Assert.False(consulted);
        Assert.Equal(
            ["approval/asked", "approval/decided"],
            Harness.Audit(agent.Session, 2).Select(@event => @event.Type));
    }

    /// <summary>第 8 条：会话覆盖压过部署默认值，**两个方向都算**。</summary>
    /// <remarks>
    /// <b>"两个方向"缺一不可。</b> 只判 <c>never → ask</c> 的话，一个"覆盖只对 ask 生效"的实现
    /// 仍然是绿的；反过来只判另一个方向，则"覆盖只对 never 生效"也绿。
    /// </remarks>
    [Fact]
    public async Task Request_ASessionOverrideOutranksTheConfiguredDefaultInBothDirections()
    {
        var ctx = await Harness.MountedAsync(ApprovalPolicy.Never);
        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.AllowedOnce));
        var agent = Harness.Agent("sess-gate-3");
        var service = Harness.Approval(ctx);

        Assert.Null(service.OverrideOf(agent.Session));

        ApprovalService.SetApprovalPolicy(agent.Session, ApprovalPolicy.Ask);
        Assert.Equal(ApprovalPolicy.Ask, service.OverrideOf(agent.Session));
        Assert.Equal(ApprovalOutcome.AllowedOnce, await service.RequestAsync(Harness.Request(agent, "bash")));

        ApprovalService.SetApprovalPolicy(agent.Session, ApprovalPolicy.Never);
        Assert.Equal(ApprovalOutcome.Rejected, await service.RequestAsync(Harness.Request(agent, "bash")));
    }

    /// <summary>第 9 条：活的策略切换排给下一步，而且**只在真的变了**的时候排。</summary>
    /// <remarks>
    /// <b>通知里两个拼法都得对。</b> 判据把整句钉住：把 <c>previous</c> 与 <c>policy</c> 写反、
    /// 或把 <c>"ask"</c> 写成 <c>"Ask"</c>，都只有整句比较才红。
    /// </remarks>
    [Fact]
    public async Task SetPolicy_QueuesALivePolicySwitchForTheNextModelStep()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent("sess-policy-notice");
        var service = Harness.Approval(ctx);

        service.SetPolicy(agent, ApprovalPolicy.Never);
        service.SetPolicy(agent, ApprovalPolicy.Never);

        Assert.Equal(ApprovalPolicy.Never, service.OverrideOf(agent.Session));
        var message = Assert.Single(agent.Injected);
        Assert.Equal(
            "The approval policy changed from \"ask\" to \"never\" (changed by the user).",
            Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text);
        Assert.IsType<UserApprovalMessageSource>(message.Source);

        await Task.CompletedTask;
    }

    /// <summary>第 10 条：运行时上下文给出**完整的**当前策略；没有会话时给空串。</summary>
    /// <remarks>
    /// <b>空串与"没有这一条"是两件事。</b> 上游为此把裸装配那一格单独判了一次：
    /// 诊断与测试会跑一次无主体的 <c>assemble()</c>，那时提供者活着、但没有话要说。
    /// </remarks>
    [Fact]
    public async Task Context_ContributesTheCompleteCurrentPolicyForBothPolicies()
    {
        var ctx = await Harness.PromptMountedAsync();
        var askAgent = Harness.Agent("sess-sect-ask");
        var neverAgent = Harness.Agent("sess-sect-never");
        ApprovalService.SetApprovalPolicy(neverAgent.Session, ApprovalPolicy.Never);

        Assert.Equal(AskSentence, PolicyText(ctx, askAgent));
        Assert.Equal(NeverSentence, PolicyText(ctx, neverAgent));
        Assert.Equal(string.Empty, PolicyText(ctx, null));

        await Task.CompletedTask;
    }

    /// <summary>第 11 条：上下文跟着**最新一条**落盘的切换走，并且在没变的时候逐字节稳定。</summary>
    /// <remarks>
    /// <b>"稳定"要连判两次，"跟随"要在三次切换之后判。</b> 只判一次切换的实现可能读的是
    /// 第一条覆盖；只判一次值相等的实现可能每次装配都重新拼一遍正文（那会打破提示词缓存前缀）。
    /// 上游这条判据的形状（两次相同 ＋ 三次切换 ＋ 两次相同）就是为这两件事配的。
    /// </remarks>
    [Fact]
    public async Task Context_ReflectsTheLatestDurableSwitchAndStaysByteStableWhileUnchanged()
    {
        var ctx = await Harness.PromptMountedAsync();
        var agent = Harness.Agent("sess-context-switch");

        Assert.Equal(AskSentence, PolicyText(ctx, agent));
        Assert.Equal(AskSentence, PolicyText(ctx, agent));

        ApprovalService.SetApprovalPolicy(agent.Session, ApprovalPolicy.Never);
        ApprovalService.SetApprovalPolicy(agent.Session, ApprovalPolicy.Ask);
        ApprovalService.SetApprovalPolicy(agent.Session, ApprovalPolicy.Never);

        Assert.Equal(NeverSentence, PolicyText(ctx, agent));
        Assert.Equal(NeverSentence, PolicyText(ctx, agent));

        await Task.CompletedTask;
    }

    /// <summary>第 12 条：那条上下文贡献随服务一起销毁（HMR 安全）。</summary>
    /// <remarks>
    /// <b>先判"在"，再判"没了"。</b> 只判后者的话，一条从来就没贡献过的服务也是绿的。
    /// </remarks>
    [Fact]
    public async Task Context_DisposesTheRuntimeContributionWithTheService()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        var fiber = await ctx.Plugin(ApprovalService.Plugin, Harness.ConfigOf(null)).AwaitAsync();
        var agent = Harness.Agent("sess-hmr-service-live");

        Assert.NotNull(PolicyEntry(ctx, agent));

        await fiber.DisposeAsync();

        Assert.Null(PolicyEntry(ctx, agent));
    }

    /// <summary>本仓自有：通知里**两个方向**的拼法都对（<c>never → ask</c>）。</summary>
    /// <remarks>
    /// <b>上游那条只走 <c>ask → never</c>。</b> 一个把 <c>previous</c> 与 <c>policy</c> 写反的实现
    /// 在上游那条判据上仍是绿的（因为它恰好是同一个方向写两遍），而它在用户把策略切回 <c>ask</c> 时
    /// 会说出相反的话。
    /// </remarks>
    [Fact]
    public async Task SetPolicy_StatesBothDirectionsInTheSwitchNotice()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent("sess-policy-back");
        var service = Harness.Approval(ctx);

        service.SetPolicy(agent, ApprovalPolicy.Never);
        service.SetPolicy(agent, ApprovalPolicy.Ask);

        Assert.Equal(2, agent.Injected.Count);
        Assert.Equal(
            "The approval policy changed from \"never\" to \"ask\" (changed by the user).",
            Assert.IsType<TextBlock>(Assert.Single(agent.Injected[1].Content)).Text);

        await Task.CompletedTask;
    }

    /// <summary>本仓自有：重复切到同一个值**不写日志**。</summary>
    /// <remarks>
    /// <b>上游那条只看通知发了没发。</b> "先比再写"有两个后果：不发通知，以及不追加
    /// <c>approval/policy</c>。后者是耐久的那一半——一条"值没变也落一条事件"的日志会在
    /// 重放时把覆盖值折成同一个值，但它的条数会跟着调用次数涨，谁也没法从日志里看出
    /// "用户到底改过一次还是五十次"。
    /// </remarks>
    [Fact]
    public async Task SetPolicy_WritesNoPolicyEventWhenTheValueIsUnchanged()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent("sess-policy-idempotent");
        var service = Harness.Approval(ctx);

        service.SetPolicy(agent, ApprovalPolicy.Never);
        service.SetPolicy(agent, ApprovalPolicy.Never);
        service.SetPolicy(agent, ApprovalPolicy.Never);

        Assert.Single(
            agent.Session.SnapshotEvents().OfType<ApprovalPolicyEvent>());

        await Task.CompletedTask;
    }

    /// <summary>本仓自有：提示词服务**后挂**时那条上下文也要贡献（`C294` 处置的反方向）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是一条只有本仓需要的判据。</b> 上游的 <c>ctx.inject(['systemPrompt'], …)</c> 在依赖
    /// 到达时对称地跑回调；本仓的 <c>AwaitAsync</c> 不等 <c>ctx.Inject</c> 出来的子 fiber
    /// （`C294`），于是构造期"看不见提示词服务"的那条路必须靠延迟注入补上。
    /// </para>
    /// <para>
    /// <b>延迟注入是**异步**的，所以夹具必须把那个窗口关掉。</b> 第一次写这条判据时直接
    /// 在 <c>new PromptService(...)</c> 之后装配，拿到的是 <see langword="null"/>——
    /// 那时 <c>Notify → Refresh → ReloadAsync</c> 还在跑。<c>Task.Delay</c> 能"等到"，
    /// 但它等的是一个**时刻**而不是一件事；这里等的是那个 fiber 自己的
    /// <c>AwaitAsync()</c>，于是"贡献到底有没有发生"是一个确定的事实。
    /// </para>
    /// <para>
    /// <b>它判的是"装载顺序不影响结果"。</b> 上游没有这条，因为那种不对称在那边不存在；
    /// 而在这边，删掉延迟注入那一支、只保留"在场就同步贡献"，这条判据是唯一会红的地方
    /// （第 10–12 条的装配都是先挂提示词）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task Context_ContributesEvenWhenThePromptServiceArrivesAfterTheService()
    {
        var ctx = new Context();
        await ctx.Plugin(ApprovalService.Plugin, Harness.ConfigOf(null)).AwaitAsync();
        var agent = Harness.Agent("sess-late-prompt");

        _ = new PromptService(ctx, new SystemPromptConfig());

        var deferred = ctx.Registry.Values()
            .SelectMany(runtime => runtime.Fibers)
            .Single(fiber => string.Equals(fiber.Name, "approval/system-prompt", StringComparison.Ordinal));
        await deferred.AwaitAsync();

        Assert.Equal(AskSentence, PolicyText(ctx, agent));
    }

    /// <summary>本仓自有：<c>never</c> 让位给"信号已经中止"这一格。</summary>
    /// <remarks>
    /// <b>顺序是判据。</b> <c>request()</c> 里两个提前返回紧挨着：先"信号已中止 ⇒ cancelled"，
    /// 再"策略是 never ⇒ rejected"。调换它们不会让上游任何一条判据变红——而它会让
    /// "调用方已经撤回了这次提问"被记成一次<b>策略拒绝</b>，审计上的两种故障从此混成一种。
    /// </remarks>
    [Fact]
    public async Task Request_AnAlreadyAbortedSignalOutranksTheNeverPolicy()
    {
        var ctx = await Harness.MountedAsync(ApprovalPolicy.Never);
        var agent = Harness.Agent("sess-gate-aborted");
        var controller = new AbortController();
        Assert.True(controller.Abort("withdrawn"));

        Assert.Equal(
            ApprovalOutcome.Cancelled,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent, signal: controller.Signal)));
    }

    /// <summary>装配一次并取 <c>approval:policy</c> 那一条上下文。</summary>
    /// <param name="ctx">带提示词服务的上下文。</param>
    /// <param name="subject">装配主体；<see langword="null"/> 表示裸装配。</param>
    /// <returns>那一条上下文；不存在时为 <see langword="null"/>。</returns>
    private static AssembledContext? PolicyEntry(Context ctx, IPromptSubject? subject) =>
        Harness.Prompt(ctx)
            .Assemble(subject is null ? new AssembleContext() : new AssembleContext { Agent = subject })
            .Contexts
            .FirstOrDefault(entry => string.Equals(
                entry.Name,
                ApprovalService.PolicyContextName,
                StringComparison.Ordinal));

    /// <summary>取 <c>approval:policy</c> 那一条的正文。</summary>
    /// <param name="ctx">带提示词服务的上下文。</param>
    /// <param name="subject">装配主体。</param>
    /// <returns>正文；这条上下文不存在时为 <see langword="null"/>。</returns>
    private static string? PolicyText(Context ctx, IPromptSubject? subject) => PolicyEntry(ctx, subject)?.Text;
}
