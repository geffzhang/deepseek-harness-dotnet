namespace Dsh.Guard.RepeatToolReminder.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;
using Dsh.Loader;
using Dsh.Infra;
using Dsh.Tools;

/// <summary>
/// <see cref="RepeatToolReminder"/> 的行为测试（上游
/// <c>repeat-tool-reminder.spec.ts</c> 的 20 条；本片判据走**事件层**——
/// 手工驱动两条瀑布，真 agent-loop 集成判据随 testkit 那一片补）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 宿主显式注册（用户指定的装配方式）在每条判据的 <see cref="Mount"/> 里钉：</b>
/// 声明放进 <see cref="PluginTable"/>、宿主从表 resolve 出来再调用 ——
/// 没有任何按程序集名的反射发现（AOT/裁剪安全）。
/// </para>
/// <para>
/// <b>⚠️ 判据驱动的不是"真派发管线"，而是两条瀑布本身。</b>
/// 上游 spec 走真 agent loop；本片的缩进是把"链语义"与"接线"分开——
/// 链语义（计数/重置/透明/分桶/分级）在这里判，接线（事件在派发管线里的真实触发）
/// 由真 agent-loop 集成判据补（roadmap §645 的缩进策略）。两条瀑布的触发语义
/// （<c>Waterfall</code> 的 next 语义）已由 Cordis 与 Tools 自己的判据钉住。
/// </para>
/// </remarks>
public sealed class RepeatToolReminderTests
{
    private const string Probe = "probe";
    private const string Other = "other";

    /// <summary>宿主显式注册声明进 PluginTable，并从表 resolve 出来装配。</summary>
    private static Context Mount(RepeatToolReminderConfig? config = null)
    {
        var table = new PluginTable()
            .Register(RepeatToolReminder.PluginName, RepeatToolReminder.Declaration);
        var plugin = table
            .ResolveAsync(RepeatToolReminder.PluginName)
            .AsTask()
            .GetAwaiter()
            .GetResult();

        var ctx = new Context();
        plugin.Callback(ctx, config ?? new RepeatToolReminderConfig());
        return ctx;
    }

    /// <summary>手工驱动 <c>tools/post-execute</code> 瀑布，返回合成后的决定。</summary>
    private static PostToolDecision? Send(
        Context ctx, object agent, string tool, string argsJson, PostToolDecision? downstream = null)
    {
        var signal = new AbortController().Signal;
        var execution = new ToolExecution(
            new ToolCallId("c1"), new ToolCallId("c1"), tool, argsJson, signal, agent);
        var fallback = downstream ?? PostToolDecisions.Accept();

        var raw = ctx.Waterfall(
            ToolEvents.PostExecute,
            [execution, downstream ?? PostToolDecisions.Accept()],
            () => fallback);

        return Unwrap(raw) as PostToolDecision;
    }

    /// <summary>手工驱动 <c>agent/pre-step</code> 瀑布（纯放行；重置副作用在监听器里）。</summary>
    private static PreStepDecision PreStep(Context ctx, IAgent agent, params UserMessage[] messages)
    {
        var payload = new AgentPreStepPayload
        {
            Agent = agent,
            Turn = 1,
            Step = 1,
            Messages = messages,
            Signal = CancellationToken.None,
        };
        var raw = ctx.Waterfall(
            AgentEventNames.PreStep,
            [payload],
            () => new EnterPreStep(payload.Messages));
        return (PreStepDecision)Unwrap(raw)!;  // Enter / Reject 由 Cordis 瀑布合成
    }

    private static object? Unwrap(object? raw) => raw switch
    {
        Task<object?> task => task.GetAwaiter().GetResult(),
        Task task => task.GetType().GetProperty("Result")?.GetValue(task),
        _ => raw,
    };

    private static IReadOnlyList<UserMessage>? AdditionalOf(PostToolDecision? decision) => decision switch
    {
        PostToolDecision.AcceptContent content => content.AdditionalContexts,
        PostToolDecision.AcceptValue value => value.AdditionalContexts,
        PostToolDecision.Block block => block.AdditionalContexts,
        _ => null,
    };

    /// <summary>把"下一次请求会附上的上下文"里本插件的那条摘出来（没有则 null）。</summary>
    private static string? ReminderText(PostToolDecision? decision)
    {
        var additional = AdditionalOf(decision);
        if (additional is null)
        {
            return null;
        }

        foreach (var message in additional)
        {
            if (message.Source is OpaqueMessageSource { Kind: RepeatToolReminderSource.MarkerKind }
                && message.Content.OfType<TextBlock>().FirstOrDefault() is { } block)
            {
                return block.Text;
            }
        }

        return null;
    }

    private static string? ReminderSummary(PostToolDecision? decision)
    {
        var additional = AdditionalOf(decision);
        foreach (var message in additional ?? [])
        {
            if (message.Source is OpaqueMessageSource source
                && source.Kind == RepeatToolReminderSource.MarkerKind
                && source.Form is NoticeMessageSourceForm notice)
            {
                return notice.Summary;
            }
        }

        return null;
    }

    /// <summary>
    /// 最小的代理替身（pre-step 载荷要求 <see cref="IAgent"/>；链键只用它的引用身份，
    /// 所以其余成员一律桩掉 —— 判据从不调用它们）。
    /// </summary>
    private sealed class ProbeAgent : IAgent
    {
        private readonly global::Dsh.Session.Session _session =
            global::Dsh.Session.Session.Create(new SessionId("probe-" + Guid.NewGuid().ToString("n")));

        public SessionId Id => _session.Id;
        public AgentOptions Options { get; } = new() { Provider = "mock", Model = "mock" };
        global::Dsh.Session.Session IPromptSubject.Session => _session;
        public IInbox Inbox => throw new NotSupportedException("probe");
        public AgentStatus Status => throw new NotSupportedException("probe");
        public Context Ctx => throw new NotSupportedException("probe");
        public Task WhenIdleAsync() => Task.CompletedTask;
        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) => throw new NotSupportedException("probe");
        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) => throw new NotSupportedException("probe");
        public void Send(UserMessage message, InboxTarget target, bool wakeup) => throw new NotSupportedException("probe");
        public void Followup(UserMessage message) => throw new NotSupportedException("probe");
        public void Steer(UserMessage message) => throw new NotSupportedException("probe");
        public void Inject(UserMessage message) => throw new NotSupportedException("probe");
    }

    // ── ① 宿主显式注册 ──────────────────────────────────────────────────────

    [Fact]
    public async Task TheHostResolvesTheDeclarationFromAnExplicitlyRegisteredTable()
    {
        var table = new PluginTable()
            .Register(RepeatToolReminder.PluginName, RepeatToolReminder.Declaration);

        var resolved = await table.ResolveAsync(RepeatToolReminder.PluginName);
        Assert.Equal(RepeatToolReminder.PluginName, resolved.Name);

        // 装配后监听器真的在表里（post-execute 有响应），证明"注册 → resolve → callback"闭环。
        var ctx = new Context();
        resolved.Callback(ctx, new RepeatToolReminderConfig());
        var agent = new ProbeAgent();

        // 第一次 probe 调用：计数 1，不响（默认阈值 3）——但链已建立（第 3 次会响）。
        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        var third = Send(ctx, agent, Probe, "{\"q\":\"same\"}");

        Assert.Equal(RepeatToolReminder.GentleReminder, ReminderText(third));
    }

    // ── ② 阈值分级 ──────────────────────────────────────────────────────────

    [Fact]
    public void RemindsGentlyAtTheFirstDefaultThresholdAndInDetailAtTheSecond()
    {
        var ctx = Mount();
        var agent = new ProbeAgent();

        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        var third = Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        var fourth = Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        var fifth = Send(ctx, agent, Probe, "{\"q\":\"same\"}");

        // ⚠️ 温和文案键在 thresholds[0]（默认 3），不是字面量 3。
        Assert.Equal(RepeatToolReminder.GentleReminder, ReminderText(third));
        Assert.Null(ReminderText(fourth));

        var detail = ReminderText(fifth);
        Assert.NotNull(detail);
        Assert.Contains("Repeated tool call detected:", detail, StringComparison.Ordinal);
        Assert.Contains("- tool: probe", detail, StringComparison.Ordinal);
        Assert.Contains("- consecutive_calls: 5", detail, StringComparison.Ordinal);
        Assert.True(detail.Contains("- arguments: {\"q\":\"same\"}", StringComparison.Ordinal), detail);
        Assert.Equal("probe × 5", ReminderSummary(fifth));
    }

    [Fact]
    public void ACustomFirstThresholdKeepsTheGentleThenDetailedEscalation()
    {
        var ctx = Mount(new RepeatToolReminderConfig(Thresholds: [2, 4]));
        var agent = new ProbeAgent();

        Send(ctx, agent, Probe, "{\"a\":1}");
        var second = Send(ctx, agent, Probe, "{\"a\":1}");
        Send(ctx, agent, Probe, "{\"a\":1}");
        var fourth = Send(ctx, agent, Probe, "{\"a\":1}");

        Assert.Equal(RepeatToolReminder.GentleReminder, ReminderText(second));
        Assert.Contains("- consecutive_calls: 4", ReminderText(fourth), StringComparison.Ordinal);
    }

    // ── ③ 链语义 ────────────────────────────────────────────────────────────

    [Fact]
    public void ADifferentTrackedCallResetsTheChain()
    {
        var ctx = Mount();
        var agent = new ProbeAgent();

        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Send(ctx, agent, Other, "{\"q\":\"same\"}");
        var back = Send(ctx, agent, Probe, "{\"q\":\"same\"}");

        // 换了个被跟踪的调用 ⇒ probe 的链回到 1（对 other 同理，各自独立）。
        Assert.Null(ReminderText(back));
    }

    [Fact]
    public void UntrackedCallsAreTransparentNeitherCountingNorResetting()
    {
        var ctx = Mount(new RepeatToolReminderConfig(Exclude: [Probe]));
        var agent = new ProbeAgent();

        Send(ctx, agent, Other, "{\"q\":\"same\"}");
        Send(ctx, agent, Probe, "{\"q\":\"same\"}"); // 透明：不计数也不重置
        Send(ctx, agent, Other, "{\"q\":\"same\"}");

        // ⚠️ 第三次 other 到达默认阈值 3 ⇒ 温和提醒。
        //    这恰恰证明 probe 的调用是透明的：若它被当成重置，other 的链就断了、不会响。
        var third = Send(ctx, agent, Other, "{\"q\":\"same\"}");
        Assert.Equal(RepeatToolReminder.GentleReminder, ReminderText(third));
    }

    [Fact]
    public void ChainsAreKeptPerAgent()
    {
        var ctx = Mount();
        var first = new ProbeAgent();
        var second = new ProbeAgent();

        Send(ctx, first, Probe, "{\"q\":\"same\"}");
        Send(ctx, second, Probe, "{\"q\":\"same\"}");
        var secondAgentSecondCall = Send(ctx, second, Probe, "{\"q\":\"same\"}");

        // 第二个代理自己的链只到 2 ⇒ 不响；第一个代理的计数不影响它。
        Assert.Null(ReminderText(secondAgentSecondCall));
    }

    [Fact]
    public void ACallWithoutAnAgentDoesNotParticipate()
    {
        var ctx = Mount();
        object? direct = null; // 直接 ctx.tools.execute() 的调用者没有模型可提醒

        var first = Send(ctx, direct!, Probe, "{\"q\":\"same\"}");
        Send(ctx, direct!, Probe, "{\"q\":\"same\"}");
        var third = Send(ctx, direct!, Probe, "{\"q\":\"same\"}");

        Assert.Null(ReminderText(first));
        Assert.Null(ReminderText(third));
    }

    // ── ④ canonicalize 与 preview ───────────────────────────────────────────

    [Fact]
    public void ArgumentObjectsThatDifferOnlyInKeyOrderCanonicalizeIdentically()
    {
        var ctx = Mount();
        var agent = new ProbeAgent();

        Send(ctx, agent, Probe, "{\"a\":1,\"b\":2}");
        Send(ctx, agent, Probe, "{\"b\":2,\"a\":1}");
        var third = Send(ctx, agent, Probe, "{\"a\":1,\"b\":2}");

        // 链键比较的是规范化后的串 ⇒ 第三次连击到 3 ⇒ 温和提醒。
        Assert.Equal(RepeatToolReminder.GentleReminder, ReminderText(third));
    }

    [Fact]
    public void PreviewCapsTheQuotedArgumentsButNotTheChainKey()
    {
        var ctx = Mount(new RepeatToolReminderConfig(ArgumentsPreviewChars: 10));
        var agent = new ProbeAgent();
        var longArgs = "{\"q\":\"" + new string('x', 60) + "\"}";

        Send(ctx, agent, Probe, longArgs);
        Send(ctx, agent, Probe, longArgs);
        Send(ctx, agent, Probe, longArgs);
        Send(ctx, agent, Probe, longArgs);
        var fifth = Send(ctx, agent, Probe, longArgs);

        var detail = ReminderText(fifth);
        Assert.NotNull(detail);
        // ⚠️ 链键用全量串 ⇒ 5 次仍构成同一条链（截断只约束文本）；详细档才引用参数。
        Assert.Contains("- consecutive_calls: 5", detail, StringComparison.Ordinal);
        Assert.Contains("… (+", detail, StringComparison.Ordinal);
        Assert.Contains("more chars)", detail, StringComparison.Ordinal);
        // 全量串不该出现在提醒里。
        Assert.DoesNotContain(new string('x', 60), detail, StringComparison.Ordinal);
    }

    // ── ⑤ fold-onto-downstream ──────────────────────────────────────────────

    [Fact]
    public void FoldsTheReminderOntoABlockedDownstream()
    {
        var ctx = Mount();
        var agent = new ProbeAgent();

        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        var blocked = PostToolDecisions.Block(
            [new TextBlock("denied by policy")]);
        var third = Send(ctx, agent, Probe, "{\"q\":\"same\"}", blocked);

        // ⚠️ 被拦的调用同样收到提醒（fold 两支都带 additionalContexts），feedback 原样保留。
        var decision = Assert.IsType<PostToolDecision.Block>(third);
        Assert.Single(decision.Feedback.OfType<TextBlock>(), textBlock => textBlock.Text == "denied by policy");
        var additional = decision.AdditionalContexts;
        Assert.NotNull(additional);
        Assert.Equal(RepeatToolReminder.GentleReminder, ReminderText(decision));
    }

    // ── ⑥ 用户插话重置 ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreStepResetsTheChainOnAUserInterjection(bool browser)
    {
        var ctx = Mount();
        var agent = new ProbeAgent();

        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Send(ctx, agent, Probe, "{\"q\":\"same\"}");

        // 用户插一条话（source.kind == 'user'）⇒ pre-step 删链。
        PreStep(
            ctx,
            agent,
            Messages.CreateUserMessage(
                [new TextBlock("stop that")],
                browser ? new BrowserPromptSource("req", null, null) : UserMessageSource.Instance));

        var third = Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Assert.Null(ReminderText(third));
    }

    [Fact]
    public void PreStepLeavesTheChainAloneWhenNoUserMessageArrived()
    {
        var ctx = Mount();
        var agent = new ProbeAgent();

        Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Send(ctx, agent, Probe, "{\"q\":\"same\"}");

        // 没有用户插话（例如一条工具结果回注）⇒ 链保持。
        PreStep(
            ctx,
            agent,
            Messages.CreateUserMessage(
                [new TextBlock("notice from elsewhere")],
                RepeatToolReminderSource.Create("elsewhere")));

        var third = Send(ctx, agent, Probe, "{\"q\":\"same\"}");
        Assert.Equal(RepeatToolReminder.GentleReminder, ReminderText(third));
    }

    // ── ⑦ fail-loud 配置校验 ────────────────────────────────────────────────

    [Fact]
    public void AnEmptyThresholdListFailsLoudAtLoad()
    {
        var failure = Assert.Throws<ArgumentException>(
            () => RepeatToolReminder.Apply(new Context(), new RepeatToolReminderConfig(Thresholds: [])));
        Assert.Contains("`thresholds` must not be empty", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AThresholdBelowTwoFailsLoudAtLoad()
    {
        var failure = Assert.Throws<ArgumentException>(
            () => RepeatToolReminder.Apply(new Context(), new RepeatToolReminderConfig(Thresholds: [1, 5])));
        Assert.Contains("invalid threshold 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("integer >= 2", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateThresholdsFailLoudAtLoad()
    {
        var failure = Assert.Throws<ArgumentException>(
            () => RepeatToolReminder.Apply(new Context(), new RepeatToolReminderConfig(Thresholds: [3, 3, 5])));
        Assert.Contains("`thresholds` must not contain duplicates", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APreviewCapBelowOneFailsLoudAtLoad()
    {
        var failure = Assert.Throws<ArgumentException>(
            () => RepeatToolReminder.Apply(new Context(), new RepeatToolReminderConfig(ArgumentsPreviewChars: 0)));
        Assert.Contains("invalid argumentsPreviewChars 0", failure.Message, StringComparison.Ordinal);
        Assert.Contains("integer >= 1", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANonPluginConfigTypeFailsLoudAtLoad()
    {
        var failure = Assert.Throws<ArgumentException>(
            () => RepeatToolReminder.Apply(new Context(), "not a config"));
        Assert.Contains("config must be", failure.Message, StringComparison.Ordinal);
    }
}
