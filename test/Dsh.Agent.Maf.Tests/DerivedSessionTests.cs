namespace Dsh.Agent.Maf.Tests;

using Microsoft.Agents.AI;

/// <summary>
/// §335 —— <c>C026</c> 先导片：<c>CreateSessionCoreAsync</c> 一个真入口的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **探针先行（§305）**：临时探针实测 1.28.0 的 <c>AgentSession</c> 可继承、
/// 无参构造可用、<c>StateBag.SetValue</c> 后 <c>Count == 1</c>，
/// 所以「派生句柄不写 StateBag」不是结构恒真，是能被变异打中的可观察后果。
/// </para>
/// <para>
/// ⚠️ **判重**：既有 <c>MafBaselineTests.TheUnwiredCoreMembersRejectInsteadOfSilentlySucceeding</c>
/// 用**无参骨架** <c>new DshAgent()</c> 断言 <c>CreateSessionAsync</c> 抛具名拒绝；
/// 本片改成「注入 <c>SessionCacheKey</c> 才接线」，骨架正对照一条不用改。
/// §333 的 <c>SessionCacheKey</c> 在这里第一次有了真消费者（不再是孤立值对象）。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉「句柄按引用带着 key」、
/// T2 只钉「StateBag 不含权威状态」、T3 只钉「每次新建不缓存实例」；
/// 每条配正对照（真 MAF 类型身份／StateBag 确实可写／两次 key 值相等）。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只接 <c>CreateSessionCoreAsync</c>。
/// <c>SerializeSessionCoreAsync</c>／<c>DeserializeSessionCoreAsync</c>／
/// <c>RunCoreAsync</c> 仍是具名拒绝，<c>IAgentSessionCache</c> 与验收 303 未落地；
/// <c>C026</c> 保持 <c>accepted</c>、不标 <c>resolved</c>。
/// </para>
/// </remarks>
public sealed class DerivedSessionTests
{
    [Fact]
    public async Task ACreateSessionReturnsADerivedHandleCarryingTheCacheKey()
    {
        var key = Key();
        var agent = new DshAgent(key);

        var session = await agent.CreateSessionAsync();

        // 正对照：拿到的确实是 MAF 1.28.0 的 AgentSession，不是自造的替身。
        Assert.IsAssignableFrom<AgentSession>(session);
        var derived = Assert.IsType<DshDerivedSession>(session);

        // 本条**只钉按引用**：复制一份 key 再逐字段抄会丢掉缓存身份的连续性。
        Assert.Same(key, derived.Key);
    }

    [Fact]
    public async Task ADerivedSessionCarriesNoAuthoritativeState()
    {
        var agent = new DshAgent(Key());
        var session = Assert.IsType<DshDerivedSession>(await agent.CreateSessionAsync());

        // 本条**只钉「不持有权威状态」**：构造时什么都没往 StateBag 里塞。
        Assert.Equal(0, session.StateBag.Count);

        // 正对照：StateBag 本身是可写的真对象，不是被禁用的假空壳。
        session.StateBag.SetValue("probe", "value");
        Assert.Equal(1, session.StateBag.Count);
    }

    [Fact]
    public async Task EachCreateSessionMakesAFreshHandleWithTheSameKey()
    {
        var agent = new DshAgent(Key());

        var first = Assert.IsType<DshDerivedSession>(await agent.CreateSessionAsync());
        var second = Assert.IsType<DshDerivedSession>(await agent.CreateSessionAsync());

        // 本条**只钉「不缓存实例」**：派生缓存每次新建，历史不由句柄累积。
        Assert.NotSame(first, second);

        // 正对照：不是「一律不同」，两份句柄的 key 值相等。
        Assert.Equal(first.Key, second.Key);
    }

    private static SessionCacheKey Key() =>
        SessionCacheKey.Create("p1", "1.28.0", "v4");
}
