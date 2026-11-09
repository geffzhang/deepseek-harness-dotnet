namespace Dsh.Agent.Maf.Tests;

using System.Text.Json;
using Microsoft.Agents.AI;

/// <summary>
/// §336 —— <c>C026</c>：派生会话句柄序列化往返的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **探针先行（§305）**：临时探针把 <c>SerializeSessionCoreAsync</c> 换成返回
/// <c>{"probe":42}</c> 后实测 <c>agent.SerializeSessionAsync(session)</c> 返回的就是
/// core 产出的 <c>JsonElement</c> 原样（<c>Object</c>）—— MAF 1.28.0 公开入口
/// **不自动包装、不注入 StateBag**。所以「只写三键」是可钉的形状，
/// 不是我们猜出来的。探针跑完即删。
/// </para>
/// <para>
/// ⚠️ **判重**：既有 <c>MafBaselineTests</c> 只判 <c>CreateSessionAsync</c>／
/// <c>RunAsync</c>／<c>RunStreamingAsync</c> 三个公开入口的拒绝，
/// **没有**判过 Serialize/Deserialize；§335 的 <c>DerivedSessionTests</c> 也只判
/// 句柄创建。这两个真入口是第一次接线。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉端到端往返、T2 只钉序列化写出形状、
/// T3 只钉反序列化读入（用手工 JSON，不经过序列化），
/// 于是 M1（写错读回的 key）／M2（多写一个 StateBag 键）／M3（读入时塞状态）
/// 能各只红一条。每条配正对照。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：<c>RunCoreAsync</c> 仍是具名拒绝，
/// <c>IAgentSessionCache</c> 与验收 303 未落地；<c>C026</c> 保持 <c>accepted</c>。
/// </para>
/// </remarks>
public sealed class DerivedSessionSerializationTests
{
    [Fact]
    public async Task ASerializedDerivedSessionRoundTripsItsCacheKeyVerbatim()
    {
        var agent = Agent();
        var session = await agent.CreateSessionAsync();

        var json = await agent.SerializeSessionAsync(session);
        var back = Assert.IsType<DshDerivedSession>(
            await agent.DeserializeSessionAsync(json));

        // 正对照：序列化结果确实是一个 JSON 对象，不是空/默认值。
        Assert.Equal(JsonValueKind.Object, json.ValueKind);

        // 本条**只钉端到端往返**：key 的逐字形状与三项都原样回来。
        Assert.Equal("p1|1.28.0|v4", back.Key.Value);
        Assert.Equal("p1", back.Key.PrefixHash);
        Assert.Equal("1.28.0", back.Key.MafVersion);
        Assert.Equal("v4", back.Key.SchemaVersion);
    }

    [Fact]
    public async Task SerializationWritesOnlyTheCacheKeyAndNeverTheStateBag()
    {
        var agent = Agent();
        var session = Assert.IsType<DshDerivedSession>(await agent.CreateSessionAsync());

        // 先故意往 StateBag 塞一条：若序列化把权威状态带上，这里就会多一个键。
        session.StateBag.SetValue("authoritative", "leaked");
        Assert.Equal(1, session.StateBag.Count);

        var json = await agent.SerializeSessionAsync(session);

        // 本条**只钉写出形状**：恰好三键、顺序即契约、值逐字。
        Assert.Equal(JsonValueKind.Object, json.ValueKind);
        var names = json.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(["prefixHash", "mafVersion", "schemaVersion"], names);
        Assert.Equal("p1", json.GetProperty("prefixHash").GetString());
        Assert.Equal("1.28.0", json.GetProperty("mafVersion").GetString());
        Assert.Equal("v4", json.GetProperty("schemaVersion").GetString());
    }

    [Fact]
    public async Task DeserializationProducesAFreshDerivedHandleWithoutAuthoritativeState()
    {
        using var document = JsonDocument.Parse(
            """{"prefixHash":"p1","mafVersion":"1.28.0","schemaVersion":"v4"}""");

        // 手工 JSON ⇒ 本条**只钉读入**，不经序列化，于是 M1/M2 打不到它。
        var back = Assert.IsType<DshDerivedSession>(
            await Agent().DeserializeSessionAsync(document.RootElement));

        // 正对照：确实是 MAF 的 AgentSession，不是自造替身。
        Assert.IsAssignableFrom<AgentSession>(back);
        Assert.Equal(0, back.StateBag.Count);

        // 缓存失效语义跨反序列化保真；用 back 自己的三项作「不一律失效」正对照。
        Assert.True(back.Key.IsStaleFor(
            SessionCacheKey.Create("p2-forked", "1.28.0", "v4")));
        Assert.False(back.Key.IsStaleFor(SessionCacheKey.Create(
            back.Key.PrefixHash, back.Key.MafVersion, back.Key.SchemaVersion)));
    }

    private static DshAgent Agent() =>
        new(SessionCacheKey.Create("p1", "1.28.0", "v4"));
}
