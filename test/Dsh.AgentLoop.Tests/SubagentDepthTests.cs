namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 委派深度账（上游 <c>packages/subagent/subagent/src/depth.ts</c> 与
/// <c>child-agent.ts</c> 的 <c>resolveChildDepth</c>；判据
/// <c>packages/subagent/subagent/tests/child-agent.spec.ts</c> 的
/// <c>describe('delegation depth limits')</c> 2 条 <c>it</c>，其中第一条是
/// <c>it.each</c> 五档）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §446 尾主推荐量 <c>dsh-attachment</c> 的 <c>admission.ts</c>／
/// <c>error.ts</c>：前者两个入口都要 <c>AttachmentStore</c> 真服务；后者的
/// <c>isImageAdmissionError</c> 本仓**已落**（<c>AcpAttachmentCodes</c>，九码集合 ＋
/// 结构化判定，<c>AcpImageAdmissionTests</c> 已钉住「同 code 不同类型仍同类」），
/// 而 <c>isAttachmentError</c> 只余一条判据、凑不成三条独立观察点 ⇒ 换族。
/// <c>dsh-subagent</c> 整包 19 文件／约 300 条 <c>it</c>，其中 <c>depth.ts</c>
/// （51 行）与 <c>child-agent.ts</c> 的 <c>resolveChildDepth</c> 是唯一的
/// **零新增依赖 ＋ 上游直呼判据**格：输入只有
/// <see cref="AgentOptions.SubagentDepth"/> 与 <see cref="SessionHeader.DelegationDepth"/>
/// 两个已在场字段，判据两条直呼它、抛错消息逐字可钉。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>DelegationDepthOf</c>／<c>ResolveChildDepth</c>／
/// <c>AssertSubagentMaxDepth</c> 零引用；<c>SessionHeaderRules</c> 那条
/// 「<c>delegationDepth</c> 非负安全整数」是**会话边界**的头部校验，本条读的是
/// 「父深度 → 子深度」的委派计算，观察点不同。
/// </para>
/// <para>
/// <b>⚠️ 承载类型更窄 ⇒ 两条判据改钉（§198）：</b> 上游深度是 JS <c>number</c>
/// （安全整数域 2^53−1），本仓是 <c>int</c>（2^31−1）⇒
/// ①「运行时深度超出安全整数」这一半**恒假**（<c>int</c> 域内每个值都安全），
/// 写出比较会被编译器拒（CS0652）；②「子深度越出安全整数范围」在
/// <c>int.MaxValue</c> 的父深度上仍可触发，所以那一档**保留并真的判**。
/// 上游 <c>it.each</c> 里的 <c>Number.NaN</c>／<c>Number.POSITIVE_INFINITY</c>／
/// <c>0.5</c> 三档在本仓类型上不可表达，如实记账而非假装判过。
/// </para>
/// </remarks>
public sealed class SubagentDepthTests
{
    /// <summary>判据用的代理替身：只让 Options 与 Session.Header 参与，其余读到就炸。</summary>
    private sealed class DepthAgent : IAgent
    {
        public DepthAgent(int? runtimeDepth = null, long? headerDepth = null)
        {
            Id = new SessionId("sess-depth");
            SessionHeader header = new() { Id = Id, CreatedAt = 1, IsSeeded = false };
            if (headerDepth is { } depth)
            {
                header = header with { DelegationDepth = depth };
            }

            Session = Session.Create(Id, header: header);
            Options = new AgentOptions { SubagentDepth = runtimeDepth };
            Ctx = new Context();
        }

        public SessionId Id { get; }

        public AgentOptions Options { get; }

        public Session Session { get; }

        public IInbox Inbox => throw new NotSupportedException("depth accounting holds no pending input");

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; }

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("depth accounting never cancels");

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("depth accounting runs no maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("depth accounting sends no message");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("depth accounting schedules no followup");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("depth accounting steers no turn");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("depth accounting injects no context");
    }

    /// <summary>
    /// 一比一 <c>child-agent.spec.ts:81</c> 的 <c>it.each</c>：非法运行时深度一律拒。
    /// </summary>
    /// <remarks>
    /// 上游五档是 <c>-1, -0, 0.5, NaN, +Infinity</c>。本仓 <c>int?</c> 上
    /// 只有 <c>-1</c> 可表达（负零与 <c>int</c> 的 <c>0</c> 同值；
    /// <c>0.5</c>／<c>NaN</c>／<c>Infinity</c> 不是整数、构造不出来）⇒
    /// 这一档按 §198 改钉成「负值必须拒」，并把不可表达的三档写在这里。
    /// </remarks>
    [Fact]
    public void RejectsAnInvalidRuntimeDepth()
    {
        foreach (var depth in new[] { -1, -100 })
        {
            var parent = new DepthAgent(runtimeDepth: depth);

            var error = Assert.Throws<SubagentDepth.SubagentDepthException>(
                () => SubagentDepth.DelegationDepthOf(parent));

            Assert.Equal("agent subagentDepth must be a non-negative safe integer", error.Message);
            Assert.Equal(
                SubagentDepth.SubagentDepthFailureKind.InvalidRuntimeDepth,
                error.Kind);

            // 正对照：同一夹具换成合法深度 ⇒ 读得出来。
            var ok = new DepthAgent(runtimeDepth: 2);
            Assert.Equal(2, SubagentDepth.DelegationDepthOf(ok));
        }
    }

    /// <summary>
    /// 一比一 <c>child-agent.spec.ts:87</c>：子深度越出精确整数范围时抛
    /// <c>RangeError</c>（本仓 <see cref="SubagentDepth.SubagentDepthFailureKind.ExceedsSafeRange"/>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这一档在类型更窄之后仍可触发，只是触发点从 2^53 移到 2^31。</b>
    /// 用 <c>int.MaxValue</c> 的父深度：<c>+1</c> 在 <c>long</c> 上得 2147483648，
    /// 越过 <c>int</c> 上界 ⇒ 必须抛，而不是回绕成负数。
    /// </remarks>
    [Fact]
    public void RejectsAChildDepthBeyondTheExactIntegerRange()
    {
        var parent = new DepthAgent(runtimeDepth: int.MaxValue);
        Assert.Equal(int.MaxValue, SubagentDepth.DelegationDepthOf(parent));

        var error = Assert.Throws<SubagentDepth.SubagentDepthException>(
            () => SubagentDepth.ResolveChildDepth(parent, maxDepth: null));

        Assert.Equal("subagent child depth exceeds the safe-integer range", error.Message);
        Assert.Equal(
            SubagentDepth.SubagentDepthFailureKind.ExceedsSafeRange,
            error.Kind);

        // 正对照：小一档的父深度能正常 +1。
        var small = new DepthAgent(runtimeDepth: int.MaxValue - 1);
        Assert.Equal(int.MaxValue, SubagentDepth.ResolveChildDepth(small, maxDepth: null));
    }

    /// <summary>
    /// 持久化头部是权威且单调：运行时可加深、不能降低（上游 <c>delegationDepthOf</c> 的核心）。
    /// </summary>
    [Fact]
    public void KeepsThePersistedHeaderAsAMonotoneFloor()
    {
        // 头部 3、运行时缺席 ⇒ 3。
        Assert.Equal(3, SubagentDepth.DelegationDepthOf(new DepthAgent(headerDepth: 3)));

        // 头部 3、运行时 5 ⇒ 5（可以加深）。
        Assert.Equal(5, SubagentDepth.DelegationDepthOf(new DepthAgent(runtimeDepth: 5, headerDepth: 3)));

        // 头部 3、运行时 1 ⇒ **仍是 3**（不能降低；上游原文：counting it from zero
        // would let a resumed child delegate as if it were top-level）。
        Assert.Equal(3, SubagentDepth.DelegationDepthOf(new DepthAgent(runtimeDepth: 1, headerDepth: 3)));

        // 两边都缺席 ⇒ 顶层 0。
        Assert.Equal(0, SubagentDepth.DelegationDepthOf(new DepthAgent()));
    }

    /// <summary>
    /// 可选的绝对上限：超过就抛，且抛出的错误带尝试深度与上限
    /// （上游 <c>SubagentDepthError</c> 的 <c>attemptedDepth</c>／<c>maxDepth</c>）。
    /// </summary>
    [Fact]
    public void EnforcesTheOptionalMaxDepthCap()
    {
        var parent = new DepthAgent(runtimeDepth: 2);

        // 子深度 3 > 上限 2 ⇒ 抛，且消息逐字。
        var error = Assert.Throws<SubagentDepth.SubagentDepthException>(
            () => SubagentDepth.ResolveChildDepth(parent, maxDepth: 2));
        Assert.Equal("subagent depth 3 exceeds maxDepth 2", error.Message);
        Assert.Equal(SubagentDepth.SubagentDepthFailureKind.ExceedsMaxDepth, error.Kind);
        Assert.Equal(3, error.AttemptedDepth);
        Assert.Equal(2, error.MaxDepth);

        // 正对照一：上限恰好等于子深度 ⇒ 放行（上一档必须是严格大于）。
        Assert.Equal(3, SubagentDepth.ResolveChildDepth(parent, maxDepth: 3));

        // 正对照二：不给上限 ⇒ 放行。
        Assert.Equal(3, SubagentDepth.ResolveChildDepth(parent, maxDepth: null));
    }

    /// <summary>
    /// 一比一 <c>service.spec.ts:276</c>：上限校验的缺席与非法两档。
    /// </summary>
    [Fact]
    public void ValidatesTheConfiguredMaxDepth()
    {
        // 缺席合法（「不设上限」）。
        SubagentDepth.AssertSubagentMaxDepth(null);
        SubagentDepth.AssertSubagentMaxDepth(0);
        SubagentDepth.AssertSubagentMaxDepth(4);

        // 负值非法。
        var error = Assert.Throws<SubagentDepth.SubagentDepthException>(
            () => SubagentDepth.AssertSubagentMaxDepth(-1));
        Assert.Equal("subagent maxDepth must be a non-negative safe integer", error.Message);
        Assert.Equal(
            SubagentDepth.SubagentDepthFailureKind.InvalidRuntimeDepth,
            error.Kind);
    }
}
