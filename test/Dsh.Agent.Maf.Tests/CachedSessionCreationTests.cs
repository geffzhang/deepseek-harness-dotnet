namespace Dsh.Agent.Maf.Tests;

/// <summary>
/// §338 —— <c>C026</c>：派生缓存接入 <c>CreateSessionCoreAsync</c> 的三条真入口判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：§335 的 <c>DerivedSessionTests</c> 用**仅注入 key** 的 agent，
/// 判「每次新建句柄」；§337 的 <c>AgentSessionCacheTests</c> 直接测缓存部件本身；
/// 两者**接起来**的创建路径此前没人判过。本片是那个真入口。
/// </para>
/// <para>
/// ⚠️ **设计沿用 §335 的「注入才接线」**：只有**同时**注入
/// <c>SessionCacheKey</c> 与 <c>IAgentSessionCache</c> 才查缓存；
/// 仅注入 key 时仍每次新建，无参骨架仍具名拒绝 ⇒
/// §324／§335／§336 的既有正对照**一条都不用改**。
/// 这也证伪了 §337 收尾写的「接进去会改变既有正对照」那个旧判断。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉命中复用（预置条目，
/// 不依赖写回）、T2 只钉前缀改写失效重建（验收 308）、
/// T3 只钉未命中写回；每条配成功路径正对照。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：<c>RunCoreAsync</c> 仍是具名拒绝，验收 307 的
/// 「清空缓存后重跑同一会话，**输出逐字节一致**」仍未落地；
/// 本片只收口「缓存可丢弃后能重建、前缀改写即失效」这一半。
/// ⚠️ §358 按实测更正：`RunCoreAsync` 已于 §339 接线；上游重放逐字节定理
/// （`request-reconstruction.spec.ts:821/856`）已由
/// `RequestReconstructionTests` 的 `:812/:1333/:1367/:1407` 全数收口。
/// 上面两行旧措辞保留作历史，不再作为余账依据。
/// <c>C026</c> 保持 <c>accepted</c>、不标 <c>resolved</c>。
/// </para>
/// </remarks>
public sealed class CachedSessionCreationTests
{
    [Fact]
    public async Task ACacheHitReturnsTheSamePreloadedHandle()
    {
        var key = Key();
        var cache = new InMemoryAgentSessionCache();
        var preloaded = new DshDerivedSession(key);
        cache.Store(key, preloaded);

        var agent = new DshAgent(key, cache);
        var created = await agent.CreateSessionAsync();

        // 正对照：真入口返回的是派生句柄，不是某个替身。
        Assert.IsType<DshDerivedSession>(created);

        // 本条**只钉命中复用**：预置的条目按引用返回，不新建。
        Assert.Same(preloaded, created);
    }

    [Fact]
    public async Task AForkedPrefixForcesARebuildThroughTheRealEntry()
    {
        var key = Key();
        var cache = new InMemoryAgentSessionCache();
        var agent = new DshAgent(key, cache);

        var first = Assert.IsType<DshDerivedSession>(await agent.CreateSessionAsync());

        // 日志前缀被改写：换 key 后必须未命中并重建（验收 308 不许尽力合并）。
        var forked = SessionCacheKey.Create("p2-forked", "1.28.0", "v4");
        agent.UpdateCacheKey(forked);

        var second = Assert.IsType<DshDerivedSession>(await agent.CreateSessionAsync());

        Assert.NotSame(first, second);
        Assert.Same(forked, second.Key);
        Assert.Equal("p2-forked", second.Key.PrefixHash);
    }

    [Fact]
    public async Task AMissIsStoredBackIntoTheCache()
    {
        var key = Key();
        var cache = new InMemoryAgentSessionCache();
        var agent = new DshAgent(key, cache);

        var created = await agent.CreateSessionAsync();

        // 正对照：真入口确实造出了派生句柄。
        Assert.IsType<DshDerivedSession>(created);

        // 本条**只钉写回**：未命中时新建的句柄必须进缓存，
        // 否则下一次创建永远命中不了（缓存形同虚设）。
        Assert.Same(created, cache.Get(key));
    }

    private static SessionCacheKey Key() =>
        SessionCacheKey.Create("p1", "1.28.0", "v4");
}
