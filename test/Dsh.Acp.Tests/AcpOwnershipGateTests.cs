namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

using AcpPermissionOutcome = Dsh.Acp.AcpPermissionPolicy.AcpPermissionOutcome;

/// <summary>
/// ACP 桥的代理所有权门（上游 <c>packages/acp/acp/src/index.ts:109-112</c> 的
/// <c>ownedRecord</c>，判据 <c>approval.spec.ts:68</c>；<c>Dsh.Acp</c> 第十四格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 不落的上游判据已从 §442 的留白变成这一格。</b> §442 只落了权限应答映射，
/// 文件头明确写了「同 id 冒充者依赖桥本体会话注册表 ⇒ 留白」；本片量到那道门
/// 的实质只是「注册表按 id 查到的那个代理，是不是眼前这一个」的引用相等——
/// 查表收成委托 <c>resolveOwner</c>，判等收成 <see cref="AcpOwnershipGate.Owns"/>，
/// 两者输入全在本仓已有类型上 ⇒ 零新增依赖，可以单独成片。桥本体的注册表与
/// JSON-RPC 连接仍**不提供方法、不假装成功**。
/// </para>
/// <para>
/// <b>⚠️ 判重：与本仓 <c>AgentRegistry.IsOwnedBy</c> 不是同一观察面。</b>
/// 那道门判「子代理是不是由那一个父代理创建」（条目上的 <c>Owner</c> 引用，
/// 运行时谱系）；本条判「这个 id 登记的代理是不是眼前这一个」（条目上的
/// <c>Agent</c> 引用，身份防冒）。把两档并起来会让「根代理拥有自己」与
/// 「同 id 冒充者」互相顶掉。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 同 id 冒充、未登记两条拒绝档都配
/// 同一个 <c>resolveOwner</c>／<c>ask</c> 形状下「真 owner 被问且放行」的对照档。
/// </para>
/// </remarks>
public sealed class AcpOwnershipGateTests
{
    private const string SharedId = "sess-owned";

    private static readonly ToolCallId Call = new("call-9");

    private static AcpPermissionPolicy.AcpPermissionAnswer Selected(string? optionId) =>
        new(AcpPermissionOutcome.Selected, optionId);

    /// <summary>判据用的代理替身：只有 id 与会话是活的，其余成员读到就炸。</summary>
    /// <remarks>
    /// 上游那份 spec 用 <c>as Agent</c> 强转出一个只有 <c>session.id</c> 的假对象；
    /// C# 必须逐个实现接口成员，于是"这一支用不到"只能靠抛来表达——返回一个空的
    /// inbox 会安静得多，但那样「客户端根本没被问」的断言可能在从未被写过的对象上通过。
    /// </remarks>
    private sealed class StubAgent : IAgent
    {
        public StubAgent(string rawId)
        {
            Id = new SessionId(rawId);
            Session = Session.Create(Id);
            Ctx = new Context();
        }

        public SessionId Id { get; }

        public AgentOptions Options { get; } = new();

        public Session Session { get; }

        public IInbox Inbox => throw new NotSupportedException("this agent double holds no pending input");

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; }

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("this permission gate never cancels an agent");

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("this permission gate runs no maintenance task");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("this permission gate sends no message");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("this permission gate schedules no followup");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("this permission gate steers no turn");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("this permission gate injects no context");
    }

    /// <summary>
    /// 一比一 <c>session.ts:179</c> 的 <c>owns</c>：比引用，不比 id、不比 <c>Equals</c>。
    /// </summary>
    [Fact]
    public void OwnsComparesTheReferenceNotTheId()
    {
        var owner = new StubAgent(SharedId);
        var impostor = new StubAgent(SharedId);

        // 前提必须先钉死：确实是同一个 id 的两个不同对象。
        Assert.Equal(owner.Id, impostor.Id);
        Assert.NotSame(owner, impostor);

        Assert.True(AcpOwnershipGate.Owns(owner, owner));
        Assert.False(AcpOwnershipGate.Owns(owner, impostor));
        Assert.False(AcpOwnershipGate.Owns(null, owner));
    }

    /// <summary>
    /// 一比一 <c>approval.spec.ts:68</c>：同 id 的冒充代理不得接管这次提问。
    /// </summary>
    [Fact]
    public async Task RejectsASameIdImpostorWithoutAsking()
    {
        var owner = new StubAgent(SharedId);
        var impostor = new StubAgent(SharedId);
        Assert.Equal(owner.Id, impostor.Id);

        // 注册表按 id 查到的永远是真 owner —— 这正是上游 sessions.get 的形状。
        Func<SessionId, IAgent?> resolveOwner = id => id == owner.Id ? owner : null;

        var asked = false;
        var outcome = await AcpOwnershipGate.RequestOwnedAsync(
            impostor,
            Call,
            resolveOwner,
            _ =>
            {
                asked = true;
                return Task.FromResult(Selected("allow-once"));
            });

        // 关键：客户端**根本没被问**，而且不放行。
        Assert.False(asked);
        Assert.Equal(ApprovalOutcome.Unavailable, outcome);

        // 正对照：同一张注册表、同一个委托形状，换成真 owner ⇒ 被问且放行。
        var allowed = await AcpOwnershipGate.RequestOwnedAsync(
            owner,
            Call,
            resolveOwner,
            _ =>
            {
                asked = true;
                return Task.FromResult(Selected("allow-once"));
            });
        Assert.True(asked);
        Assert.Equal(ApprovalOutcome.AllowedOnce, allowed);
    }

    /// <summary>
    /// 一比一 <c>index.ts:160</c> 的 <c>record === undefined</c>：注册表里没有这个 agent 也不提问。
    /// </summary>
    [Fact]
    public async Task RejectsAnUnregisteredAgentWithoutAsking()
    {
        var owner = new StubAgent(SharedId);
        Func<SessionId, IAgent?> emptyRegistry = _ => null;

        var asked = false;
        var outcome = await AcpOwnershipGate.RequestOwnedAsync(
            owner,
            Call,
            emptyRegistry,
            _ =>
            {
                asked = true;
                return Task.FromResult(Selected("allow-once"));
            });

        Assert.False(asked);
        Assert.Equal(ApprovalOutcome.Unavailable, outcome);

        // 正对照：同一个 agent、同一个委托形状，只是注册表里登记了它 ⇒ 被问且放行。
        Func<SessionId, IAgent?> withOwner = id => id == owner.Id ? owner : null;
        var allowed = await AcpOwnershipGate.RequestOwnedAsync(
            owner,
            Call,
            withOwner,
            _ =>
            {
                asked = true;
                return Task.FromResult(Selected("allow-once"));
            });
        Assert.True(asked);
        Assert.Equal(ApprovalOutcome.AllowedOnce, allowed);
    }
}
