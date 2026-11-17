namespace Dsh.Acp.Tests;

using Dsh.Session;

/// <summary>
/// ACP 桥的会话所有权门（上游 <c>packages/acp/acp/src/session.ts:188-190</c> 的
/// <c>ownsSession</c> ＋ <c>index.ts:135-138</c> 的 <c>session/event</c> 监听器；
/// 判据 <c>edges.spec.ts:89</c>／<c>:102</c>；<c>Dsh.Acp</c> 第十五格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §443 尾主推荐量「那三个 ownedRecord 事件分发点」
/// （<c>agent/inbox/claimed</c>／<c>agent/error</c>／<c>agent/status</c>）：
/// 它们在上游 spec 里**没有直接判据**（测试里出现的两处 <c>ctx.on</c> 是测试自己加的
/// 观察者，判的是「等 running」与「收集 failures」，不是判桥本体的分发门），
/// 且 <c>onInboxClaimed</c>／<c>onAgentError</c>／<c>onAgentStatus</c> 三个方法都在
/// 本仓尚不存在的 <c>AcpSession</c> 类上 ⇒ 按 §442「零判据的薄包装是负资产」不选。
/// 但同一面的 <c>session/event</c> 监听器在 <c>edges.spec.ts:89</c>／<c>:102</c> 有**一正一反
/// 两条直接判据**，且它的门 <c>ownsSession</c> 只比 <c>Session</c> 引用（输入全在场）⇒ 落它。
/// </para>
/// <para>
/// <b>⚠️ 与 §443 的代理所有权门不是同一格：</b> 那条比 <c>IAgent</c> 引用、失败后果是
/// 「不提问」；本条比 <c>Session</c> 引用、失败后果是「不产出 session/update」。
/// 关键差别：同一个会话可以由进程内另一个 producer 驱动（<c>edges.spec.ts:102</c>），
/// 只要 <c>Session</c> 引用是同一个就放行——用代理门顶替会话门会把这条合法情形误拒。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 两条拒绝档都配同一会话对象、同一分发委托
/// 形状下「门通过、dispatch 恰好被调用一次」的正对照。
/// </para>
/// </remarks>
public sealed class AcpSessionOwnershipTests
{
    private const string SharedId = "sess-owned";

    /// <summary>
    /// 一比一 <c>session.ts:188</c> 的 <c>ownsSession</c>：比引用，不比 id、不比 <c>Equals</c>。
    /// </summary>
    [Fact]
    public void OwnsSessionComparesTheReferenceNotTheId()
    {
        var owned = Session.Create(new SessionId(SharedId));
        var impostor = Session.Create(new SessionId(SharedId));

        // 前提必须先钉死：确实是同一个 id 的两个不同对象。
        Assert.Equal(owned.Id, impostor.Id);
        Assert.NotSame(owned, impostor);

        Assert.True(AcpSessionOwnership.OwnsSession(owned, owned));
        Assert.False(AcpSessionOwnership.OwnsSession(owned, impostor));
        Assert.False(AcpSessionOwnership.OwnsSession(null, owned));
    }

    /// <summary>
    /// 一比一 <c>edges.spec.ts:89</c>：非桥拥有的会话事件不进输出投影。
    /// </summary>
    [Fact]
    public void IgnoresEventsFromSessionsTheBridgeDoesNotOwn()
    {
        var owned = Session.Create(new SessionId(SharedId));
        var foreign = Session.Create(new SessionId("foreign"));
        Func<SessionId, Session?> resolveOwner = id => id == owned.Id ? owned : null;

        var dispatched = 0;
        var accepted = AcpSessionOwnership.Dispatch(
            foreign,
            resolveOwner,
            _ => dispatched++);

        // 关键：输出投影**根本没被调用**——对应上游「harness.updates 长度为 0」。
        Assert.False(accepted);
        Assert.Equal(0, dispatched);

        // 正对照一（edges.spec.ts:102）：同一个会话对象、同一个委托形状 ⇒ 恰好分发一次。
        var acceptedOwned = AcpSessionOwnership.Dispatch(
            owned,
            resolveOwner,
            _ => dispatched++);
        Assert.True(acceptedOwned);
        Assert.Equal(1, dispatched);

        // 正对照二：同 id 的"另一个对象"也不许顶替 —— 这条把本门与 id 相等区分开。
        var impostor = Session.Create(new SessionId(SharedId));
        var acceptedImpostor = AcpSessionOwnership.Dispatch(
            impostor,
            resolveOwner,
            _ => dispatched++);
        Assert.False(acceptedImpostor);
        Assert.Equal(1, dispatched);
    }

    /// <summary>
    /// 一比一 <c>index.ts:136</c> 的 <c>record === undefined</c>：注册表查不到也不分发。
    /// </summary>
    [Fact]
    public void IgnoresEventsWhenNoSessionIsRegistered()
    {
        var owned = Session.Create(new SessionId(SharedId));
        Func<SessionId, Session?> emptyRegistry = _ => null;

        var dispatched = 0;
        var accepted = AcpSessionOwnership.Dispatch(
            owned,
            emptyRegistry,
            _ => dispatched++);

        Assert.False(accepted);
        Assert.Equal(0, dispatched);

        // 正对照：同一个会话、同一个委托形状，只是注册表里登记了它 ⇒ 恰好分发一次。
        Func<SessionId, Session?> withOwner = id => id == owned.Id ? owned : null;
        var acceptedRegistered = AcpSessionOwnership.Dispatch(
            owned,
            withOwner,
            _ => dispatched++);
        Assert.True(acceptedRegistered);
        Assert.Equal(1, dispatched);
    }
}
