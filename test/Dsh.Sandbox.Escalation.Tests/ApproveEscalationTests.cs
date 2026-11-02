namespace Dsh.Sandbox.Escalation.Tests;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// 审批编排：一条失败关闭的顺序、四种结局各自的文案、以及"问还是不问"。
/// 上游 <c>escalation.spec.ts</c> 的 <c>describe('approveEscalation')</c>（7 个 <c>it</c>，
/// 其中一条 <c>it.each(ESCALATION_TARGETS)</c> 两值 ⇒ 8 次执行）。
/// </summary>
public sealed class ApproveEscalationTests
{
    [Fact]
    public async Task GrantsTheRequestedModeAskingThroughTheApproverWithTheAuditReason()
    {
        var approver = new ScriptedApprover(ApprovalOutcome.AllowedOnce);
        var agent = new object();
        var callId = new ToolCallId("call-1");

        var granted = await EscalationRules.ApproveAsync(
            Request(),
            Approval(approver, agent, callId: callId, toolName: "bash"));

        Assert.Equal(SandboxMode.WorkspaceWrite, granted);

        var ask = Assert.Single(approver.Seen);

        // 自足的审计理由：目标模式属于这份授权的身份，所以它写在理由里。
        Assert.Equal(
            "escalate sandbox to workspace-write: the user asked to write in the workspace",
            ask.Reason);

        // 本地化两句逐字（中文那句用的是全角冒号）。
        Assert.Equal(
            "Allow this operation with workspace-write permissions:"
            + " the user asked to write in the workspace",
            ask.DisplayReason.En);
        Assert.Equal(
            "允许本次操作使用 workspace-write 权限：the user asked to write in the workspace",
            ask.DisplayReason.Zh);

        // 身份三格原样递过去——上游那条判据只读了 reason 与 displayReason，
        // 于是"toolName 传成常量"或"callId 丢掉"在它那里是绿的。
        Assert.Same(agent, ask.Agent);
        Assert.Equal("bash", ask.ToolName);
        Assert.Equal(callId, ask.CallId);
    }

    [Theory]
    [InlineData(SandboxMode.WorkspaceWrite)]
    [InlineData(SandboxMode.DangerFullAccess)]
    public async Task RepeatingTheEffectiveModeSucceedsWithoutAskingForApproval(SandboxMode mode)
    {
        var request = Request(requestedMode: SandboxModes.ToWire(mode), effectiveMode: mode);

        // 一个"会拒绝"的通道：真问到它，结论就不可能是模式本身。
        var approver = new ScriptedApprover(ApprovalOutcome.Rejected);
        Assert.Equal(mode, await EscalationRules.ApproveAsync(request, Approval(approver, new object())));
        Assert.Empty(approver.Seen);

        // 连通道与代理都没有也一样——重复当前模式不是一次升级。
        Assert.Equal(mode, await EscalationRules.ApproveAsync(request, Approval(approver: null, agent: null)));
    }

    [Fact]
    public async Task ANarrowerOrUnsupportedTargetFailsClosedWithoutAsking()
    {
        var approver = new ScriptedApprover(ApprovalOutcome.AllowedOnce);
        var approval = Approval(approver, new object());

        // 更窄：工作区可写不"升级"到只读。
        Assert.Equal(
            "sandbox escalation to \"read-only\" is not strictly wider than"
            + " this call's current \"workspace-write\" mode",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(requestedMode: "read-only", effectiveMode: SandboxMode.WorkspaceWrite),
                approval))).Message);

        // 到顶：完全放开之上没有更宽的模式。
        Assert.Equal(
            "sandbox escalation to \"workspace-write\" is not strictly wider than"
            + " this call's current \"danger-full-access\" mode",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(effectiveMode: SandboxMode.DangerFullAccess),
                approval))).Message);

        // 词表之外的目标：认不出就是"不严格更宽"，不是"当成某个默认值"。
        Assert.Equal(
            "sandbox escalation to \"unknown-mode\" is not strictly wider than"
            + " this call's current \"read-only\" mode",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(requestedMode: "unknown-mode"),
                approval))).Message);

        // 三句都是"没问过"。
        Assert.Empty(approver.Seen);
    }

    [Fact]
    public async Task AMissingApprovalServiceAndAnAgentlessCallEachFailClosedWithDistinctText()
    {
        Assert.Equal(
            "sandbox escalation to \"workspace-write\" requires approval,"
            + " but no approval service is composed",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(),
                Approval(approver: null, agent: new object())))).Message);

        Assert.Equal(
            "sandbox escalation to \"workspace-write\" requires approval,"
            + " but the call has no agent to route it through",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(),
                Approval(new ScriptedApprover(ApprovalOutcome.AllowedOnce), agent: null)))).Message);
    }

    [Fact]
    public async Task MapsEachNonGrantOutcomeToItsDistinctVerbatimText()
    {
        // 拒绝那句带"别绕过它"，而动作名词来自调用方（这一条用 operation）。
        Assert.Equal(
            "the user rejected escalating this operation to \"workspace-write\";"
            + " it stays denied, so stop and explain instead of working around it",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(subject: "operation"),
                Approval(new ScriptedApprover(ApprovalOutcome.Rejected), new object())))).Message);

        Assert.Equal(
            "approval for escalating to \"workspace-write\" was cancelled",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(),
                Approval(new ScriptedApprover(ApprovalOutcome.Cancelled), new object())))).Message);

        Assert.Equal(
            "sandbox escalation to \"workspace-write\" requires approval,"
            + " but no approval channel is available",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
                Request(),
                Approval(new ScriptedApprover(ApprovalOutcome.Unavailable), new object())))).Message);
    }

    [Fact]
    public async Task AnOutcomeOutsideTheClosedVocabularyTripsTheExhaustivenessGuard()
    {
        // 上游写的是 `'bogus' as never`；C# 一个转型就能造出"类型正确、词表之外"的合法值。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => EscalationRules.ApproveAsync(
            Request(),
            Approval(new ScriptedApprover((ApprovalOutcome)7), new object())));

        Assert.Equal("unknown approval outcome: 7 is not part of the closed vocabulary", error.Message);
    }

    [Fact]
    public async Task ForwardsTheCallSignalOnlyWhenTheToolHasOne()
    {
        // 自有判据：上游 spec 一条都没读 `signal`（那行 `...approval.signal ? {signal} : {}`
        // 在它那里删掉是绿的）。而它决定"调用被取消时，挂着的审批能不能一起撤"。
        var controller = new AbortController();
        var approver = new ScriptedApprover(ApprovalOutcome.AllowedOnce);
        await EscalationRules.ApproveAsync(Request(), Approval(approver, new object(), signal: controller.Signal));
        Assert.Same(controller.Signal, Assert.Single(approver.Seen).Signal);

        var withoutSignal = new ScriptedApprover(ApprovalOutcome.AllowedOnce);
        await EscalationRules.ApproveAsync(Request(), Approval(withoutSignal, new object()));
        Assert.Null(Assert.Single(withoutSignal.Seen).Signal);
    }

    [Fact]
    public async Task RefusesAnOutOfRangeEffectiveModeInsteadOfInventingAWireSpelling()
    {
        // 自有判据：有效模式落在词表之外时，连"重复当前模式"这一步都过不去——那句文案要一个
        // 线格式拼法，而拼法不存在。宁可抛 `ArgumentOutOfRangeException`，也不要发明一个数字。
        // 上游在这一格上不可能有判据（它的有效模式是字符串联合）。
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => EscalationRules.ApproveAsync(
            Request(effectiveMode: (SandboxMode)9),
            Approval(new ScriptedApprover(ApprovalOutcome.AllowedOnce), new object())));
    }

    private static EscalationRequest Request(
        string requestedMode = "workspace-write",
        SandboxMode effectiveMode = SandboxMode.ReadOnly,
        string justification = "the user asked to write in the workspace",
        string subject = "command") => new()
        {
            RequestedMode = requestedMode,
            Justification = justification,
            EffectiveMode = effectiveMode,
            Subject = subject,
        };

    /// <summary>
    /// 审批原料的两格（通道与代理）**不给默认值**：它们的 <see langword="null"/> 各自是一种
    /// 不同的失败，默认值会让"忘了传"静默落进最宽松那一支（`C303` 记过同一课）。
    /// </summary>
    private static EscalationApproval Approval(
        IEscalationApprover? approver,
        object? agent,
        ToolCallId? callId = null,
        string toolName = "bash",
        AbortSignal? signal = null) => new()
        {
            Approver = approver,
            Agent = agent,
            CallId = callId,
            ToolName = toolName,
            Signal = signal,
        };

    /// <summary>记账用的审批通道：记下每一次提问，回一个固定结局。</summary>
    private sealed class ScriptedApprover(ApprovalOutcome outcome) : IEscalationApprover
    {
        public List<EscalationAsk> Seen { get; } = [];

        public Task<ApprovalOutcome> AskAsync(EscalationAsk ask)
        {
            Seen.Add(ask);
            return Task.FromResult(outcome);
        }
    }
}
