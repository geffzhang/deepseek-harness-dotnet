namespace Dsh.Agent.Maf;

/// <summary>
/// <c>C026</c> 的派生缓存 key：dsh 日志前缀哈希 ＋ MAF 包版本 ＋ schema 版本。
/// </summary>
/// <remarks>
/// <para>
/// <b>日志是唯一权威，<c>AgentSession</c> 只是按日志前缀哈希缓存的派生物。</b>
/// 前缀被改写（fork／修复／迁移）或版本变化即**丢弃重建**，不做尽力合并：
/// 把两份前缀不同的缓存合并，等于让日志与缓存各说一套。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：§337 起 <c>IAgentSessionCache</c> 已落地，
/// 本类是它的准入 key（<c>IsStaleFor</c> 作独立 oracle，不许尽力合并）；
/// §338 起 <c>DshAgent.CreateSessionCoreAsync</c> 在注入缓存后也会用它
/// 判命中／失效（<c>UpdateCacheKey</c> 换 key 即自然失效）；
/// <c>RunCoreAsync</c> 仍是具名拒绝，会话侧
/// <c>SingleWriterProjectionTests.cs</c> 仍规划。
/// 本片（§333）只落 key 的**形状与失效判据**。
/// <paramref name="prefixHash"/> 由 <c>Dsh.Session</c> 侧算好后传入，
/// 本类**不引用** <c>Dsh.Session</c>（不给外壳新增跨工程依赖）。
/// </para>
/// <para>
/// <see cref="Value"/> 是给持久化与诊断看的逐字形状；
/// <see cref="IsStaleFor"/> 是准入判定，故意逐项比较而不是复用
/// <c>record</c> 的 <c>Equals</c> —— 三项各自失效都要能被单独观察、
/// 单独变异，合并成一个布尔会让「哪一项没生效」查不出来。
/// </para>
/// </remarks>
public sealed record SessionCacheKey(
    string PrefixHash,
    string MafVersion,
    string SchemaVersion)
{
    /// <summary>三项用 <c>|</c> 拼成的逐字形状，顺序即契约。</summary>
    public string Value => $"{PrefixHash}|{MafVersion}|{SchemaVersion}";

    /// <summary>存储的 key 相对当前 key 是否已经失效（应丢弃重建）。</summary>
    public bool IsStaleFor(SessionCacheKey current) =>
        !string.Equals(PrefixHash, current.PrefixHash, StringComparison.Ordinal)
        || !string.Equals(MafVersion, current.MafVersion, StringComparison.Ordinal)
        || !string.Equals(SchemaVersion, current.SchemaVersion, StringComparison.Ordinal);

    /// <summary>造一份 key；三项都不许是空串，空串会让「缺了一项」看起来像合法值。</summary>
    public static SessionCacheKey Create(
        string prefixHash,
        string mafVersion,
        string schemaVersion)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefixHash);
        ArgumentException.ThrowIfNullOrEmpty(mafVersion);
        ArgumentException.ThrowIfNullOrEmpty(schemaVersion);
        return new SessionCacheKey(prefixHash, mafVersion, schemaVersion);
    }
}
