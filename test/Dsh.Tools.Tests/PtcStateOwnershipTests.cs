namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 <c>ptc.spec.ts</c> 的 <c>describe('PTC state ownership')</c> 那 3 次执行（§230）：
/// 一个代理只占一份环境、它走了就回收，以及"求值说明与语言无关"。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组判的是"寿命"，不是"行为"。</b> <c>stateOwner</c> 让同一个代理的两次
/// <c>run_code</c> 看见同一份环境（第一次 <c>let value = 1</c>、第二次读 <c>value</c>）；
/// 而那份环境活在运行时进程里，模型既看不见也删不掉 ⇒ **谁负责回收**是这一组唯一的题目。
/// 上游把它挂在 <c>agent.ctx.effect(() =&gt; () =&gt; runtime.release(agent))</c> 上；本仓的代理是
/// 不可解释的作用域键，于是那一挂变成 <see cref="IPtcStateOwnerSeam"/>（`C338`）。
/// </para>
/// <para>
/// <b>两个 <c>programFormat</c> 都判。</b> 上游用 <c>it.each</c> 跑 <c>function-body</c> 与
/// <c>repl</c>：两者的差别只在"环境怎么被复用"（REPL 的最后一个表达式是返回值），
/// 而"谁拥有它、什么时候放开"必须两种形态一致——只判一种的话，另一种可以悄悄不走
/// <c>stateOwner</c> 那条路。
/// </para>
/// </remarks>
public sealed class PtcStateOwnershipTests
{
    private const string RunCode = ToolRuntime.RunCodeName;

    private static readonly AbortSignal Idle = new AbortController().Signal;

    /// <summary>上游 2500：一个代理一份环境，代理作用域销毁时回收它，之后就是全新环境。</summary>
    /// <param name="programFormat">运行时报的求值形态。</param>
    /// <remarks>
    /// <b>判据里有三个时刻，缺一个就变成"删除不红"。</b> ① 同一个代理的两次运行带同一个
    /// <c>stateOwner</c>（否则"环境被复用"只是运行时自己的事，工具层一点责任都没有）；
    /// ② 代理的上下文销毁时 <c>release</c> **恰好被调一次**、参数是那个代理；
    /// ③ 之后的无代理运行**不带** <c>stateOwner</c>（全新环境）。
    /// </remarks>
    [Theory]
    [InlineData("function-body")]
    [InlineData("repl")]
    public async Task UsesOneAgentOwnerAndReleasesProviderStateOnDisposal(string programFormat)
    {
        var setup = await MountedAsync(
            language: "typescript",
            programFormat: programFormat,
            instructions: string.Empty);
        var agentContext = new Context();
        var agent = new AgentKey("owned");
        _ = setup.Context.Provide(
            ToolRuntime.StateOwnerServiceName,
            new AgentScopeSeam(agent, agentContext));

        // 声明里不许出现"环境是持久的"这种说法：它只对有状态的 provider 成立，而这里是
        // "这次运行保留环境"的**运行时**属性，不该被写进语言 flavor 的通用文案。
        Assert.DoesNotContain("persistent-in-memory", setup.Description(), StringComparison.Ordinal);

        var first = await RunAsync(setup, "let value = 1", agent);
        var second = await RunAsync(setup, "value", agent);
        Assert.False(first.Value is ToolExecutionResult.Failure);
        Assert.False(second.Value is ToolExecutionResult.Failure);
        Assert.Same(agent, setup.Runtime.LastRequest!.StateOwner);

        await agentContext.Fiber.DisposeAsync();
        Assert.Equal([agent], setup.Runtime.Released);

        var agentless = await RunAsync(setup, "1", agent: null);
        Assert.False(agentless.Value is ToolExecutionResult.Failure);
        Assert.Null(setup.Runtime.LastRequest!.StateOwner);
    }

    /// <summary>上游 2515：求值说明来自 provider，与语言、与求值形态都无关。</summary>
    /// <remarks>
    /// <b>三个否定断言各钉一条错法。</b> ① "persistent-in-memory" 不许出现——它是 TS 侧
    /// 有状态 provider 的措辞，粘到 python 上就是假话；② "TypeScript" 不许出现——那是
    /// flavor 的文案，被写死进通用段就会让 python 部署的描述说谎；③ 正对照是 provider 自己那句
    /// **必须逐字在场**，否则"两句都不出现"这种全空的描述也能绿。
    /// </remarks>
    [Fact]
    public async Task KeepsProviderEvaluationInstructionsIndependentOfLanguageAndProgramFormat()
    {
        var setup = await MountedAsync(
            language: "python",
            programFormat: "repl",
            instructions: "Each call evaluates Python expressions in a fresh environment.");

        var description = setup.Description();

        Assert.Contains(
            "Each call evaluates Python expressions in a fresh environment.",
            description,
            StringComparison.Ordinal);
        Assert.DoesNotContain("persistent-in-memory", description, StringComparison.Ordinal);
        Assert.DoesNotContain("TypeScript", description, StringComparison.Ordinal);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private sealed record Setup(Context Context, ToolRuntime Runtime_, OwnerRuntime Runtime)
    {
        /// <summary><c>run_code</c> 此刻投影出来的描述（上游读 <c>schemas()</c>）。</summary>
        public string Description() =>
            Runtime_.Schemas().Single(schema => schema.Name == RunCode).Description;
    }

    private static async Task<Setup> MountedAsync(
        string language,
        string programFormat,
        string instructions)
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = "ptc",
        }).AwaitAsync();

        var runtime = new OwnerRuntime(ctx, language, programFormat, instructions);
        var runtime_ = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;

        // 有代理的 run_code 要问得到会话（PtcCalls 按它记账）与目录（进度按它算）。
        var session = Session.Create(new SessionId("state-ownership"));
        _ = ctx.Provide(ToolRuntime.AgentSessionServiceName, new FixedSession(session));
        _ = ctx.Provide(ToolRuntime.WorkingDirectoryServiceName, new FixedDirectory("/workspace"));

        return new Setup(ctx, runtime_, runtime);
    }

    private static Task<ToolExecutionResult> RunAsync(Setup setup, string code, object? agent) =>
        setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId($"owner-{Guid.NewGuid():N}"),
            RunCode,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = code,
                ["description"] = "Run the test program",
            },
            Idle,
            Agent: agent));

    /// <summary>作用域键：只带一个身份（上游的 <c>fakeAgent()</c>）。</summary>
    private sealed record AgentKey(string Id);

    /// <summary>把"环境回收"挂到某个上下文上（上游 <c>agent.ctx.effect</c>）。</summary>
    /// <param name="agent">那个主体。</param>
    /// <param name="agentContext">它的上下文；销毁时回收。</param>
    private sealed class AgentScopeSeam(object agent, Context agentContext) : IPtcStateOwnerSeam
    {
        /// <inheritdoc />
        public void Retain(object owner, Func<Task> release)
        {
            // 判据本身也钉这一格：登记时的主体必须就是发起的那个，不能是"某个裸对象"。
            Assert.Same(agent, owner);
            _ = agentContext.Effect(
                () => new Effect.Disposer(() => new ValueTask(release())),
                "PTC retained environment");
        }
    }

    /// <summary>会话接缝：一个真会话，谁问都给这一份。</summary>
    /// <param name="session">那份会话。</param>
    private sealed class FixedSession(Session session) : IAgentSessionSeam
    {
        /// <inheritdoc />
        public Session SessionOf(object agent) => session;
    }

    /// <summary>目录接缝：一个固定目录。</summary>
    /// <param name="directory">那个目录。</param>
    private sealed class FixedDirectory(string directory) : IWorkingDirectorySeam
    {
        /// <inheritdoc />
        public Task<string> EnsureAsync(object agent, AbortSignal signal) => Task.FromResult(directory);
    }

    /// <summary>会记账的运行时：语言、求值形态、求值说明都可配，<c>ReleaseAsync</c> 记下是谁被回收。</summary>
    /// <param name="ctx">插件上下文。</param>
    /// <param name="language">声明的语言。</param>
    /// <param name="programFormat">声明的求值形态。</param>
    /// <param name="instructions">provider 自己的求值说明。</param>
    private sealed class OwnerRuntime(Context ctx, string language, string programFormat, string instructions)
        : PtcRuntime(ctx)
    {
        /// <summary>被回收过的主体，按调用顺序。</summary>
        public List<object> Released { get; } = [];

        /// <summary>最近一次的请求（"带没带 stateOwner"的唯一证据）。</summary>
        public PtcRunRequest? LastRequest { get; private set; }

        /// <inheritdoc />
        public override string Language => language;

        /// <inheritdoc />
        public override string Isolation => "owner-scripted";

        /// <inheritdoc />
        public override string ProgramFormat => programFormat;

        /// <inheritdoc />
        public override string ExecutionInstructions => instructions;

        /// <inheritdoc />
        public override PtcRunSpec Resolve(PtcRunRequest request)
        {
            LastRequest = request;
            return new PtcRunSpec(request, request.Cwd ?? "/workspace", 120_000);
        }

        /// <inheritdoc />
        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec) =>
            Task.FromResult(new PtcRunResult([]));

        /// <inheritdoc />
        public override Task ReleaseAsync(object owner)
        {
            lock (Released)
            {
                Released.Add(owner);
            }

            return Task.CompletedTask;
        }
    }
}
