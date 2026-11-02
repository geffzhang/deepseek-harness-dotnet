namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 适配器 `SeamEscalationApprover` 的判据（§214，B3.9h 的第一片）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只判"递交"，不判"审批决策"。</b> 升级面自己的 `approveEscalation` 已经有 13 条判据
/// （§212），它们钉住了"递下去的那两句逐字正确"；这里钉的是**下一跳**：那两句从升级面走到
/// 注册表的审批接缝时，哪几个字段原样过、哪一个在边界上被丢掉（`C319`）。
/// </para>
/// <para>
/// <b>为什么"丢掉"也要一条判据。</b> 只写"递下去的是审计理由"是**半条**：把
/// <see cref="EscalationAsk.DisplayReason"/> 误接成 <c>reason</c>，那句断言照样绿——因为两者都是
/// 非空字符串。所以要让它红，必须让两个候选值**不同**，并断言接缝拿到的是审计那一个：
/// 这正是 `expected-hit` 与"否定断言配正对照"的落法。
/// </para>
/// </remarks>
public sealed class EscalationApprovalAdapterTests
{
    private static readonly AbortSignal Idle = new AbortController().Signal;

    /// <summary>审计理由与本地化理由必须是两句**不同**的话，否则下面的判据没有牙齿。</summary>
    private const string AuditReason = "escalate run_code to workspace-write: needs to write build output";

    private const string DisplayEnglish = "This program wants to write files outside the workspace.";

    /// <summary>五个字段逐个原样过：代理是同一个引用、调用 id 与信号不丢、工具名不改。</summary>
    [Fact]
    public async Task ForwardsTheCallIdentityAndTheAuditReasonVerbatim()
    {
        var seam = new RecordingSeam(ApprovalOutcome.AllowedOnce);
        var agent = new AgentKey("escalating");
        var callId = new ToolCallId("call-9");
        var controller = new AbortController();

        var outcome = await new SeamEscalationApprover(seam).AskAsync(new EscalationAsk
        {
            Agent = agent,
            ToolName = "run_code",
            CallId = callId,
            Reason = AuditReason,
            DisplayReason = new EscalationDisplayReason { En = DisplayEnglish, Zh = "这个程序想在工作区外写文件。" },
            Signal = controller.Signal,
        });

        Assert.Equal(ApprovalOutcome.AllowedOnce, outcome);
        var seen = Assert.IsType<Seen>(seam.Seen);
        Assert.Same(agent, seen.Agent);
        Assert.Equal("run_code", seen.ToolName);
        Assert.Equal(callId, seen.CallId);
        Assert.Equal(AuditReason, seen.Reason);
        // 信号要**同一个对象**：换一条等价的信号，取消就到不了这次提问。
        Assert.Same(controller.Signal, seen.Signal);
    }

    /// <summary>本地化那两句在适配边界上被丢掉（`C319`）：接缝拿到的**不是**它们。</summary>
    /// <remarks>
    /// 三个断言合起来才算一条判据：① 接缝确实收到了东西（不是 null，正对照）；
    /// ② 收到的是审计理由；③ 不是 en 那句。少了 ③，把 <c>DisplayReason.En</c> 接成 <c>reason</c>
    /// 不会红。
    /// </remarks>
    [Fact]
    public async Task DropsTheLocalizedDisplayReasonAtTheAdapterBoundary()
    {
        var seam = new RecordingSeam(ApprovalOutcome.Rejected);

        await new SeamEscalationApprover(seam).AskAsync(new EscalationAsk
        {
            Agent = new AgentKey("dropping"),
            ToolName = "run_code",
            CallId = null,
            Reason = AuditReason,
            DisplayReason = new EscalationDisplayReason { En = DisplayEnglish, Zh = "这个程序想在工作区外写文件。" },
            Signal = Idle,
        });

        var seen = Assert.IsType<Seen>(seam.Seen);
        Assert.NotNull(seen.Reason);
        Assert.Equal(AuditReason, seen.Reason);
        Assert.NotEqual(DisplayEnglish, seen.Reason);
        // 没有调用 id 时也要原样传 null，不能换成空串或占位 id。
        Assert.Null(seen.CallId);
    }

    /// <summary>没装审批服务时读到 <see langword="null"/>（机会式消费的那一半）。</summary>
    /// <remarks>
    /// 上游 `peekApprover()` 在同一个部署里可能读到 <c>undefined</c>，而升级面拿到
    /// <c>approver: undefined</c> 时必须失败关闭而不是报错。这条判据钉住"读不到"这一支；
    /// 下一条钉住"读得到"，两条一起才排除"永远返回 null"和"永远返回实例"两种哑实现。
    /// </remarks>
    [Fact]
    public void PeekReturnsNullWhenNoApprovalServiceIsMounted()
    {
        var ctx = new Context();

        Assert.Null(SeamEscalationApprover.Peek(ctx));
    }

    /// <summary>装了就用装的那个：`Peek` 拿到的通道把提问送到同一个接缝上。</summary>
    [Fact]
    public async Task PeekFindsTheMountedSeamAndRoutesThroughIt()
    {
        var ctx = new Context();
        var seam = new RecordingSeam(ApprovalOutcome.AllowedOnce);
        _ = ctx.Provide(ToolRuntime.ApprovalServiceName, seam);

        var approver = SeamEscalationApprover.Peek(ctx);

        Assert.NotNull(approver);
        await approver.AskAsync(new EscalationAsk
        {
            Agent = new AgentKey("routed"),
            ToolName = "run_code",
            CallId = new ToolCallId("call-1"),
            Reason = AuditReason,
            DisplayReason = new EscalationDisplayReason { En = DisplayEnglish, Zh = "这个程序想在工作区外写文件。" },
            Signal = Idle,
        });
        var seen = Assert.IsType<Seen>(seam.Seen);
        Assert.Equal("run_code", seen.ToolName);
        Assert.Equal(AuditReason, seen.Reason);
    }

    /// <summary>作用域键：只带一个身份（与管线判据里的那个同形）。</summary>
    private sealed record AgentKey(string Id);

    /// <summary>一次提问的留痕。</summary>
    private sealed record Seen(
        object Agent,
        string ToolName,
        ToolCallId? CallId,
        string? Reason,
        AbortSignal? Signal);

    /// <summary>审批接缝的替身：把那次提问原样记下来。</summary>
    private sealed class RecordingSeam(ApprovalOutcome outcome) : IToolApprovalSeam
    {
        /// <summary>最近一次提问；没被问过是 <see langword="null"/>。</summary>
        public Seen? Seen { get; private set; }

        /// <inheritdoc />
        public Task<ApprovalOutcome> RequestToolApprovalAsync(
            object agent,
            string toolName,
            ToolCallId? callId,
            string? reason,
            AbortSignal? signal)
        {
            Seen = new Seen(agent, toolName, callId, reason, signal);
            return Task.FromResult(outcome);
        }
    }
}
