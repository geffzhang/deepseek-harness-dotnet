namespace Dsh.Guard.RepeatToolReminder.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 插件的**接线层**集成判据（§646 明确记下的缩进缺口，本片补上）：
/// 真 <see cref="ReactLoopAgent"/> + 真派发管线 + 脚本化适配器，
/// 证明提醒真的进了**下一次模型请求**，而不只是写进了会话日志。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么事件层判据替代不了它。</b> 事件层手工驱动两条瀑布，证明的是
/// 「挂在瀑布上的监听器行为对」；这里证明的是**那两条瀑布在真实回合里会被触发**
/// （<c>ToolRuntime</c> 的派发改到 <c>tools/post-execute</c>、<c>ReactLoopAgent</c>
/// 的每步边界走到 <c>agent/pre-step</c>）——两者是不同的失效模式：
/// 监听器写对了但没挂上，事件层全绿而产品无声。
/// </para>
/// <para>
/// <b>夹具与 <c>Dsh.AgentLoop.Tests</c> 同形</b>（`StartDriverAsync` ＋ `ScriptedAdapter`）：
/// 上游那份 spec 也走同一套真 loop 夹具，这里按本仓的形状照抄，不另创。
/// </para>
/// </remarks>
public sealed class RepeatToolReminderIntegrationTests
{
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools);

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装一整套驱动服务，并把插件按宿主显式注册的方式挂上去。</summary>
    private static async Task<DriverStack> StartAsync(
        params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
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
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));

        // ⚠️ 宿主显式注册（用户指定的装配方式）：声明进表、resolve 出来、再 callback。
        var table = new Dsh.Loader.PluginTable()
            .Register(RepeatToolReminder.PluginName, RepeatToolReminder.Declaration);
        var plugin = await table.ResolveAsync(RepeatToolReminder.PluginName);
        _ = plugin.Callback(ctx, new RepeatToolReminderConfig());

        var adapter = new ScriptedAdapter(script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("a1"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        return new DriverStack(ctx, agent, session, adapter, tools);
    }

    private static void RegisterProbe(DriverStack stack) =>
        _ = stack.Tools.Register(
            DefineTool.Create(new DefineToolOptions
            {
                Name = "probe",
                Description = string.Empty,
                Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
                Output = new ToolOutputSpec(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                    (_, value) => [new TextBlock(value as string ?? string.Empty)]),
                Execute = (_, _) => Task.FromResult<object?>("ok"),
            }),
            stack.Ctx);

    private static async Task SendAsync(DriverStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ToolCallScript(
        string id, string name, string arguments) =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId(id), name, arguments),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId(id), name, arguments)),
            new UsageChunk(new TokenUsage(10, 5)),
            new FinishChunk(ToolCallsFinish.Instance));

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, ContentBlockTypes.Text),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    private static string Text(UserMessage message) =>
        string.Join("|", message.Content.OfType<TextBlock>().Select(block => block.Text));

    private static string RequestText(GenerateOptions request) =>
        string.Join(
            "|",
            request.Messages
                .SelectMany(message => message.Content.OfType<TextBlock>())
                .Select(block => block.Text));

    /// <summary>真的经 agent loop 走一遍：提醒进了会话日志**与下一次模型请求**。</summary>
    [Fact]
    public async Task ARealAgentLoopInjectsTheReminderIntoTheNextRequest()
    {
        var stack = await StartAsync(
            ToolCallScript("c0", "probe", "{}"),
            ToolCallScript("c1", "probe", "{}"),
            ToolCallScript("c2", "probe", "{}"),
            ToolCallScript("c3", "probe", "{}"),
            ToolCallScript("c4", "probe", "{}"),
            TextScript("done"));
        RegisterProbe(stack);

        await SendAsync(stack, "go");

        // 诊断优先：先看这一趟到底请求了几次模型（工具没被调度时后面全空）。
        Assert.True(
            stack.Adapter.Requests.Count >= 4,
            "requests=" + stack.Adapter.Requests.Count + "; ends="
            + string.Join("|", stack.Session.SnapshotEvents()
                .Where(static e => e.Type is "turn/end" or "step/end")
                .Select(static e => e.Type + ":" + e.ToString())));

        // ① 会话日志：两次注入（第 3、5 次），来源是本插件的 kind。
        var injected = stack.Session.SnapshotEvents()
            .OfType<UserMessageEvent>()
            .Where(static e => e.Message.Source is OpaqueMessageSource
                { Kind: RepeatToolReminderSource.MarkerKind })
            .ToList();
        Assert.Equal(2, injected.Count);
        Assert.Equal(RepeatToolReminderSource.MarkerKind, injected[0].Message.Source.Kind);
        Assert.Equal(RepeatToolReminder.GentleReminder, Text(injected[0].Message));
        Assert.Contains("- consecutive_calls: 5", Text(injected[1].Message), StringComparison.Ordinal);

        // ② ⚠️ 接线层：第 3 次调用发生在第 3 次请求；提醒必须出现在**紧随其后的**那次请求里。
        var requests = stack.Adapter.Requests;
        Assert.True(requests.Count >= 4, $"expected at least 4 requests, got {requests.Count}");
        Assert.DoesNotContain(
            "You are repeating the exact same tool call",
            RequestText(requests[2]),
            StringComparison.Ordinal);
        Assert.Contains(
            RepeatToolReminder.GentleReminder,
            RequestText(requests[3]),
            StringComparison.Ordinal);
    }

    /// <summary>提醒的来源带 kind 标签，因而不会被渲染成一条用户提问（承重测试）。</summary>
    [Fact]
    public async Task TheReminderCarriesItsOwnSourceSoItNeverLooksLikeAUserPrompt()
    {
        var stack = await StartAsync(
            ToolCallScript("c0", "probe", "{}"),
            ToolCallScript("c1", "probe", "{}"),
            ToolCallScript("c2", "probe", "{}"),
            TextScript("done"));
        RegisterProbe(stack);

        await SendAsync(stack, "go");

        var injected = stack.Session.SnapshotEvents()
            .OfType<UserMessageEvent>()
            .Single(static e => e.Message.Source is OpaqueMessageSource
                { Kind: RepeatToolReminderSource.MarkerKind });

        // ⚠️ 上游原话：an unlabeled context would render as a user prompt in derived history。
        Assert.IsNotType<UserMessageSource>(injected.Message.Source);
        Assert.Equal(RepeatToolReminderSource.MarkerKind, injected.Message.Source.Kind);
        Assert.Equal(
            "probe × 3",
            Assert.IsType<NoticeMessageSourceForm>(injected.Message.Source is OpaqueMessageSource opaque
                ? opaque.Form
                : null).Summary);
    }

    /// <summary>脚本化适配器（上游 <c>MockAdapter</c> 的等价物）。</summary>
    private sealed class ScriptedAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) : LlmAdapter
    {
        private int _calls;

        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            lock (Requests)
            {
                Requests.Add(options);
            }

            var step = script[Math.Min(index, script.Count - 1)];
            await foreach (var chunk in step(options).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        /// <summary>把一批 chunk 逐条吐出来（上游脚本化的最小形态）。</summary>
        public static async IAsyncEnumerable<StreamChunk> Yield(StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
