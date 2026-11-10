namespace Dsh.Agent.Maf.Tests;

using Microsoft.Agents.AI;

/// <summary>
/// §359 —— <c>SessionCacheKeyFactory</c> 的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：`SessionCacheKeyTests` 判的是 key 记录本身的 `IsStaleFor` 与
/// `Value` 形状（三项全由测试手填）；`CachedSessionCreationTests` 判缓存命中；
/// **`src/` 里没有生产侧拼装入口** —— 本片第一次落并判它。
/// </para>
/// <para>
/// ⚠️ 三条按字段严格拆开：T1 只钉 `MafVersion`（独立 oracle = 程序集版本）、
/// T2 只钉 `SchemaVersion` 常量、T3 只钉 `PrefixHash` 原样传递；
/// 每条配「换一个 prefix」的正对照，证明另外两格没跟着漂。
/// </para>
/// </remarks>
public sealed class SessionCacheKeyFactoryTests
{
    [Fact]
    public void TheMafVersionComesFromTheLoadedAssembly()
    {
        var key = SessionCacheKeyFactory.Create("p1");

        // 本条**只钉**版本来源：逐字等于独立 oracle，不是硬编码常量。
        var expected = typeof(AIAgent).Assembly.GetName().Version!.ToString(3);
        Assert.Equal(expected, key.MafVersion);
        Assert.Equal(3, key.MafVersion.Split('.').Length);

        // 正对照：换 prefix，版本不变（不是把整个 key 缓存成一份）。
        Assert.Equal(expected, SessionCacheKeyFactory.Create("p2").MafVersion);
    }

    [Fact]
    public void TheSchemaVersionIsThePinnedContract()
    {
        var key = SessionCacheKeyFactory.Create("p1");

        // 本条**只钉** schema 版本：与序列化契约里的 v4 同源。
        Assert.Equal("v4", key.SchemaVersion);
        Assert.Equal("v4", SessionCacheKeyFactory.SchemaVersion);

        // 正对照：换 prefix，schema 版本不变。
        Assert.Equal("v4", SessionCacheKeyFactory.Create("p2").SchemaVersion);
    }

    [Fact]
    public void ThePrefixHashIsPassedThroughVerbatim()
    {
        var first = SessionCacheKeyFactory.Create("p1");
        var second = SessionCacheKeyFactory.Create("p2-forked");

        // 本条**只钉**前缀：原样进字段，也原样进 Value 的第一段。
        Assert.Equal("p1", first.PrefixHash);
        Assert.StartsWith("p1|", first.Value);
        Assert.Equal("p2-forked", second.PrefixHash);

        // 正对照：前缀改写即失效重建（C026 不做尽力合并），且另两项不跟着变。
        Assert.True(first.IsStaleFor(second));
        Assert.Equal(first.MafVersion, second.MafVersion);
        Assert.Equal(first.SchemaVersion, second.SchemaVersion);
    }
}
