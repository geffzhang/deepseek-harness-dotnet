namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Scope;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 <c>ptc.spec.ts</c> 的 <c>describe('per-agent presentation')</c> 那 9 条，1:1（§229）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这 9 条是 <c>presentAs</c> 的第一批判据。</b> §203 落它的时候明写"删掉不红"——那时只有
/// 登记语义、没有消费者；§210／§211 的判据全走**部署默认**（<c>mode</c> 配置字段），
/// 一条都没走"某个代理自己声明"这条入口。于是"按作用域换呈现"这件事今天第一次被测。
/// </para>
/// <para>
/// <b>三条断言形状值得写下来。</b> ① <b>宣布面与可调面必须一致</b>：每条判据都把
/// <c>assemble</c> 看到的工具表与 <c>execute</c> 的真实结局一起断言——只判提示词的话，
/// "宣布 <c>run_code</c>、执行却放行 <c>echo</c>"这条旁路仍然全绿（上游第二条第 4 个断言
/// 的注释写的就是这件事）。② <b>全局视图必须不动</b>：作用域声明不改变部署默认。
/// ③ <b>兄弟作用域必须不动</b>：继承只沿父链，不横向。
/// </para>
/// <para>
/// <b>夹具就是上游 <c>setup()</c> ＋ <c>mintAgentScope</c>。</b> 键必须是**同一个实例**
/// （作用域层按引用索引，§203 的教训）；父链用 <see cref="ScopeGraph.Bind"/>（上游
/// <c>bindScopeParent</c>）。
/// </para>
/// </remarks>
public sealed class PerAgentPresentationTests
{
    private const string RunCode = "run_code";

    private static readonly AbortSignal Idle = new AbortController().Signal;

    // ── 9 条 ────────────────────────────────────────────────────────────────

    /// <summary>上游 2064：部署 <c>native</c> 时一个代理自选 <c>ptc</c>，别的都不动。</summary>
    [Fact]
    public async Task GivesOneAgentPtcModeWhileTheDeploymentStaysNative()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native);
        var calls = new List<object?>();
        Echo(setup.Context, "echo", calls);
        var (scope, agent) = MintAgentScope(setup.Context, "agent");

        _ = ScopedRuntime(scope).PresentAs(ToolPresentationMode.Ptc);

        var coded = setup.Prompt.Assemble(new AssembleContext { Scope = agent });
        Assert.Equal([RunCode], ToolNames(coded));
        Assert.Contains("echo", Section(coded, "tools:sdk")!.Text, StringComparison.Ordinal);

        // 宣布面与可调面必须一致：**这个**代理的模式是它自己的，不是部署的。
        var denied = await setup.Runtime_.ExecuteAsync(Call("coded-direct", "echo", "coded", agent));
        var failure = Assert.IsType<ToolExecutionResult.Failure>(denied.Value);
        Assert.Equal(new ToolErrorInfo("ToolNotFoundError", "UNKNOWN_TOOL"), failure.Error.Info);
        Assert.Empty(calls);

        // 部署默认不动：一个什么都没声明的代理（以及它背后那个全局视图）仍是 native 全表。
        var native = setup.Prompt.Assemble();
        Assert.Equal(["echo"], ToolNames(native));
        Assert.Null(Section(native, "tools:sdk"));
    }

    /// <summary>上游 2089：预设的常驻作用域声明一次，沿父链下来；并排的另一个不受影响。</summary>
    [Fact]
    public async Task InheritsAStandingPresetScopesModeDownTheChainAndLeavesSiblingsAlone()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native);
        var calls = new List<object?>();
        Echo(setup.Context, "echo", calls);

        // 预设的常驻作用域声明一次；代理只是**父接**到它（预设的挂载配置里没有逐代理声明）。
        var (standing, standingKey) = MintAgentScope(setup.Context, "preset:ptc-like");
        _ = ScopedRuntime(standing).PresentAs(ToolPresentationMode.Ptc);
        var (joined, joinedKey) = MintAgentScope(setup.Context, "joined-agent");
        _ = ScopeGraph.Bind(joinedKey, standingKey);
        var (_, lonerKey) = MintAgentScope(setup.Context, "loner-agent");

        Assert.NotNull(setup.Runtime_.Get(RunCode, joinedKey));
        var coded = setup.Prompt.Assemble(new AssembleContext { Scope = joinedKey });
        Assert.Equal([RunCode], ToolNames(coded));

        // **走执行器，不只走宣布面。** 这里的部署默认是 native：一个读部署默认的折叠判定会宣布
        // `[run_code]` 却照样执行那次 native 调用——正是预设组合重新打开的旁路。
        Assert.Equal(
            ToolExecutionMode.Exclusive,
            setup.Runtime_.ExecutionMode(Call("preset-coded-schedule", "echo", "joined", joinedKey)));
        var denied = await setup.Runtime_.ExecuteAsync(Call("preset-coded-direct", "echo", "joined", joinedKey));
        var failure = Assert.IsType<ToolExecutionResult.Failure>(denied.Value);
        Assert.Equal(new ToolErrorInfo("ToolNotFoundError", "UNKNOWN_TOOL"), failure.Error.Info);
        Assert.Empty(calls);

        // 没有父接的兄弟仍是 native，全局视图也是。
        Assert.Null(setup.Runtime_.Get(RunCode, lonerKey));
        Assert.Equal(["echo"], ToolNames(setup.Prompt.Assemble(new AssembleContext { Scope = lonerKey })));
        var allowed = await setup.Runtime_.ExecuteAsync(Call("native-sibling-direct", "echo", "loner", lonerKey));
        var success = Assert.IsType<ToolExecutionResult.Success>(allowed.Value);
        Assert.False(success.IsError);
        Assert.Equal("echo:loner", success.Value);
        Assert.Equal(["loner"], calls);
    }

    /// <summary>上游 2143：<c>run_code</c> 不进 native 代理的派发表。</summary>
    [Fact]
    public async Task KeepsRunCodeOutOfANativeAgentsDispatchTable()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native);
        Echo(setup.Context, "echo");
        var (coded, codedKey) = MintAgentScope(setup.Context, "coded");
        var (_, plainKey) = MintAgentScope(setup.Context, "plain");
        _ = ScopedRuntime(coded).PresentAs(ToolPresentationMode.Ptc);

        // 不只是"提示词里看不见"：一个代理呈现的传输，另一个从没呈现过的代理不许派发。
        Assert.NotNull(setup.Runtime_.Get(RunCode, codedKey));
        Assert.Null(setup.Runtime_.Get(RunCode, plainKey));
        Assert.Null(setup.Runtime_.Get(RunCode));
    }

    /// <summary>上游 2160：<c>ptc</c> 部署里，代理可以自选退出。</summary>
    [Fact]
    public async Task LetsAnAgentOptOutOfAPtcModeDeployment()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        Echo(setup.Context, "echo");
        var (scope, agent) = MintAgentScope(setup.Context, "agent");

        _ = ScopedRuntime(scope).PresentAs(ToolPresentationMode.Native);

        var assembly = setup.Prompt.Assemble(new AssembleContext { Scope = agent });
        Assert.Equal(["echo"], ToolNames(assembly));
        // 部署的全局那一段仍然到这个作用域；**渲染成空串**才让退出者的提示词里没有 SDK。
        Assert.Equal(string.Empty, Section(assembly, "tools:sdk")!.Text);
    }

    /// <summary>上游 2173：代理卸载之后恢复部署默认。</summary>
    [Fact]
    public async Task RestoresTheDeploymentDefaultWhenTheAgentUnloads()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native);
        Echo(setup.Context, "echo");
        var (scope, agent) = MintAgentScope(setup.Context, "agent");
        var dispose = ScopedRuntime(scope).PresentAs(ToolPresentationMode.Ptc);

        dispose();

        var assembly = setup.Prompt.Assemble(new AssembleContext { Scope = agent });
        Assert.Equal(["echo"], ToolNames(assembly));
        // **分区必须真的撤掉，而不是"渲染成空串"。** 部署默认是 native，这两段全局本来没有；
        // 作用域那两份还在的话，这条会拿到一个存在但空的分区（上游 `.some(...) === false`）。
        Assert.Null(Section(assembly, "tools:sdk"));
        Assert.Null(Section(assembly, "tools:ptc-only"));
    }

    /// <summary>上游 2184：同一个作用域的第二次声明被拒。</summary>
    [Fact]
    public async Task RefusesASecondDeclarationForTheSameAgent()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native);
        var (scope, _) = MintAgentScope(setup.Context, "agent");
        var runtime = ScopedRuntime(scope);
        _ = runtime.PresentAs(ToolPresentationMode.Ptc);

        // 对"模型看到哪种形式"给出两个答案是矛盾；悄悄留下任一个都会让这次合成不可读。
        var error = Assert.Throws<InvalidOperationException>(
            () => runtime.PresentAs(ToolPresentationMode.Native));
        Assert.Contains("conflicts with \"ptc\" already declared", error.Message, StringComparison.Ordinal);
    }

    /// <summary>上游 2192：没有作用域的声明被拒。</summary>
    [Fact]
    public async Task RefusesAnUnscopedDeclaration()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native);

        var error = Assert.Throws<InvalidOperationException>(
            () => setup.Runtime_.PresentAs(ToolPresentationMode.Ptc, setup.Context));
        Assert.Contains("requires a scoped context", error.Message, StringComparison.Ordinal);
    }

    /// <summary>上游 2198：即便没有代理呈现 <c>ptc</c>，<c>run_code</c> 这个名字也是保留的。</summary>
    [Fact]
    public async Task ReservesRunCodeEvenWhereNoAgentPresentsIt()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native);

        // native 部署下这个名字也得留着：一个稍后挂载的代理预设否则会和占位者撞名。
        var error = Assert.Throws<InvalidOperationException>(() => Echo(setup.Context, RunCode));
        Assert.Contains("is reserved", error.Message, StringComparison.Ordinal);
    }

    /// <summary>上游 2206：缺运行时那条错误是按**代理自己的**模式报的。</summary>
    [Fact]
    public async Task ReportsTheMissingRuntimeAgainstTheAgentsOwnMode()
    {
        var setup = await MountedAsync(ToolPresentationMode.Native, withRuntime: false);
        Echo(setup.Context, "echo");
        var (scope, agent) = MintAgentScope(setup.Context, "agent");
        _ = ScopedRuntime(scope).PresentAs(ToolPresentationMode.Ptc);

        var error = Assert.Throws<InvalidOperationException>(
            () => setup.Prompt.Assemble(new AssembleContext { Scope = agent }));
        Assert.Contains("mode \"ptc\" requires a PTC runtime", error.Message, StringComparison.Ordinal);

        // 正对照：同一个装配、同一个进程，**全局**（native）那边照常出得来。
        Assert.Equal(["echo"], ToolNames(setup.Prompt.Assemble()));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private sealed record Setup(Context Context, PromptService Prompt, ToolRuntime Runtime_, FakeRuntime? PtcRuntime);

    private static async Task<Setup> MountedAsync(ToolPresentationMode mode, bool withRuntime = true)
    {
        var ctx = new Context();
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = mode == ToolPresentationMode.Ptc ? "ptc" : "native",
        }).AwaitAsync();

        FakeRuntime? runtime = null;
        if (withRuntime)
        {
            runtime = new FakeRuntime(ctx);
        }

        return new Setup(ctx, prompt, ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!, runtime);
    }

    private static ToolScope ScopedRuntime(Scope scope) =>
        scope.Ctx.Get<ToolRuntime>(ToolRuntime.ServiceName) is { } runtime
            ? runtime.At(scope.Ctx)
            : throw new InvalidOperationException("the tools service is not reachable from this scope");

    /// <summary>铸一个"键即代理"的作用域（上游 <c>mintAgentScope</c>）。</summary>
    private static (Scope Scope, AgentKey Key) MintAgentScope(Context ctx, string name)
    {
        var key = new AgentKey(name);
        return (Scope.Mint(ctx, key), key);
    }

    private static ToolExecutionInput Call(string callId, string name, string value, object? agent) =>
        new(
            new ToolCallId(callId),
            name,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value },
            Idle,
            Agent: agent);

    private static AssembledSection? Section(PromptAssembly assembly, string name) =>
        assembly.Sections.FirstOrDefault(section => section.Name == name);

    private static string[] ToolNames(PromptAssembly assembly) =>
        [.. assembly.Tools.Select(tool => tool.Name).OrderBy(name => name, StringComparer.Ordinal)];

    /// <summary>上游 <c>registerEcho</c>：带一个必填字符串参数的最小回显工具。</summary>
    private static void Echo(Context ctx, string name, List<object?>? calls = null) => ctx
        .Get<ToolRuntime>(ToolRuntime.ServiceName)!
        .At(ctx)
        .Register(DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = $"Echo tool {name}.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, result) => [new TextBlock((string)result!)]),
            Execute = (arguments, _) =>
            {
                var value = (arguments as IReadOnlyDictionary<string, object?>)!["value"];
                calls?.Add(value);
                return Task.FromResult<object?>($"echo:{value}");
            },
        }));

    /// <summary>上游 <c>FakeRuntime</c>：够用的四格能力，一次都不真跑程序。</summary>
    private sealed class FakeRuntime(Context ctx) : PtcRuntime(ctx)
    {
        public override string Language => "typescript";

        public override string Isolation => "fake";

        public override Dsh.Session.SandboxMode? SandboxMode => null;

        public override PtcRuntimeTimeout? Timeout => null;

        public override string ExecutionInstructions => string.Empty;

        public override string ProgramFormat => FunctionBodyProgramFormat;

        public override PtcRunSpec Resolve(PtcRunRequest request) =>
            new(request, request.Cwd ?? "/workspace", 120_000);

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec) => Task.FromResult(new PtcRunResult([]));
    }

    private sealed record AgentKey(string Id);
}
