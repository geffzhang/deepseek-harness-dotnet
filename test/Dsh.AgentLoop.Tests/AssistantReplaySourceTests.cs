namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 助手重放来源的 provider／model／replayState 逐字穿过落盘与派生历史（上游
/// <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('assistant replay provider and model fields')</c> <c>:60</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十三次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本 34432／34625 把 <c>:60</c> 写成「<c>ReplayEnvelope</c> 保真已由
/// <c>AssistantStreamAttemptTests</c>／<c>MaxTokensAnchorTests</c>／<c>Dsh.Ai.*</c>
/// 多层判过 ⇒ 维持原判」。按 §198 逐格一撞才发现三处判的是**另外两条路径**：
/// <c>AssistantStreamAttemptTests.KeepsTheVisiblePrefixUsageAndTerminalReplayStateOfAnInterruptedAttempt</c>
/// 判的是<b>流装配层</b> <c>settled.ReplayState</c> 的 <c>Assert.Same</c>；
/// <c>MaxTokensAnchorTests</c> 判的是<b>请求投影层</b>第二趟请求里
/// <c>Messages[2].Source.ReplayState.Blocks</c> 的剪枝；
/// <c>Dsh.Ai.*</c> 全是编解码与块装配的单元层。
/// 没有一条判过「落盘 <c>assistant/message</c> 事件的 <c>Message.Source</c>」
/// 或「<c>Session.DeriveMessages()</c> 末条同值」⇒
/// <b>「单元判据 ≠ 入口判据」又一例</b>。
/// 按 §291「判据单位是观察点、不是 <c>it</c> 行数」，这一条 <c>it</c> 的
/// 「落盘 source」／「派生 source」／「请求 source」三格，加上
/// 「<c>replayState</c> 容器脱钩」的补格，凑得出三条同族判据。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游在 <c>finish</c> chunk 上挂
/// <c>replayState = { response: { private: 'state' }, blocks: ['block-meta'] }</c>
/// ⇒ 本仓 <c>new FinishChunk(StopFinish.Instance, new ReplayEnvelope(response, blocks))</c>；
/// 上游 <c>toEqual({kind:'model', provider:'mock', model:'next-model', replayState})</c>
/// 深比较 ⇒ 本仓逐字段钉 <c>ModelMessageSource.Kind</c>／<c>Provider</c>／<c>Model</c>
/// 与 <c>ReplayEnvelope.Response</c>／<c>Blocks</c>；
/// 上游 <c>deriveMessages().at(-1)?.source</c> ⇒ <c>DeriveMessages()[^1]</c>；
/// <c>textResponse('unchanged')</c> ⇒ 脚本化的文本块＋<c>StopFinish</c>。
/// 均为夹具写法等价物／等价后果，<c>diff_register.py check</c> 不新增号。
/// </para>
/// </remarks>
public sealed class AssistantReplaySourceTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    private sealed record DriverStack(
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    private static async Task<DriverStack> StartAsync(ReplayEnvelope replay)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        var adapter = new ScriptedAdapter(replay);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("replay-state"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "next-model" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);
        return new DriverStack(agent, session, adapter);
    }

    /// <summary>上游那一份 <c>replayState</c> 的无损等价物。</summary>
    private static ReplayEnvelope Replay(List<object?>? blocks = null) =>
        new(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["private"] = "state" },
            blocks ?? new List<object?> { "block-meta" });

    /// <summary>跑完一趟纯文本回合。</summary>
    private static async Task<DriverStack> RunAsync(ReplayEnvelope replay)
    {
        var stack = await StartAsync(replay);
        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();
        Assert.Single(stack.Adapter.Requests);
        return stack;
    }

    /// <summary>
    /// 再唤醒一趟：本片补格要读「请求里的那条助手消息」，而第一趟请求里
    /// 只有 user，助手回复是它的结果 ⇒ 只有第二趟的历史里才会带上它。
    /// </summary>
    private static async Task WakeAgainAsync(DriverStack stack)
    {
        stack.Agent.Followup(Message("continue"));
        await stack.Agent.WhenIdleAsync();
        Assert.Equal(2, stack.Adapter.Requests.Count);
    }

    /// <summary>把一份模型来源逐字段压成字符串（<c>toEqual</c> 深比较的等价物）。</summary>
    private static string[] SourceShape(MessageSource source)
    {
        var model = Assert.IsType<ModelMessageSource>(source);
        var envelope = Assert.IsType<ReplayEnvelope>(model.ReplayState);
        var response = Assert.IsType<Dictionary<string, object?>>(envelope.Response);
        return
        [
            model.Kind,
            model.Provider,
            model.Model,
            Assert.IsType<string>(response["private"]),
            .. (envelope.Blocks ?? []).Select(static block => Assert.IsType<string>(block)),
        ];
    }

    private static readonly string[] ExpectedSource =
        ["model", "mock", "next-model", "state", "block-meta"];

    /// <summary>
    /// 上游第一格：落盘 <c>assistant/message</c> 的 <c>message.source</c> 逐字。
    /// 补格：恰好一条助手事件、请求真的发出、末条回复逐字 <c>unchanged</c>。
    /// </summary>
    [Fact]
    public async Task AnAssistantReplaySourceRecordsProviderModelAndEnvelopeVerbatim()
    {
        var stack = await RunAsync(Replay());

        var assistant = Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(ExpectedSource, SourceShape(assistant.Message.Source));
        Assert.Equal(
            [new TextBlock("unchanged")],
            assistant.Message.Content);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游第二格：<c>deriveMessages().at(-1).source</c> 同值；
    /// 补格：请求里那条助手消息也同值（三处不是各写各的）、且都是同一条落盘消息。
    /// </summary>
    [Fact]
    public async Task TheDerivedHistoryAndTheRequestKeepTheSameReplaySource()
    {
        var stack = await RunAsync(Replay());

        var assistant = Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        var derived = Assert.IsType<AssistantMessage>(stack.Session.DeriveMessages()[^1]);
        Assert.Equal(ExpectedSource, SourceShape(derived.Source));
        Assert.Equal(SourceShape(assistant.Message.Source), SourceShape(derived.Source));

        // 独立 oracle：下一趟请求的历史里那条助手消息也带同一份来源，
        // 不是只在会话侧凑出来的（第一趟请求里只有 user，助手是它的结果）。
        await WakeAgainAsync(stack);
        var inRequest = Assert.Single(
            stack.Adapter.Requests[1].Messages.OfType<AssistantMessage>());
        Assert.Equal(ExpectedSource, SourceShape(inRequest.Source));
        Assert.Equal(
            [new TextBlock("unchanged")],
            inRequest.Content);
    }

    /// <summary>
    /// 上游没断过的那一半：<c>replayState</c> 的容器在落盘前必须脱钩，
    /// 调用方事后改自己的 <c>blocks</c> 不许倒灌进日志／派生历史／请求。
    /// </summary>
    [Fact]
    public async Task AReplayEnvelopeIsDetachedBeforeItIsLogged()
    {
        var blocks = new List<object?> { "block-meta" };
        var stack = await RunAsync(Replay(blocks));

        // 正对照：改之前逐字是上游那一份。
        var assistant = Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(ExpectedSource, SourceShape(assistant.Message.Source));

        blocks.Add("mutated by the caller");

        // 脱钩有牙齿：容器没换副本的话，这三处都会跟着变成两块。
        Assert.Equal(ExpectedSource, SourceShape(assistant.Message.Source));
        Assert.Equal(
            ExpectedSource,
            SourceShape(Assert.IsType<AssistantMessage>(stack.Session.DeriveMessages()[^1]).Source));

        await WakeAgainAsync(stack);
        Assert.Equal(
            ExpectedSource,
            SourceShape(Assert.Single(
                stack.Adapter.Requests[1].Messages.OfType<AssistantMessage>()).Source));
    }

    /// <summary>上游 <c>textResponse('unchanged')</c> ＋带 <c>replayState</c> 的 finish。</summary>
    private sealed class ScriptedAdapter(ReplayEnvelope replay) : LlmAdapter
    {
        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            lock (Requests)
            {
                Requests.Add(options);
            }

            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, "unchanged");
            yield return new BlockEndChunk(0, new TextBlock("unchanged"));
            yield return new FinishChunk(StopFinish.Instance, replay);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
