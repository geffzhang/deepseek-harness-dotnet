namespace Dsh.Agent.Maf.Tests;

/// <summary>
/// §333 —— 差异账 <c>C026</c>：派生缓存 key 的形状与失效三条判据
/// （验收 <c>03-acceptance.md:304</c>「前缀改写后缓存必须失效重建，不得合并」）。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：全仓 <c>src/</c>／<c>test/</c> 里没有
/// <c>SessionCacheKey</c>／<c>IsStaleFor</c>／<c>PrefixHash</c> 的任何实现或判据；
/// <c>C026.test</c> 规划的正是 <c>SessionCacheKeyTests.cs</c>（另一半
/// <c>SingleWriterProjectionTests.cs</c> 仍停在规划）。
/// 验收 303「清空缓存后重跑输出逐字节一致」需要完整 <c>IAgentSessionCache</c>，
/// 本片**不假装**它已实现。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉线上形状（逐字）、
/// T2 只钉前缀改写（四档逐位）、T3 只钉两个版本档（三档逐位）；
/// 每条都配「完全相等 ⇒ 不失效」的正对照，不把「一律返回 true」当判据。
/// </para>
/// <para>
/// ⚠️ 这是 **key 层的契约判据（单元）**：<c>IAgentSessionCache</c> 真入口、
/// 三个 session <c>*Core</c> 与会话侧单写者投影仍未落地，如实记余账。
/// <c>C026</c> 保持 <c>accepted</c>，不标 <c>resolved</c>。
/// </para>
/// </remarks>
public sealed class SessionCacheKeyTests
{
    private const string Maf = "1.28.0";
    private const string Schema = "v4";

    [Fact]
    public void AKeyCarriesThePrefixHashAndBothVersionsVerbatim()
    {
        var key = SessionCacheKey.Create("p1", Maf, Schema);

        // 本条**只钉线上形状**：期望值逐字抄三项，不用常量自证；
        // 顺序也是判据（前缀在前、版本在后）。
        Assert.Equal("p1|1.28.0|v4", key.Value);
        Assert.Equal("p1", key.PrefixHash);
        Assert.Equal("1.28.0", key.MafVersion);
        Assert.Equal("v4", key.SchemaVersion);
    }

    [Fact]
    public void AForkedPrefixAlwaysInvalidatesTheKey()
    {
        var stored = SessionCacheKey.Create("p1", Maf, Schema);

        // 四档属性组合：同前缀 / fork / 迁移 / 再改回原前缀。
        // 最后一档是正对照：只认完全相等，不是「见过一次改写就永远失效」。
        var prefixes = new[] { "p1", "p2-forked", "p3-migrated", "p1" };
        var stale = prefixes
            .Select(prefix => stored.IsStaleFor(SessionCacheKey.Create(prefix, Maf, Schema)))
            .ToArray();

        // 本条**只钉前缀改写**：逐位相等，不许「结构相近就尽力合并」。
        Assert.Equal([false, true, true, false], stale);
    }

    [Fact]
    public void EitherVersionChangeInvalidatesTheKey()
    {
        var stored = SessionCacheKey.Create("p1", Maf, Schema);

        // 三档：全同 / MAF 包版本变 / schema 版本变。第一档是正对照。
        var candidates = new[]
        {
            SessionCacheKey.Create("p1", "1.28.0", "v4"),
            SessionCacheKey.Create("p1", "1.29.0", "v4"),
            SessionCacheKey.Create("p1", "1.28.0", "v5"),
        };
        var stale = candidates.Select(candidate => stored.IsStaleFor(candidate)).ToArray();

        // 本条**只钉两个版本档**：升级 MAF 或换 schema 都必须丢弃重建。
        Assert.Equal([false, true, true], stale);
    }
}
