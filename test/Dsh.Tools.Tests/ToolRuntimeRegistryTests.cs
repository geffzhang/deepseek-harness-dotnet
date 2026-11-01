namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Scope;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 `scoped.spec.ts` / `execution-mode.spec.ts` / `tools.spec.ts` 里属于
/// **注册表视图**那半边的判据（§203，B3.9a）。
/// </summary>
/// <remarks>
/// <para>
/// <b>夹具就是上游那两条的夹具。</b> `mount()` 只有两步：装 `systemPrompt`、装 `ToolRuntime`——
/// 没有代理循环、没有会话日志、没有审批面。这正是这一片能先切出来的原因（§198 的读法）。
/// 作用域用 <see cref="Scope.Mint"/> 铸，键是一个只带 <c>id</c> 的小对象——上游注释原话：
/// "Mint a scope whose key doubles as a minimal Agent-like object"。
/// </para>
/// <para>
/// <b>本片不覆盖 <c>execute</c> 的管线。</b> 判据里出现的"跑一次"只走
/// 查表 → 调体 → 投影内容这一段；pre/guard/around/post 四段、审批、沙箱、PTC 全在后片（`C304`）。
/// 于是凡上游用"跑一次"来证明**可见性**的（"不可见即与不存在同形"），本片照搬；
/// 凡它用来证明**策略**的，一条都没搬。
/// </para>
/// </remarks>
public sealed class ToolRuntimeRegistryTests
{
    private static readonly AbortSignal Idle = new AbortController().Signal;

    // ── 可见性与遮蔽（上游 describe('scoped tool registration') 4 条） ─────────────

    [Fact]
    public async Task AScopedToolIsFiledInItsOwnLayerAndInvisibleEverywhereElse()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await MintAgentScope(ctx, "a");
        var other = new AgentKey("other");

        runtime.At(ctx).Register(Tool("shared"));
        Scoped(scope).Register(Tool("mine"));

        Assert.Equal(["mine", "shared"], Names(runtime, key));
        Assert.Equal(["shared"], Names(runtime));
        Assert.Equal(["shared"], Names(runtime, other));
    }

    [Fact]
    public async Task ScopedShadowsGlobalOnANameConflictInEitherRegistrationOrder()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await MintAgentScope(ctx, "a");

        // 先作用域再全局
        Scoped(scope).Register(Tool("bash", "restricted-bash"));
        runtime.At(ctx).Register(Tool("bash", "global-bash"));

        Assert.Equal("restricted-bash", await RunAsync(runtime, "bash", key));
        Assert.Equal("global-bash", await RunAsync(runtime, "bash"));
        // 遮蔽不是重复：那一作用域的声明里 `bash` 只有一条。
        Assert.Single(Names(runtime, key), name => name == "bash");
    }

    [Fact]
    public async Task DuplicateNameWithinOneLayerIsRejectedAndTheGlobalMessageNamesAgentCtx()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, _) = await MintAgentScope(ctx, "a");

        runtime.At(ctx).Register(Tool("x"));
        var global = Assert.Throws<InvalidOperationException>(() => runtime.At(ctx).Register(Tool("x")));
        Assert.Contains("agent.ctx", global.Message, StringComparison.Ordinal);

        Scoped(scope).Register(Tool("y"));
        var scoped = Assert.Throws<InvalidOperationException>(() => Scoped(scope).Register(Tool("y")));
        Assert.Contains("already registered in this scope", scoped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisposingTheScopeUnwindsItsRegistrationsAndLeavesNoResidue()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await MintAgentScope(ctx, "a");

        Scoped(scope).Register(Tool("mine"));
        Assert.NotNull(runtime.Get("mine", key));

        await scope.DisposeAsync();

        Assert.Null(runtime.Get("mine", key));
        Assert.Empty(Names(runtime, key));
    }

    // ── 限制（上游 describe('restrict()') 5 条） ──────────────────────────────────

    [Fact]
    public async Task RestrictMasksGlobalToolsAndKeepsScopeLocalOnes()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await MintAgentScope(ctx, "a");

        runtime.At(ctx).Register(Tool("read"));
        runtime.At(ctx).Register(Tool("bash"));
        Scoped(scope).Register(Tool("capture"));
        Scoped(scope).Restrict(new ToolRestriction(Allow: ["read"]));

        Assert.Equal(["capture", "read"], Names(runtime, key));
        Assert.Equal("unknown tool \"bash\"", await RunAsync(runtime, "bash", key));
        Assert.Equal("ran:read", await RunAsync(runtime, "read", key));
        Assert.Equal("ran:capture", await RunAsync(runtime, "capture", key));
        // 别的视图不受影响。
        Assert.Equal(["bash", "read"], Names(runtime));
    }

    [Fact]
    public async Task RestrictAppliesToTheLiveGlobalRegistryBeforeMergingLaterScopeTools()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (denied, deniedKey) = await MintAgentScope(ctx, "denied");
        var (allowed, allowedKey) = await MintAgentScope(ctx, "allowed");

        runtime.At(ctx).Register(Tool("read"));
        runtime.At(ctx).Register(Tool("bash"));
        Scoped(denied).Restrict(new ToolRestriction(Deny: ["bash"]));
        Scoped(allowed).Restrict(new ToolRestriction(Allow: ["read"]));

        // 过滤之后才注册的全局工具照样受过滤——过滤不是快照。
        runtime.At(ctx).Register(Tool("web"));
        Scoped(denied).Register(Tool("denied-local"));
        Scoped(allowed).Register(Tool("allowed-local"));

        Assert.Equal(["denied-local", "read", "web"], Names(runtime, deniedKey));
        Assert.Equal(["allowed-local", "read"], Names(runtime, allowedKey));
        Assert.Equal("ran:web", await RunAsync(runtime, "web", deniedKey));
        Assert.Equal("unknown tool \"web\"", await RunAsync(runtime, "web", allowedKey));
    }

    [Fact]
    public async Task RestrictionsIntersectAndLiftIndependently()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await MintAgentScope(ctx, "a");
        foreach (var name in new[] { "a", "b", "c" })
        {
            runtime.At(ctx).Register(Tool(name));
        }

        var liftAllow = Scoped(scope).Restrict(new ToolRestriction(Allow: ["a", "b"]));
        Scoped(scope).Restrict(new ToolRestriction(Deny: ["b"]));
        Assert.Equal(["a"], Names(runtime, key));

        liftAllow();
        // 白名单撤了，黑名单还在。
        Assert.Equal(["a", "c"], Names(runtime, key));
    }

    [Fact]
    public async Task RestrictCompilesFilterValuesAtRegistration()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await MintAgentScope(ctx, "a");
        runtime.At(ctx).Register(Tool("a"));
        runtime.At(ctx).Register(Tool("b"));

        var deny = new List<string> { "a" };
        Scoped(scope).Restrict(new ToolRestriction(Deny: deny));
        deny.Add("b");

        // 注册那一刻就定下来了：之后改调用方自己的列表不影响注册表。
        Assert.Equal(["b"], Names(runtime, key));
    }

    [Fact]
    public async Task RestrictFailsLoudOnAnUnscopedCallAnEmptyFilterAndNamesItDoesNotInherit()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, _) = await MintAgentScope(ctx, "a");
        runtime.At(ctx).Register(Tool("real"));
        Scoped(scope).Register(Tool("local"));

        var unscoped = Assert.Throws<InvalidOperationException>(
            () => runtime.At(ctx).Restrict(new ToolRestriction(Deny: ["real"])));
        Assert.StartsWith("tools.restrict() requires a scoped context", unscoped.Message, StringComparison.Ordinal);

        var empty = Assert.Throws<InvalidOperationException>(
            () => Scoped(scope).Restrict(new ToolRestriction()));
        Assert.Contains("is a no-op", empty.Message, StringComparison.Ordinal);

        // 自己的注册本来就不受自己的过滤影响 ⇒ 点名它是调用方错误，不是静默无操作。
        var local = Assert.Throws<InvalidOperationException>(
            () => Scoped(scope).Restrict(new ToolRestriction(Allow: ["local"])));
        Assert.Equal(
            "tools.restrict() names unknown global tool \"local\"; known global tools: real",
            local.Message);

        var unknown = Assert.Throws<InvalidOperationException>(
            () => Scoped(scope).Restrict(new ToolRestriction(Allow: ["reall"])));
        Assert.StartsWith("tools.restrict() names unknown global tool \"reall\"", unknown.Message, StringComparison.Ordinal);

        var plural = Assert.Throws<InvalidOperationException>(
            () => Scoped(scope).Restrict(new ToolRestriction(Deny: ["ghost", "wraith"])));
        Assert.StartsWith(
            "tools.restrict() names unknown global tools \"ghost\", \"wraith\"",
            plural.Message,
            StringComparison.Ordinal);

        var fresh = await MountedAsync();
        var (emptyScope, _) = await MintAgentScope(fresh, "empty");
        var none = Assert.Throws<InvalidOperationException>(
            () => Scoped(emptyScope).Restrict(new ToolRestriction(Deny: ["ghost"])));
        Assert.EndsWith("known global tools: (none)", none.Message, StringComparison.Ordinal);
    }

    // ── 继承层上的限制（上游 describe('restrict() over an inherited scope layer') 3 条） ──

    [Fact]
    public async Task RestrictFiltersToolsTheChildInheritsFromAnAncestorScope()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (parent, parentKey) = await MintAgentScope(ctx, "parent");
        Scoped(parent).Register(Tool("bash"));
        Scoped(parent).Register(Tool("read"));
        var (child, childKey) = await MintChild(ctx, parentKey, "child");

        Assert.Equal(["bash", "read"], Names(runtime, childKey));
        Scoped(child).Restrict(new ToolRestriction(Deny: ["bash"]));

        Assert.Equal(["read"], Names(runtime, childKey));
        Assert.Equal("unknown tool \"bash\"", await RunAsync(runtime, "bash", childKey));
        // 祖先的完整表面不受影响：子代理的过滤是它自己的。
        Assert.Equal(["bash", "read"], Names(runtime, parentKey));
    }

    [Fact]
    public async Task KeepsTheChildsOwnRegistrationsOutsideItsOwnFilter()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (parent, parentKey) = await MintAgentScope(ctx, "parent");
        Scoped(parent).Register(Tool("bash"));
        Scoped(parent).Register(Tool("read"));
        var (child, childKey) = await MintChild(ctx, parentKey, "child");
        Scoped(child).Register(Tool("report"));

        Scoped(child).Restrict(new ToolRestriction(Allow: ["read"]));

        Assert.Equal(["read", "report"], Names(runtime, childKey));
        Assert.Equal("ran:report", await RunAsync(runtime, "report", childKey));
    }

    [Fact]
    public async Task AnAncestorsRestrictionReachesEveryScopeNestedInsideIt()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("web"));
        var (parent, parentKey) = await MintAgentScope(ctx, "parent");
        Scoped(parent).Register(Tool("bash"));
        var (_, childKey) = await MintChild(ctx, parentKey, "child");

        Scoped(parent).Restrict(new ToolRestriction(Deny: ["web"]));

        Assert.Equal(["bash"], Names(runtime, childKey));
        Assert.Equal(["bash"], Names(runtime, parentKey));
    }

    // ── 查找（上游 describe('ToolRuntime.get') 2 条） ──────────────────────────────

    [Fact]
    public async Task GetReturnsTheRegisteredDefinition()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("echo"));

        var tool = runtime.Get("echo");

        Assert.NotNull(tool);
        Assert.Equal("echo", tool.Name);
    }

    [Fact]
    public async Task GetReturnsNullForUnknownToolNames()
    {
        var ctx = await MountedAsync();
        Assert.Null(Runtime(ctx).Get("nope"));
    }

    // ── 调度模式（上游 execution-mode.spec.ts 10 条里的 6 条） ────────────────────────

    [Fact]
    public async Task ReturnsParallelOnlyForAnExplicitTrueClassifier()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("yes", isConcurrencySafe: _ => true));
        runtime.At(ctx).Register(Tool("no", isConcurrencySafe: _ => false));

        Assert.Equal(ToolExecutionMode.Parallel, runtime.ExecutionMode(Call("yes")));
        Assert.Equal(ToolExecutionMode.Exclusive, runtime.ExecutionMode(Call("no")));
    }

    [Fact]
    public async Task ReturnsExclusiveWhenTheClassifierSaysFalseForTheseArguments()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        // 上游那条判据的正反两问：同一个工具，参数不同结论不同。只有"分类器真的读到了
        // 这一次的参数"才可能这样；只判 `false` 那一问的话，一个恒返回 `Exclusive` 的
        // 实现也是绿的。
        runtime.At(ctx).Register(Tool("rw", isConcurrencySafe: args =>
            args is IReadOnlyDictionary<string, object?> map
            && map.TryGetValue("mode", out var mode)
            && (mode as string) == "read"));

        Assert.Equal(ToolExecutionMode.Parallel, runtime.ExecutionMode(Call("rw", "read")));
        Assert.Equal(ToolExecutionMode.Exclusive, runtime.ExecutionMode(Call("rw", "write")));
    }

    [Fact]
    public async Task DefaultsToExclusiveForAToolWithNoClassifier()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("plain"));

        Assert.Equal(ToolExecutionMode.Exclusive, runtime.ExecutionMode(Call("plain")));
    }

    [Fact]
    public async Task ReturnsExclusiveForAnUnknownTool()
    {
        var ctx = await MountedAsync();
        Assert.Equal(ToolExecutionMode.Exclusive, Runtime(ctx).ExecutionMode(Call("ghost")));
    }

    [Fact]
    public async Task TreatsAThrowingClassifierAsExclusive()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("boom", isConcurrencySafe: _ => throw new InvalidOperationException("classifier failed")));

        Assert.Equal(ToolExecutionMode.Exclusive, runtime.ExecutionMode(Call("boom")));
    }

    [Fact]
    public async Task TheClassifierReadsTheParsedArgumentsNotTheRawCall()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        object? seen = "unset";
        runtime.At(ctx).Register(Tool("probe", isConcurrencySafe: args =>
        {
            seen = args;
            return true;
        }));

        var args = new Dictionary<string, object?>(StringComparer.Ordinal) { ["text"] = "hi" };
        Assert.Equal(
            ToolExecutionMode.Parallel,
            runtime.ExecutionMode(new ToolExecutionInput(new ToolCallId("c1"), "probe", args, Idle)));
        Assert.Same(args, seen);
    }

    // ── 注册校验（上游 2 条） ──────────────────────────────────────────────────

    [Fact]
    public async Task RegisterRejectsTheReservedTransportName()
    {
        var ctx = await MountedAsync();
        var error = Assert.Throws<InvalidOperationException>(
            () => Runtime(ctx).At(ctx).Register(Tool("run_code")));

        Assert.Equal(
            "tool name \"run_code\" is reserved for the PTC mode presentation transport "
            + "and cannot be registered or shadowed",
            error.Message);
    }

    [Fact]
    public async Task RegisterRejectsANonPositiveTimeout()
    {
        var ctx = await MountedAsync();
        // 用 `with` 把预算改坏，而不是让 `defineTool` 收一个 0：那一层有自己的守卫和
        // 自己的文案（`defineTool(slow): timeoutMs must be …`），走它等于判的是另一层。
        var error = Assert.Throws<InvalidOperationException>(
            () => Runtime(ctx).At(ctx).Register(Tool("slow") with { TimeoutMs = 0 }));

        Assert.Equal("tool \"slow\" timeoutMs must be a positive finite number", error.Message);
    }

    // ── 声明投影与提示词接线（上游 3 条 ＋ 1 条自有） ──────────────────────────────────────────────────

    [Fact]
    public async Task SchemasFeedTheSystemPromptAssembly()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("echo"));

        var schema = Assert.Single(runtime.Schemas());
        Assert.Equal("echo", schema.Name);
        Assert.Equal("tool echo", schema.Description);

        // 装配是**同步**的（`C246`：上游的 async 只为把配置失败放上声明的异步错误路径）。
        var assembly = PromptServiceOf(ctx).Assemble(new AssembleContext());
        Assert.Equal(["echo"], assembly.Tools.Select(tool => tool.Name));
    }

    [Fact]
    public async Task DeferredLoadingSurvivesTheProjection()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("deferred", deferLoading: true));

        Assert.True(Assert.Single(runtime.Schemas()).DeferLoading);
        var assembly = PromptServiceOf(ctx).Assemble(new AssembleContext());
        Assert.True(Assert.Single(assembly.Tools).DeferLoading);
    }

    [Fact]
    public async Task AScopedProjectionOnlySeesThatScopesSurface()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await MintAgentScope(ctx, "a");
        runtime.At(ctx).Register(Tool("global"));
        Scoped(scope).Register(Tool("local"));

        Assert.Equal(["global"], Names(runtime));
        Assert.Equal(["global", "local"], Names(runtime, key));
    }

    [Fact]
    public async Task SchemasDetachTheParametersTheyHandOut()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        // 裸注册（不经 `defineTool`）是上游的一等路径：`it('requires every raw
        // registration to declare its canonical output')` 就在判它。而 `defineTool` 自己会
        // 快照参数（`C305`），所以只有这条路能让"投影时要不要再拷一次"变成可观测的。
        var nested = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" };
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = nested,
        };

        runtime.At(ctx).Register(
            Tool("raw") with { Schema = new ToolSchema("raw", "tool raw", parameters) });

        var projection = Assert.Single(runtime.Schemas());
        nested["type"] = "number";

        // 交出去的那份是**投影当时**的快照。
        Assert.Equal("string", Child(projection.Parameters)["type"]);
        // 正对照：注册表里那份**确实**跟着变了（不然上面那句是因为改错了地方才绿的）。
        Assert.Equal(
            "number",
            Child(runtime.Get("raw")!.Schema.Parameters)["type"]);
    }

    // ── 执行的第一步（上游 2 条） ──────────────────────────────────────────────

    [Fact]
    public async Task AnUnknownToolIsARoutableFailureNotAnException()
    {
        var ctx = await MountedAsync();
        var result = await Runtime(ctx).ExecuteAsync(Call("nope"));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.True(failure.IsError);
        Assert.Equal("unknown tool \"nope\"", failure.Error.Message);
        Assert.Equal(
            new ToolErrorInfo("ToolNotFoundError", "UNKNOWN_TOOL"),
            failure.Error.Info);
        Assert.Equal(
            "Error: unknown tool \"nope\"",
            Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
    }

    [Fact]
    public async Task AThrowingBodyBecomesAFailedResultAndAVisibleToolRuns()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("boom", throwMessage: "exploded"));
        runtime.At(ctx).Register(Tool("echo"));

        var thrown = Assert.IsType<ToolExecutionResult.Failure>(
            (await runtime.ExecuteAsync(Call("boom"))).Value);
        Assert.Equal("Error: exploded", Assert.IsType<TextBlock>(Assert.Single(thrown.Content)).Text);

        var ok = Assert.IsType<ToolExecutionResult.Success>(
            (await runtime.ExecuteAsync(Call("echo"))).Value);
        Assert.Equal("ran:echo", Assert.IsType<TextBlock>(Assert.Single(ok.Content)).Text);
    }

    // ── 配置（上游 resolveMaxParallelSubCalls 的守卫） ───────────────────────────

    [Fact]
    public async Task ADeploymentConfigWithANonPositiveSubCallCapIsRejectedAtConstruction()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());

        var error = Assert.Throws<InvalidOperationException>(
            () => new ToolRuntime(ctx, new ToolRuntimeConfig(MaxParallelSubCalls: 0)));

        Assert.Equal("maxParallelSubCalls must be a positive integer", error.Message);
    }

    [Fact]
    public async Task ADeploymentDefaultOfPtcCollapsesModelDirectCallsButNotNestedOnes()
    {
        // 上游 `mount({ mode: 'ptc' })`：配置是**装载时**给的，不是装载后再补的。
        // 于是这里要一个干净的 ctx——同一 ctx 上第二个 ToolRuntime 会被
        // `provide` 拒（"service tools has been registered"），那不是被测的事。
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: ToolPresentationMode.Ptc));
        runtime.At(ctx).Register(Tool("echo"));

        // 模型直呼：被折叠 ⇒ 与不存在同形。
        Assert.Null(runtime.ResolveExecution("echo", scope: null, nested: false));
        // 传输工具发起的子派发：照常解析。
        Assert.NotNull(runtime.ResolveExecution("echo", scope: null, nested: true));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>上游 <c>setup()</c>：装提示词服务 ＋ 注册表。</summary>
    private static async Task<Context> MountedAsync()
    {
        var ctx = new Context();
        // 本仓的 SystemPrompt 没有 Plugin 入口：构造器就是装载点。
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        return ctx;
    }

    private static ToolRuntime Runtime(Context ctx) =>
        ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
        ?? throw new InvalidOperationException("the tools service is not mounted");

    private static ToolScope Scoped(Scope scope) =>
        scope.Ctx.Get<ToolRuntime>(ToolRuntime.ServiceName) is { } runtime
            ? runtime.At(scope.Ctx)
            : throw new InvalidOperationException("the tools service is not reachable from this scope");

    private static PromptService PromptServiceOf(Context ctx) =>
        ctx.Get<PromptService>(PromptService.ServiceName)
        ?? throw new InvalidOperationException("the systemPrompt service is not mounted");

    /// <summary>上游 <c>mintAgentScope(ctx, name)</c>：铸一个键即代理的作用域。</summary>
    /// <remarks>
    /// <b>键必须是**同一个实例**。</b> 作用域层按引用索引（<see cref="ReferenceEqualityComparer"/>），
    /// 铸两个只带同样 <c>id</c> 的对象会让"读自己那一层"永远读不到——上游
    /// <c>{ id: name as SessionId }</c> 每处只造一次，本仓照办。
    /// </remarks>
    private static Task<(Scope Scope, AgentKey Key)> MintAgentScope(Context ctx, string name)
    {
        var key = new AgentKey(name);
        return Task.FromResult((Scope.Mint(ctx, key), key));
    }

    /// <summary>上游 <c>mintChild(ctx, parentKey, name)</c>：铸一个挂在祖先下面的子作用域。</summary>
    private static Task<(Scope Scope, AgentKey Key)> MintChild(Context ctx, AgentKey parent, string name)
    {
        var key = new AgentKey(name);
        ScopeGraph.Bind(key, parent);
        return Task.FromResult((Scope.Mint(ctx, key), key));
    }

    private static string[] Names(ToolRuntime runtime, object? scope = null) =>
        [.. runtime.Schemas(scope).Select(schema => schema.Name).OrderBy(name => name, StringComparer.Ordinal)];

    private static ToolExecutionInput Call(string name) =>
        new(new ToolCallId("c1"), name, new Dictionary<string, object?>(StringComparer.Ordinal), Idle);

    /// <summary>带一个 <c>mode</c> 参数的调用（上游 <c>exec(name, { mode })</c>）。</summary>
    private static ToolExecutionInput Call(string name, string mode) =>
        new(
            new ToolCallId("c1"),
            name,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = mode },
            Idle);

    /// <summary>跑一次并读第一条文本内容（上游 <c>run()</c>）。</summary>
    private static async Task<string> RunAsync(ToolRuntime runtime, string name, object? agent = null)
    {
        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"), name, new Dictionary<string, object?>(StringComparer.Ordinal), Idle, Agent: agent));
        return result.Value switch
        {
            ToolExecutionResult.Success success => Assert.IsType<TextBlock>(Assert.Single(success.Content)).Text,
            ToolExecutionResult.Failure failure => Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text
                .Replace("Error: ", string.Empty, StringComparison.Ordinal),
            _ => throw new InvalidOperationException("unreachable"),
        };
    }

    /// <summary>读嵌套一层的参数子表（`parameters.properties`）。</summary>
    private static IReadOnlyDictionary<string, object?> Child(IReadOnlyDictionary<string, object?> parameters) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(parameters["properties"]);

    /// <summary>上游 <c>tool(name, reply)</c>：一个回显字符串的最小定义。</summary>
    private static ToolDefinition Tool(
        string name,
        string? reply = null,
        bool isConcurrencySafeRequired = false,
        Func<object?, bool>? isConcurrencySafe = null,
        int? timeoutMs = null,
        bool deferLoading = false,
        string? throwMessage = null)
    {
        _ = isConcurrencySafeRequired;
        return DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = $"tool {name}",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            DeferLoading = deferLoading,
            TimeoutMs = timeoutMs,
            IsConcurrencySafe = isConcurrencySafe,
            Execute = (_, _) => throwMessage is null
                ? Task.FromResult<object?>(reply ?? $"ran:{name}")
                : throw new InvalidOperationException(throwMessage),
        });
    }

    /// <summary>上游 <c>{ id: name as SessionId } as Agent</c>：作用域键，只带一个身份。</summary>
    private sealed record AgentKey(string Id);
}
