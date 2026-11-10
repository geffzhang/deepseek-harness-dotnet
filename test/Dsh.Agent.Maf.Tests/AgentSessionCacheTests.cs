namespace Dsh.Agent.Maf.Tests;

using Microsoft.Agents.AI;

/// <summary>
/// §337 —— <c>C026</c>：旁挂派生缓存 <c>IAgentSessionCache</c> 的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：全仓 <c>src/</c>／<c>test/</c> 此前只有 <c>SessionCacheKey</c>
/// （§333 的纯值对象），没有任何缓存接口或实现；`C026.decision` 要求的
/// 「旁挂 keyed by 日志前缀哈希 ＋ MAF 包版本 ＋ schema 版本」第一次有了真消费者。
/// §335 的 <c>DerivedSessionTests</c> 只判句柄创建，§336 只判序列化往返。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉「按引用取回同一份」、
/// T2 只钉「四类候选逐位命中情况」、T3 只钉「清空可丢弃且可重建」；
/// 每条配成功路径正对照，不把「一律返回 null」当判据。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只落缓存部件，<c>DshAgent.CreateSessionCoreAsync</c>
/// 仍按 §335 每次新建、不查缓存（接进去会改变那条既有正对照）。
/// 验收 307 的「输出逐字节一致」需要 <c>RunCoreAsync</c>，仍未落地；
/// 本片只收口「可丢弃、可重建、前缀改写/版本变化即失效」这一半。
/// ⚠️ §358 按实测更正：上游 `request-reconstruction.spec.ts:821/856` 的
/// 「重放逐字节一致」已由 `Dsh.AgentLoop.Tests/RequestReconstructionTests` 的
/// 三条定理判据全数收口，`RunCoreAsync` 也已于 §339 接线。
/// 上面两行旧措辞保留作历史，不再作为余账依据。
/// <c>C026</c> 保持 <c>accepted</c>、不标 <c>resolved</c>。
/// </para>
/// </remarks>
public sealed class AgentSessionCacheTests
{
    [Fact]
    public void AStoredSessionIsReturnedByReferenceForItsOwnKey()
    {
        var cache = new InMemoryAgentSessionCache();
        var key = Key();
        var session = new DshDerivedSession(key);

        cache.Store(key, session);

        // 本条**只钉按引用**：复制一份等价句柄再返回会丢掉「同一份派生物」的语义。
        var cached = cache.Get(key);
        Assert.IsAssignableFrom<AgentSession>(cached);
        Assert.Same(session, cached);
    }

    [Fact]
    public void AForkedPrefixOrVersionChangeNeverReusesAnEntry()
    {
        var cache = new InMemoryAgentSessionCache();
        var key = Key();
        cache.Store(key, new DshDerivedSession(key));

        // 四档属性组合：完全同 key（正对照）／fork 改写前缀／MAF 包版本变／
        // schema 版本变。后三档都必须丢弃，不许「尽量复用」。
        var candidates = new[]
        {
            Key(),
            SessionCacheKey.Create("p2-forked", "1.28.0", "v4"),
            SessionCacheKey.Create("p1", "1.29.0", "v4"),
            SessionCacheKey.Create("p1", "1.28.0", "v5"),
        };
        var outcomes = candidates
            .Select(candidate => cache.Get(candidate) is not null)
            .ToArray();

        // 本条**只钉失效判定**逐位相等。
        Assert.Equal([true, false, false, false], outcomes);
    }

    [Fact]
    public void AClearedCacheIsDiscardableButStillReusable()
    {
        var cache = new InMemoryAgentSessionCache();
        var key = Key();
        var session = new DshDerivedSession(key);
        cache.Store(key, session);

        // 正对照：清空之前确实存进去了。
        Assert.NotNull(cache.Get(key));

        cache.Clear();
        Assert.Null(cache.Get(key));

        // 正对照：清空不是把缓存永久废掉，同一 key 仍可重建。
        cache.Store(key, session);
        Assert.NotNull(cache.Get(key));
    }

    private static SessionCacheKey Key() =>
        SessionCacheKey.Create("p1", "1.28.0", "v4");
}
