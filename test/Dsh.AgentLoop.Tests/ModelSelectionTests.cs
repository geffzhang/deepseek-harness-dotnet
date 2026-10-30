namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Json;
using Dsh.SystemPrompt;

/// <summary>
/// 代理级模型选择（上游 <c>tests/model-selection.spec.ts</c>，4 个 <c>it</c> 全部落地，另加 2 条本仓自补）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片的核心不是"改得对"，是"没变的时候真的没变"。</b> 第一条用例里三处
/// <c>Assert.Same</c> 判的是"没有选择时请求配置<b>原样</b>交回去"——写成"内容相等的副本"
/// 会让每一步都重建一份配置，而下游按引用判"配置换没换"的判据会跟着全部改写，
/// 症状是每轮多分配一份历史、永远不报错。
/// </para>
/// <para>
/// <b>另两条本仓自补的用例，理由各不相同。</b> 一条钉住"装配那边<b>先</b>拍快照再委派"
/// （写成先委派再读，一次在瀑布内部发生的切换会把变量换成下一步的选择，而请求那半还是旧的）；
/// 一条钉住通知的来源就是 <c>model-selection</c> 这个 kind、且 <c>FormOf</c> 读得出它的 summary
/// （本仓为它加了 <see cref="ModelSelectionMessageSource"/> 这个封闭子类，`C252`）。
/// </para>
/// </remarks>
public sealed class ModelSelectionTests
{
    /// <summary>一次前步要送进去的那条输入（模块级一份，与上游同形）。</summary>
    private static readonly UserMessage Input =
        Messages.CreateUserMessage([new TextBlock("continue")], UserMessageSource.Instance);

    /// <summary>没有选择时：装配变量为空，请求配置原样交回，释放之后两半都回到没有。</summary>
    [Fact]
    public async Task SnapshotsPromptVariablesAndRequestRoutingTogetherThenDisposesItsListeners()
    {
        var ctx = new Context();
        var service = new SystemPrompt(ctx, new SystemPromptConfig());
        var selection = new ModelSelectionRef();
        var install = ModelSelectionInstaller.Install(ctx, selection);
        var agent = new TestAgent("model-selection", ctx);
        var seed = new LlmCallConfig { Provider = "seed", Model = "seed", Temperature = 0.2 };

        Assert.Empty(service.Assemble().Variables);
        Assert.Same(seed, await RequestAsync(ctx, agent, 0, seed));

        selection.Current = new ModelSelection
        {
            Provider = "alpha",
            Model = "a1",
            ReasoningEffort = new ReasoningEffortId("high"),
        };
        var routed = service.Assemble().Variables;
        Assert.Equal("alpha", routed["provider"]);
        Assert.Equal("a1", routed["model"]);

        // 只改 Current、不再装配：请求仍然用这一步拍下来的那一份（alpha/a1），不是 beta/b1。
        selection.Current = new ModelSelection { Provider = "beta", Model = "b1" };
        Assert.Equal(
            new LlmCallConfig
            {
                Provider = "alpha",
                Model = "a1",
                ReasoningEffort = new ReasoningEffortId("high"),
                Temperature = 0.2,
            },
            await RequestAsync(ctx, agent, 0, seed));

        var reassembled = service.Assemble().Variables;
        Assert.Equal("beta", reassembled["provider"]);
        Assert.Equal("b1", reassembled["model"]);

        // 继承来的推理强度必须被清掉：新选择没有强度，就该回到新模型自己的默认行为。
        var inherited = new LlmCallConfig
        {
            Provider = "alpha",
            Model = "a1",
            ReasoningEffort = new ReasoningEffortId("max"),
            Temperature = 0.2,
        };
        Assert.Equal(
            new LlmCallConfig { Provider = "beta", Model = "b1", Temperature = 0.2 },
            await RequestAsync(ctx, agent, 1, inherited));

        install.Dispose();

        Assert.Empty(service.Assemble().Variables);
        Assert.Same(seed, await RequestAsync(ctx, agent, 0, seed));
    }

    /// <summary>同 provider 与跨 provider 的路由变化各自按装配时的选择出通知。</summary>
    [Fact]
    public async Task AnnouncesSameProviderAndCrossProviderRouteChangesFromTheAssembledSelection()
    {
        using var harness = Mount(
            new ModelSelection { Provider = "alpha", Model = "a1" },
            new ModelSelection { Provider = "alpha", Model = "a0" });

        var decision = await PreStepAsync(harness);
        AssertNotice(Assert.IsType<EnterPreStep>(decision).Messages[1], "a0", "a1");

        harness.Selection.Current = new ModelSelection { Provider = "beta", Model = "b1" };
        harness.Service.Assemble();
        harness.Selection.Current = new ModelSelection { Provider = "alpha", Model = "a2" };

        decision = await PreStepAsync(harness);
        AssertNotice(Assert.IsType<EnterPreStep>(decision).Messages[1], "alpha/a0", "beta/b1");

        harness.Service.Assemble();
        decision = await PreStepAsync(harness);
        AssertNotice(Assert.IsType<EnterPreStep>(decision).Messages[1], "a0", "a2");
    }

    /// <summary>首次、同路由、只改强度、被否决、已取消、已释放这六种情况都不出通知。</summary>
    [Fact]
    public async Task DoesNotAnnounceInitialSameRouteEffortOnlyRejectedAbortedOrDisposedSteps()
    {
        using var harness = Mount(new ModelSelection { Provider = "alpha", Model = "a0" });

        // 还没有请求头：没有"上面那些回合"可言。
        AssertEnter(await PreStepAsync(harness), Input);

        AppendHeader(harness, new LlmCallConfig { Provider = "alpha", Model = "a0" });
        harness.Selection.Current = new ModelSelection
        {
            Provider = "alpha",
            Model = "a0",
            ReasoningEffort = new ReasoningEffortId("high"),
        };
        harness.Service.Assemble();

        // 只改了推理强度：模型没换，那句话会是假话。
        AssertEnter(await PreStepAsync(harness), Input);

        harness.Selection.Current = new ModelSelection { Provider = "alpha", Model = "a1" };
        harness.Service.Assemble();

        var rejected = await AgentEvents.For(harness.Ctx, harness.Agent).PreStepAsync(
            1,
            1,
            [],
            CancellationToken.None,
            () => Task.FromResult<PreStepDecision>(PreStepDecision.Reject));
        Assert.IsType<RejectPreStep>(rejected);

        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        AssertEnter(await PreStepAsync(harness, signal: aborted.Token), Input);

        harness.Dispose();
        AssertEnter(await PreStepAsync(harness), Input);
    }

    /// <summary>空的"不调用"决定原样保留；被掏空的工具续跑仍然出通知。</summary>
    [Fact]
    public async Task PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation()
    {
        using var harness = Mount(
            new ModelSelection { Provider = "alpha", Model = "a1" },
            new ModelSelection { Provider = "alpha", Model = "a0" });

        // 第一步就是空的：循环会跳过它，于是不该被"上面那些回合"指到。
        AssertEnter(await PreStepAsync(harness, messages: []));

        // 第二步、但边界这一趟本来带着输入：那句空是"这一批被改写没了"，不是续跑。
        AssertEnter(await PreStepAsync(harness, messages: [], step: 2));

        // 第二步、而且边界这一趟什么都没带：这才是被掏空的续跑，它会让模型接着读上面的回合。
        var decided = await PreStepAsync(harness, messages: [], offered: [], step: 2);
        var enter = Assert.IsType<EnterPreStep>(decided);
        Assert.Single(enter.Messages);
        AssertNotice(enter.Messages[0], "a0", "a1");
    }

    /// <summary>装配先拍快照、再委派：瀑布内部发生的切换只影响下一步。</summary>
    /// <remarks>
    /// <b>上游没有这一条，是本仓补的。</b> 那句话（"先拍快照再委派"）写在两份文档里，
    /// 而 4 条上游用例一条都判不到它——把读 <c>Current</c> 的那一行挪到 <c>next()</c> 之后，
    /// 四条全绿。这里用一个后注册的监听器在更内层改掉选择来钉住它：正确实现的变量是
    /// alpha/a1（拍下来的），先委派的实现会拿到 beta/b1（此时已经改了）。
    /// </remarks>
    [Fact]
    public void SnapshotsTheSelectionBeforeDelegatingIntoTheWaterfall()
    {
        var ctx = new Context();
        var service = new SystemPrompt(ctx, new SystemPromptConfig());
        var selection = new ModelSelectionRef
        {
            Current = new ModelSelection { Provider = "alpha", Model = "a1" },
        };
        using var install = ModelSelectionInstaller.Install(ctx, selection);

        // 后注册的监听器在更内层：它在自己被调用时改掉选择，然后照常委派。
        ctx.On(
            SystemPrompt.AssembleEvent,
            args =>
            {
                selection.Current = new ModelSelection { Provider = "beta", Model = "b1" };
                return ((Func<object?>)args[^1]!)();
            });

        var assembly = service.Assemble();

        Assert.Equal("alpha", assembly.Variables["provider"]);
        Assert.Equal("a1", assembly.Variables["model"]);
        Assert.Equal("alpha", selection.Assembled!.Provider);
    }

    /// <summary>通知排在这一批被改写<b>之后</b>——它读的是别的监听器改完的结果。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游没有这一条，是本仓补的。</b> 那个监听器是 <c>prepend: true</c> 注册的，
    /// 于是它在瀑布的<b>最外层</b>：别的监听器先改写这一批，它在返回的路上才决定要不要补通知。
    /// 把 <c>prepend</c> 去掉它就成了最内层，读到的是"还没被改写"的那一批，
    /// 于是通知会插在改写<b>之前</b>——四个上游用例一条都看不出来（它们只挂了一个监听器）。
    /// </para>
    /// <para>
    /// <b>判据是消息的顺序，不是"有没有通知"。</b> 两种顺序里通知都在，
    /// 差的是它落在标记消息的前面还是后面；只数条数会让两种实现同时通过。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AddsItsNoticeAfterListenersThatRewriteTheStepBatch()
    {
        var marker = Messages.CreateUserMessage([new TextBlock("rewritten")], UserMessageSource.Instance);
        var ctx = new Context();
        var service = new SystemPrompt(ctx, new SystemPromptConfig());
        var selection = new ModelSelectionRef
        {
            Current = new ModelSelection { Provider = "alpha", Model = "a1" },
        };
        var agent = new TestAgent("model-selection", ctx);
        agent.Session.Append(
            new RequestHeaderEvent(
                new EpochHeader { Config = new LlmCallConfig { Provider = "alpha", Model = "a0" } },
                RequestHeaderReason.Initial));

        // 内层可能是本仓那个"异步监听器"（`Task<object>`），也可能是最内层行为（`Task<T>`）：
        // 两者不协变，所以这里和 `AgentEvents.UnwrapAsync` 一样要分开认。
        static async Task<PreStepDecision> SettleAsync(object? pending) =>
            (PreStepDecision)(pending switch
            {
                Task<PreStepDecision> typed => await typed,
                Task<object> boxed => await boxed,
                _ => pending,
            })!;

        async Task<object?> RewriteAsync(object?[] arguments)
        {
            var next = (Func<object?>)arguments[^1]!;
            var inner = await SettleAsync(next());
            var rewritten = Assert.IsType<EnterPreStep>(inner);

            return new EnterPreStep([.. rewritten.Messages, marker]);
        }

        // 先注册的监听器在更外层，会被 prepend 挤到里面去；它把这一批改写一遍再往里交。
        ctx.On(AgentEventNames.PreStep, args => RewriteAsync(args));

        using var install = ModelSelectionInstaller.Install(ctx, selection);
        service.Assemble();

        var decided = await AgentEvents.For(ctx, agent).PreStepAsync(
            1,
            1,
            [Input],
            CancellationToken.None,
            () => Task.FromResult<PreStepDecision>(new EnterPreStep([Input])));

        var enter = Assert.IsType<EnterPreStep>(decided);

        Assert.Equal(3, enter.Messages.Count);
        Assert.Same(Input, enter.Messages[0]);
        Assert.Same(marker, enter.Messages[1]);
        AssertNotice(enter.Messages[2], "a0", "a1");
    }

    /// <summary>通知的来源是本仓的封闭子类，而且 <c>FormOf</c> 读得出它的 summary。</summary>
    /// <remarks>
    /// <b>这条判的是 `C252` 那个子类的必要性。</b> 没有它，那句通知会退化成不透明来源：
    /// 文本还在，但"这是一条通知、它的一句话是 a0 → a1"这个判断就没了。
    /// </remarks>
    [Fact]
    public async Task MarksTheSwitchNoticeWithItsOwnSourceKindAndReadableSummary()
    {
        using var harness = Mount(
            new ModelSelection { Provider = "alpha", Model = "a1" },
            new ModelSelection { Provider = "alpha", Model = "a0" });

        var enter = Assert.IsType<EnterPreStep>(await PreStepAsync(harness));
        var source = Assert.IsType<ModelSelectionMessageSource>(enter.Messages[1].Source);

        Assert.Equal("model-selection", source.Kind);
        var form = Assert.IsType<NoticeMessageSourceForm>(MessageSources.FormOf(source));
        Assert.Equal("a0 → a1", form.Summary);
    }

    /// <summary>那句通知是<b>耐久</b>的：它必须能写进日志、并且原样读回自己的类型。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游没有这一条，因为上游那边这一步是白送的：</b> 来源的 <c>kind</c> 只是
    /// <c>MessageSourceMap</c> 上的一个键，编解码器认识整张映射表，于是"能产出"就"能落盘"。
    /// 本仓的桥是**逐个类型**的 <c>switch</c>，漏一支的后果是
    /// <c>Session.append</c> 当场 <c>NotSupportedException</c>——而它只在
    /// <b>这句通知真的要落盘那一刻</b>才发作：切片里的十四条用例全绿，跑起来第一步就炸。
    /// </para>
    /// <para>
    /// <b>读侧那一支的失误更安静。</b> 少了它，日志照样写得进去、读得回来，
    /// 只是回来的是不透明来源：字节没丢，但"这是一条切模型通知"没了，
    /// 于是任何 <c>is ModelSelectionMessageSource</c> 的判断静默变成假。
    /// 所以这条用例两头都断：写出去的形状、读回来的类型。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RoundTripsTheSwitchNoticeThroughTheSessionJsonBridge()
    {
        using var harness = Mount(
            new ModelSelection { Provider = "alpha", Model = "a1" },
            new ModelSelection { Provider = "alpha", Model = "a0" });

        var enter = Assert.IsType<EnterPreStep>(await PreStepAsync(harness));
        var notice = enter.Messages[1];

        var reloaded = SessionMessageNode.ReadUser(SessionMessageNode.Encode(notice), "notice");

        var source = Assert.IsType<ModelSelectionMessageSource>(reloaded.Source);
        Assert.Equal("model-selection", source.Kind);
        Assert.Equal(
            "a0 → a1",
            Assert.IsType<NoticeMessageSourceForm>(MessageSources.FormOf(source)).Summary);
        Assert.Equal(
            Assert.IsType<TextBlock>(Assert.Single(notice.Content)).Text,
            Assert.IsType<TextBlock>(Assert.Single(reloaded.Content)).Text);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装好一套：上下文、装配服务、代理替身、可变选择、三个监听器的句柄。</summary>
    private static Harness Mount(ModelSelection? current, ModelSelection? previous = null)
    {
        var ctx = new Context();
        var service = new SystemPrompt(ctx, new SystemPromptConfig());
        var selection = new ModelSelectionRef { Current = current };
        var install = ModelSelectionInstaller.Install(ctx, selection);
        var agent = new TestAgent("model-selection", ctx);

        var harness = new Harness(ctx, service, agent, selection, install);
        if (previous is not null)
        {
            AppendHeader(
                harness,
                new LlmCallConfig
                {
                    Provider = previous.Provider,
                    Model = previous.Model,
                    ReasoningEffort = previous.ReasoningEffort,
                });
        }

        // 上游夹具在这里先装配一次：于是"当前这一步"的快照就是传进来的那一份。
        service.Assemble();
        return harness;
    }

    /// <summary>往日志里追加一个请求头，按上游夹具的 <c>reason: 'initial'</c>。</summary>
    private static void AppendHeader(Harness harness, LlmCallConfig config) =>
        harness.Agent.Session.Append(
            new RequestHeaderEvent(
                new EpochHeader { Config = config },
                RequestHeaderReason.Initial));

    /// <summary>走一趟前步瀑布，内层行为是"照原样进入"。</summary>
    private static Task<PreStepDecision> PreStepAsync(
        Harness harness,
        IReadOnlyList<UserMessage>? messages = null,
        IReadOnlyList<UserMessage>? offered = null,
        long step = 1,
        CancellationToken signal = default)
    {
        IReadOnlyList<UserMessage> entered = messages ?? [Input];
        IReadOnlyList<UserMessage> boundary = offered ?? [Input];

        return AgentEvents.For(harness.Ctx, harness.Agent).PreStepAsync(
            1,
            step,
            boundary,
            signal,
            () => Task.FromResult<PreStepDecision>(new EnterPreStep(entered)));
    }

    /// <summary>走一趟请求瀑布，内层行为是"就用这份配置"。</summary>
    private static Task<LlmCallConfig> RequestAsync(
        Context ctx,
        TestAgent agent,
        long step,
        LlmCallConfig config) =>
        AgentEvents.For(ctx, agent).RequestAsync(1, step, CancellationToken.None, () => Task.FromResult(config));

    /// <summary>判"进入了这一步，而且消息恰好是这些同一条"。</summary>
    private static void AssertEnter(PreStepDecision decision, params UserMessage[] messages)
    {
        var enter = Assert.IsType<EnterPreStep>(decision);
        Assert.Equal(messages.Length, enter.Messages.Count);
        for (var index = 0; index < messages.Length; index++)
        {
            Assert.Same(messages[index], enter.Messages[index]);
        }
    }

    /// <summary>判一条通知：来源是 model-selection、form 是 notice、正文与 summary 都由两头拼出来。</summary>
    private static void AssertNotice(UserMessage message, string from, string to)
    {
        var source = Assert.IsType<ModelSelectionMessageSource>(message.Source);
        Assert.Equal("model-selection", source.Kind);

        var form = Assert.IsType<NoticeMessageSourceForm>(MessageSources.FormOf(source));
        Assert.Equal($"{from} → {to}", form.Summary);

        var text = Assert.IsType<TextBlock>(Assert.Single(message.Content));
        Assert.Equal(
            $"[model changed: assistant turns above this point were generated by {from}; "
            + $"the session continues with {to}]",
            text.Text);
    }

    /// <summary>一套装好的夹具；释放时摘掉三个监听器。</summary>
    private sealed class Harness(
        Context ctx,
        SystemPrompt service,
        TestAgent agent,
        ModelSelectionRef selection,
        IDisposable install) : IDisposable
    {
        /// <summary>分发上下文（与上游一致：装在根上下文上，于是监听器是全局的）。</summary>
        public Context Ctx { get; } = ctx;

        /// <summary>提示词装配服务。</summary>
        public SystemPrompt Service { get; } = service;

        /// <summary>代理替身（只用到它的会话）。</summary>
        public TestAgent Agent { get; } = agent;

        /// <summary>调用方拥有的可变选择。</summary>
        public ModelSelectionRef Selection { get; } = selection;

        public void Dispose() => install.Dispose();
    }
}
