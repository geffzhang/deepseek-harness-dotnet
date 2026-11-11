namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// `run_code` 派发桥的**前六步**（§215，B3.9h 第二片）：升级参数 → 预算 → 常驻策略 → 升级审批
/// → 工作目录 → 取消检查。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这一片能先落地。</b> 上游 <c>execute</c> 里这六步全在"程序真的启动"之前，而它们
/// 各自的失败面都是**可观测的**：抛什么错、读没读服务、审批通道收到什么。所以不写调度也能把
/// 这一段的判据全部钉住——这也是 §212 把 h 拆成"桥本体 ＋ 调度 ＋ 运行控制"的原因。
/// </para>
/// <para>
/// <b>两条 1:1 抄上游（`ptc.spec.ts`）：</b>
/// <c>requires a policy owner before dispatching a confined runtime</c>（2230 行）与
/// <c>refuses an agent-owned program before dispatch when its directory owner is missing</c>
/// （1619 行）。两条都断言 `isError` ＋ **整句**错误文案 ＋ `lastRequest` 未被写——最后这一格
/// 是"没派发"的唯一证据。
/// </para>
/// <para>
/// <b>一处与上游不同、必须写明。</b> 上游那两条之后程序真的跑起来；本仓的派发桥还没移植，
/// 所以"前六步全过"的路径终止于一条 <see cref="NotSupportedException"/>。判据因此把
/// "走到边界"当成正面证据（`StillStopsAtTheDispatchBoundary`），而不是把它当成功。
/// </para>
/// </remarks>
public sealed class RunCodeBridgeTests
{
    private const string RunCode = ToolRuntime.RunCodeName;

    /// <summary>上游 2230：受限运行时**没有策略主人**时，派发之前就失败（整句文案）。</summary>
    [Fact]
    public async Task RefusesAConfinedRuntimeWithoutAPolicyOwnerBeforeDispatch()
    {
        var setup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);

        var result = await RunAsync(setup, Args(("code", "return 1"), ("description", "Read only")));

        Assert.True(result.Value is ToolExecutionResult.Failure);
        Assert.Equal(
            "Error: dsh-tools: confined PTC runtime requires sandboxPolicy",
            TextOf(result));
        Assert.Null(setup.PtcRuntime.LastRequest);
    }

    /// <summary>上游 2243：无代理的程序解析**部署策略**，并把那一份交给运行时。</summary>
    /// <remarks>
    /// 上游那一格断言的是"程序拿到的 <c>sandboxPolicy</c> 等于 <c>ctx.sandboxPolicy.resolve()</c>"。
    /// §216 接上派发桥之后，这条判据落到**同一个观察面**上了：读 <c>lastRequest.SandboxPolicy</c>。
    /// 接缝收到 <c>null</c> 仍然是正对照（用"有代理就返回另一种模式"的假策略分岔）。
    /// </remarks>
    [Fact]
    public async Task ResolvesThePolicyForAnAgentlessProgram()
    {
        var setup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        var policy = new RecordingPolicy(SandboxMode.ReadOnly);
        _ = setup.Context.Provide(ToolRuntime.SandboxPolicyServiceName, policy);

        var result = await RunAsync(setup, Args(("code", "return 1"), ("description", "Agentless")));

        // 策略被读了、读到的是"无代理"那一支。
        Assert.Single(policy.Agents);
        Assert.Null(policy.Agents[0]);

        // 读到的那一份**真的交给了运行时**（这就是上游那条判据的观察面）。
        var sent = Assert.IsType<SandboxExecutionPolicy>(setup.PtcRuntime.LastRequest!.SandboxPolicy);
        Assert.Equal(SandboxMode.ReadOnly, sent.Mode);
        Assert.Equal("/work", sent.WorkspaceRoot);
        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
    }

    /// <summary>上游 1619：有代理而没有目录主人时，派发之前就失败（整句文案）。</summary>
    [Fact]
    public async Task RefusesAnAgentOwnedProgramWithoutADirectoryOwner()
    {
        var setup = await MountedAsync();
        var key = new AgentKey("ownerless");

        var result = await RunAsync(
            setup,
            Args(("code", "return await tools.echo({ value: \"blocked\" })"), ("description", "Needs a cwd")),
            agent: key);

        Assert.Equal(
            "Error: dsh-tools: run_code with an Agent requires workingDirectory",
            TextOf(result));
        Assert.Null(setup.PtcRuntime.LastRequest);
        Assert.Empty(setup.EchoCalls);
    }

    /// <summary>
    /// 自有一条：**升级参数的配对检查先于预算两条**（上游 <c>run()</c> 的第一句）。
    /// </summary>
    /// <remarks>
    /// B3.9g 那一版把预算两条写在了最前面，于是"同时写坏升级参数与预算"报的是预算那条。
    /// 这里用三条判据把顺序钉住：① 两者都坏 ⇒ 报升级；② 只有预算坏 ⇒ 报预算；
    /// ③ 只有升级坏 ⇒ 报升级。少了 ②③，"永远报升级"也会绿。
    /// </remarks>
    [Fact]
    public async Task RejectsEscalationArgumentsBeforeTheBudget()
    {
        // 运行时**没有**预算选项：`timeoutMs` 本身就是"不受支持"。
        var setup = await MountedAsync(
            runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);

        var both = await RunAsync(
            setup,
            Args(("code", "return 1"), ("description", "Two mistakes"), ("timeoutMs", 5), ("sandbox_permissions", "workspace-write")));

        Assert.Equal(
            "Error: invalid escalation: sandbox_permissions requires a justification",
            TextOf(both));

        var budgetOnly = await RunAsync(
            setup,
            Args(("code", "return 1"), ("description", "Budget only"), ("timeoutMs", 5)));

        Assert.Equal(
            "Error: timeoutMs is not available for this PTC runtime",
            TextOf(budgetOnly));

        var escalationOnly = await RunAsync(
            setup,
            Args(("code", "return 1"), ("description", "Escalation only"), ("justification", "needs it")));

        Assert.Equal(
            "Error: invalid escalation: justification is only valid together with sandbox_permissions",
            TextOf(escalationOnly));
    }

    /// <summary>运行时没声明沙箱模式 ⇒ 升级请求是"这个运行时不支持"，不是"你写错了"。</summary>
    /// <remarks>
    /// 这是两条错误文案的**分岔**：<c>validateEscalationArgs</c> 管配对，这一句管能力。
    /// 把它们合并成一句，模型就无法区分"补一个理由"和"别试了"。
    /// </remarks>
    [Fact]
    public async Task RejectsAnEscalationOnARuntimeWithoutAStandingPolicy()
    {
        var setup = await MountedAsync();

        var result = await RunAsync(
            setup,
            Args(
                ("code", "return 1"),
                ("description", "Wants more"),
                ("sandbox_permissions", "workspace-write"),
                ("justification", "need to write build output")));

        Assert.Equal(
            "Error: sandbox_permissions is not available for this PTC runtime",
            TextOf(result));
        Assert.Null(setup.PtcRuntime.LastRequest);
    }

    /// <summary>
    /// 批准之后**换的是模式、不是整份策略**：审批通道收到这次调用的身份，根与会话照带。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上游那句是 <c>policy = { ...standingPolicy, mode: approvedMode }</c>。§215 落这一条时
    /// **判不了"根还在"**（换过模式的那份策略没有消费者），只能记账；§216 接上桥之后
    /// 那份策略到了 <c>runCode.lastRequest.SandboxPolicy</c> 上，钉子在这里拔掉：
    /// <c>with { Mode = approvedMode }</c> 改成 <c>new SandboxExecutionPolicy(approvedMode, "/wrong")</c>
    /// 现在会红。
    /// </para>
    /// <para>
    /// 同一处还钉住 §215 缺口表里的另外两格：工作目录的**值**（<c>lastRequest.Cwd</c>）与
    /// "升级之后不复用旧环境的内存状态"（<c>stateOwner</c> 缺席）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task KeepsTheStandingPolicyRootWhenTheEscalationIsApproved()
    {
        var setup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        var policy = new RecordingPolicy(SandboxMode.ReadOnly, root: "/work/standing");
        _ = setup.Context.Provide(ToolRuntime.SandboxPolicyServiceName, policy);
        var approval = new RecordingApproval(ApprovalOutcome.AllowedOnce);
        _ = setup.Context.Provide(ToolRuntime.ApprovalServiceName, approval);
        var directories = new RecordingDirectory("/work/standing");
        _ = setup.Context.Provide(ToolRuntime.WorkingDirectoryServiceName, directories);

        var key = new AgentKey("escalating");
        var result = await RunAsync(
            setup,
            Args(
                ("code", "return 1"),
                ("description", "Approved escalation"),
                ("sandbox_permissions", "danger-full-access"),
                ("justification", "need the network")),
            agent: key,
            callId: "call-escalate");

        // 审批通道收到的是这次调用的身份（工具名、调用 id、代理、取消信号）。
        var ask = Assert.IsType<SeenApproval>(approval.Seen);
        Assert.Equal(RunCode, ask.ToolName);
        Assert.Equal("call-escalate", ask.CallId?.Value);
        Assert.Same(key, ask.Agent);
        Assert.NotNull(ask.Signal);
        // 理由里带着**目标模式**（审计侧要能读出"授权的是哪一次"）。
        Assert.Contains("danger-full-access", ask.Reason, StringComparison.Ordinal);

        // 策略是**按这个代理**读的（不是无代理那一支）。读两次是上游的字面行为：
        // 一次在 `calls.run` 的准入委托里（`() => resolveSandboxPolicy(exec).mode`），
        // 一次在 `run` 体里的 `standingPolicy = resolveSandboxPolicy(exec)`（§217）。
        // 两次都必须是同一个代理——把第 ③ 步的 `owner` 换成 `execution.Agent` 的别处，
        // 或者把准入委托写成无参那一支，这里会红。
        Assert.Equal(2, policy.Agents.Count);
        Assert.All(policy.Agents, seen => Assert.Same(key, seen));

        // 目录也是问这个代理要的，并且信号是同一个。
        Assert.Same(key, directories.Agent);
        Assert.Same(ask.Signal, directories.Signal);

        // 换的是模式，根还在；目录的**值**到了运行时手里。
        var request = setup.PtcRuntime.LastRequest!;
        var sent = Assert.IsType<SandboxExecutionPolicy>(request.SandboxPolicy);
        Assert.Equal(SandboxMode.DangerFullAccess, sent.Mode);
        Assert.Equal("/work/standing", sent.WorkspaceRoot);
        Assert.Equal("/work/standing", request.Cwd);

        // 升级让模式变了 ⇒ 不复用旧环境的内存状态（上游 `stateOwner` 缺席那一支）。
        Assert.Null(request.StateOwner);
        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
    }

    // ── §380 / `C321`：换模式但保住会话身份 ─────────────────────────────────
    // 旧 decision 写「『换模式但保住根』这一格今天判不了（策略还没交给
    // PtcRunRequest）」；§216 之后策略确实进了 request，但既有判据的
    // RecordingPolicy 恒返回不带 SessionId 的策略 ⇒ 第三格是结构恒真。
    // 下面四条把「根与会话身份」钉成 PtcRunRequest 真入口的可观察后果。

    /// <summary>升档后交给运行时的记录，逐位等于「常驻策略只换一个 Mode」。</summary>
    /// <remarks>
    /// <b>断言落在整份记录上，不是只判一个字段。</b> 生产若把
    /// <c>standingPolicy with { Mode = approvedMode }</c> 改成重新构造一份只带
    /// <c>Mode</c>／<c>WorkspaceRoot</c> 的记录，<c>SessionId</c> 会静默丢掉，
    /// 而既有 <c>KeepsTheStandingPolicyRootWhenTheEscalationIsApproved</c> 用的是
    /// 不带身份的策略替身，照样全绿 ⇒ 这一格必须用带身份的替身才判得住。
    /// </remarks>
    [Fact]
    public async Task AnApprovedEscalationKeepsTheWholeStandingPolicyExceptTheMode()
    {
        var identity = new SessionId("policy-owner");
        var setup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        var policy = new RecordingPolicy(SandboxMode.ReadOnly, "/work/standing", identity);
        _ = setup.Context.Provide(ToolRuntime.SandboxPolicyServiceName, policy);
        _ = setup.Context.Provide(ToolRuntime.ApprovalServiceName,
            new RecordingApproval(ApprovalOutcome.AllowedOnce));
        _ = setup.Context.Provide(ToolRuntime.WorkingDirectoryServiceName,
            new RecordingDirectory("/work/standing"));

        var key = new AgentKey("escalating");
        var result = await RunAsync(
            setup,
            Args(
                ("code", "return 1"),
                ("description", "Approved escalation"),
                ("sandbox_permissions", "danger-full-access"),
                ("justification", "need the network")),
            agent: key,
            callId: "call-identity");

        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
        var request = setup.PtcRuntime.LastRequest!;
        var sent = Assert.IsType<SandboxExecutionPolicy>(request.SandboxPolicy);
        Assert.Equal(SandboxMode.DangerFullAccess, sent.Mode);
        Assert.Equal("/work/standing", sent.WorkspaceRoot);
        Assert.Equal(identity, sent.SessionId);
        Assert.Equal(
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, "/work/standing", identity)
                with { Mode = SandboxMode.DangerFullAccess },
            sent);

        // 正对照：策略确实按这个代理读了两次（准入委托 + 常驻策略），不是没读到所以形状碰巧对。
        Assert.Equal(2, policy.Agents.Count);
        Assert.All(policy.Agents, seen => Assert.Same(key, seen));
    }

    /// <summary>升档与不升档两档各自跑完：身份与根逐位相同，只有模式不同。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点。</b> 两档各造一份独立 setup、都带同一个代理，
    /// 唯一差别是有没有升级参数；只判升档那一档会把「平时也照带身份」漏掉。
    /// </remarks>
    [Fact]
    public async Task TheSessionIdentityIsUnchangedAcrossEscalatedAndPlainRuns()
    {
        var identity = new SessionId("policy-owner");
        var key = new AgentKey("identity");

        var plainSetup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        _ = plainSetup.Context.Provide(ToolRuntime.SandboxPolicyServiceName,
            new RecordingPolicy(SandboxMode.ReadOnly, "/work/standing", identity));
        _ = plainSetup.Context.Provide(ToolRuntime.WorkingDirectoryServiceName,
            new RecordingDirectory("/work/standing"));
        var plainResult = await RunAsync(
            plainSetup,
            Args(("code", "return 1"), ("description", "Plain")),
            agent: key);
        Assert.False(plainResult.Value is ToolExecutionResult.Failure, TextOf(plainResult));
        var plain = Assert.IsType<SandboxExecutionPolicy>(
            plainSetup.PtcRuntime.LastRequest!.SandboxPolicy);

        var escalatedSetup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        _ = escalatedSetup.Context.Provide(ToolRuntime.SandboxPolicyServiceName,
            new RecordingPolicy(SandboxMode.ReadOnly, "/work/standing", identity));
        _ = escalatedSetup.Context.Provide(ToolRuntime.ApprovalServiceName,
            new RecordingApproval(ApprovalOutcome.AllowedOnce));
        _ = escalatedSetup.Context.Provide(ToolRuntime.WorkingDirectoryServiceName,
            new RecordingDirectory("/work/standing"));
        var escalatedResult = await RunAsync(
            escalatedSetup,
            Args(
                ("code", "return 1"),
                ("description", "Escalated"),
                ("sandbox_permissions", "danger-full-access"),
                ("justification", "need the network")),
            agent: key);
        Assert.False(escalatedResult.Value is ToolExecutionResult.Failure, TextOf(escalatedResult));
        var escalated = Assert.IsType<SandboxExecutionPolicy>(
            escalatedSetup.PtcRuntime.LastRequest!.SandboxPolicy);

        Assert.Equal(identity, plain.SessionId);
        Assert.Equal(identity, escalated.SessionId);
        Assert.Equal(plain.SessionId, escalated.SessionId);
        Assert.Equal(plain.WorkspaceRoot, escalated.WorkspaceRoot);
        Assert.Equal(SandboxMode.ReadOnly, plain.Mode);
        Assert.Equal(SandboxMode.DangerFullAccess, escalated.Mode);
        Assert.NotEqual(plain.Mode, escalated.Mode);
        Assert.Equal(plain with { Mode = SandboxMode.DangerFullAccess }, escalated);
    }

    /// <summary>策略不给身份时，桥不许从代理键里「猜」一个出来。</summary>
    /// <remarks>
    /// <b>这是 <c>C321</c> 接缝形状的正对照：</b> 工具层拿到的
    /// <c>ToolExecution.Agent</c> 是不可解释的作用域键，「键 → 会话」这一步属于策略实现；
    /// 桥只负责把策略给的那一份原样传下去。
    /// </remarks>
    [Fact]
    public async Task TheBridgeDoesNotInventASessionIdentityWhenThePolicyOmitsIt()
    {
        var setup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        var policy = new RecordingPolicy(SandboxMode.ReadOnly, "/work/standing");
        _ = setup.Context.Provide(ToolRuntime.SandboxPolicyServiceName, policy);
        _ = setup.Context.Provide(ToolRuntime.WorkingDirectoryServiceName,
            new RecordingDirectory("/work/standing"));

        var key = new AgentKey("opaque");
        var result = await RunAsync(
            setup,
            Args(("code", "return 1"), ("description", "No identity")),
            agent: key);

        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
        var sent = Assert.IsType<SandboxExecutionPolicy>(
            setup.PtcRuntime.LastRequest!.SandboxPolicy);
        Assert.Null(sent.SessionId);
        Assert.Equal("/work/standing", sent.WorkspaceRoot);

        // 正对照：策略确实被按这个代理读了两次（准入委托 + 常驻策略，上游的字面行为），
        // 排除「没读策略所以身份是 null」的假绿。
        Assert.Equal(2, policy.Agents.Count);
        Assert.All(policy.Agents, seen => Assert.Same(key, seen));
    }

    /// <summary>无代理那一支：策略自己选了身份，桥也不许把它删掉。</summary>
    /// <remarks>
    /// 与 <c>TheBridgeDoesNotInventASessionIdentityWhenThePolicyOmitsIt</c> 是
    /// 「策略给 / 不给」两档，各自跑完；只判其中一档会把「按代理分支清身份」漏掉。
    /// </remarks>
    [Fact]
    public async Task AnAgentlessProgramKeepsTheSessionIdentityThePolicyChose()
    {
        var identity = new SessionId("deployment-owner");
        var setup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        var policy = new RecordingPolicy(SandboxMode.ReadOnly, "/work", identity);
        _ = setup.Context.Provide(ToolRuntime.SandboxPolicyServiceName, policy);

        var result = await RunAsync(
            setup,
            Args(("code", "return 1"), ("description", "Agentless with identity")));

        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
        var request = setup.PtcRuntime.LastRequest!;
        var sent = Assert.IsType<SandboxExecutionPolicy>(request.SandboxPolicy);
        Assert.Equal(identity, sent.SessionId);
        Assert.Equal(SandboxMode.ReadOnly, sent.Mode);
        Assert.Equal("/work", sent.WorkspaceRoot);
        Assert.Null(request.StateOwner);

        // 正对照：接缝收到的确实是无代理那一支。
        Assert.Single(policy.Agents);
        Assert.Null(policy.Agents[0]);
    }

    /// <summary>没装审批通道时失败关闭，且**不去问**目录（上游五步的第三步）。</summary>
    /// <remarks>
    /// <b>顺序在这一条上是可判的。</b> 升级被拒之后就不该再读工作目录——否则一个"没有审批
    /// 服务"的部署会先要求目录服务，报出一条与真实原因无关的错。判据用"目录接缝一次都没被
    /// 问过"来钉它（<see cref="RecordingDirectory.Calls"/> 为 0），而不是只看最后那句文案。
    /// </remarks>
    [Fact]
    public async Task FailsClosedWithoutAnApprovalChannelAndSkipsTheDirectoryStep()
    {
        var setup = await MountedAsync(runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);
        var policy = new RecordingPolicy(SandboxMode.ReadOnly);
        _ = setup.Context.Provide(ToolRuntime.SandboxPolicyServiceName, policy);
        var directories = new RecordingDirectory("/work/later");
        _ = setup.Context.Provide(ToolRuntime.WorkingDirectoryServiceName, directories);

        var result = await RunAsync(
            setup,
            Args(
                ("code", "return 1"),
                ("description", "No approver"),
                ("sandbox_permissions", "workspace-write"),
                ("justification", "need to write")),
            agent: new AgentKey("unapprovable"));

        Assert.Contains("no approval service is composed", TextOf(result), StringComparison.Ordinal);
        Assert.Equal(0, directories.Calls);
        Assert.Null(setup.PtcRuntime.LastRequest);
    }

    /// <summary>已经取消的调用在派发之前就停（上游 <c>callSignal.throwIfAborted()</c>）。</summary>
    /// <remarks>
    /// ⚠️ **这一条钉不住内层那一句。** 把桥里的 <c>ThrowIfAborted()</c> 删掉，判据照样绿——外层
    /// 执行管线在准备阶段就已经拒掉取消的调用（§204 记过的"双闸门"：两处都写同一规则，删任一处
    /// 都绿）。所以它钉的是"取消的调用不会被派发"这个**事实**，不是"哪一行发现的"；内层那一句
    /// 要等派发桥落地、能在运行中取消时才有观察面（§215 的缺口表里记着）。
    /// </remarks>
    [Fact]
    public async Task StopsBeforeDispatchWhenTheCallIsAlreadyCancelled()
    {
        var setup = await MountedAsync();
        var controller = new AbortController();
        controller.Abort("cancelled up front");

        var result = await setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("cancelled"),
            RunCode,
            Args(("code", "return 1"), ("description", "Cancelled")),
            controller.Signal));

        Assert.False(result.Value is ToolExecutionResult.Success);
        Assert.Null(setup.PtcRuntime.LastRequest);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private sealed record Setup(
        Context Context,
        ToolRuntime Runtime_,
        StubRuntime PtcRuntime,
        List<string> EchoCalls);

    private static async Task<Setup> MountedAsync(Action<StubRuntime>? capabilities = null)
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = "ptc",
        }).AwaitAsync();

        // §217 起，有代理 ＋ 有沙箱模式的运行会**先登记**再跑（`calls.run`），而登记要会话 id。
        // 这一份接缝不参与任何断言：模式变更那类判据在 PtcRunBridgeTests 与 §217 的新文件里。
        _ = ctx.Provide(
            ToolRuntime.AgentSessionServiceName,
            new FixedSession(Session.Create(new SessionId("run-code-bridge"))));

        var runtime = new StubRuntime(ctx, "typescript");
        capabilities?.Invoke(runtime);

        var runtime_ = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
        var echoCalls = new List<string>();
        runtime_.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "echo",
            Description = "Echo tool.",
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
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, value) =>
            {
                echoCalls.Add("echo");
                return Task.FromResult<object?>($"echoed:{value}");
            },
        }));

        return new Setup(ctx, runtime_, runtime, echoCalls);
    }

    private static Task<ToolExecutionResult> RunAsync(
        Setup setup,
        IReadOnlyDictionary<string, object?> arguments,
        object? agent = null,
        string callId = "call-1") =>
        setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId(callId),
            RunCode,
            arguments,
            new AbortController().Signal,
            Agent: agent));

    private static IReadOnlyDictionary<string, object?> Args(params (string Key, object? Value)[] pairs)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            args[key] = value;
        }

        return args;
    }

    private static string TextOf(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Failure failure => Assert.IsType<TextBlock>(failure.Content[0]).Text,
        ToolExecutionResult.Success success => "unexpected success: " + success.Content.Count,
        _ => "unexpected result shape",
    };

    /// <summary>作用域键：只带一个身份。</summary>
    private sealed record AgentKey(string Id);

    /// <summary>会话接缝的替身：任何代理都映射到同一个会话。</summary>
    private sealed class FixedSession(Session session) : IAgentSessionSeam
    {
        public Session SessionOf(object agent) => session;
    }

    /// <summary>策略接缝的替身：记下每次读策略时给的代理，回一个固定策略。</summary>
    private sealed class RecordingPolicy(
        SandboxMode mode,
        string root = "/work",
        SessionId? identity = null) : ISandboxPolicySeam
    {
        public List<object?> Agents { get; } = [];

        public SandboxExecutionPolicy Resolve(object? agent)
        {
            Agents.Add(agent);
            return new SandboxExecutionPolicy(mode, root, identity);
        }
    }

    /// <summary>目录接缝的替身：记下问的是谁、用哪条信号。</summary>
    private sealed class RecordingDirectory(string directory) : IWorkingDirectorySeam
    {
        public object? Agent { get; private set; }

        public AbortSignal? Signal { get; private set; }

        public int Calls { get; private set; }

        public Task<string> EnsureAsync(object agent, AbortSignal signal)
        {
            Calls += 1;
            Agent = agent;
            Signal = signal;
            return Task.FromResult(directory);
        }
    }

    /// <summary>一次审批提问的留痕。</summary>
    private sealed record SeenApproval(object Agent, string ToolName, ToolCallId? CallId, string? Reason, AbortSignal? Signal);

    /// <summary>审批接缝的替身。</summary>
    private sealed class RecordingApproval(ApprovalOutcome outcome) : IToolApprovalSeam
    {
        public SeenApproval? Seen { get; private set; }

        public Task<ApprovalOutcome> RequestToolApprovalAsync(
            object agent,
            string toolName,
            ToolCallId? callId,
            string? reason,
            AbortSignal? signal)
        {
            Seen = new SeenApproval(agent, toolName, callId, reason, signal);
            return Task.FromResult(outcome);
        }
    }

    /// <summary>可编程的运行时：三格能力 ＋ 一个记账的 <c>lastRequest</c>。</summary>
    private sealed class StubRuntime(Context ctx, string language) : PtcRuntime(ctx)
    {
        public override string Language => language;

        public override string Isolation => "stub";

        public SandboxMode? SandboxModeValue { get; set; }

        public PtcRuntimeTimeout? TimeoutValue { get; set; }

        public PtcRunRequest? LastRequest { get; private set; }

        public override SandboxMode? SandboxMode => SandboxModeValue;

        public override PtcRuntimeTimeout? Timeout => TimeoutValue;

        public override PtcRunSpec Resolve(PtcRunRequest request) =>
            new(request, request.Cwd ?? "/workspace", 120_000);

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec)
        {
            LastRequest = spec.Request;
            return Task.FromResult(new PtcRunResult([]));
        }
    }
}
