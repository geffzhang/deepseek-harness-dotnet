namespace Dsh.Agent.Maf;

using Microsoft.Agents.AI;

/// <summary>
/// <c>C026</c> 的旁挂派生缓存：日志是唯一权威，<c>AgentSession</c> 只是派生物。
/// </summary>
/// <remarks>
/// <para>
/// 形状等价物：设计文档 <c>07-agent-runtime-maf.md</c> D2 的
/// <c>MafSessionStateStore.LoadOrCreateAsync(agent, key, ct)</c> 是异步落盘 store；
/// 本仓这一片只做**进程内**缓存，故用同步 <see cref="Get"/>／<see cref="Store"/>，
/// key 换成 <see cref="SessionCacheKey"/>（日志前缀哈希 ＋ MAF 包版本 ＋ schema 版本）。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：§338 起 <c>DshAgent.CreateSessionCoreAsync</c> 已接入本缓存
/// （命中复用／未命中写回），但设计成「**注入缓存才接线**」：
/// 仅注入 key 时仍每次新建，于是 §335 的「每次新建」正对照未改。
/// 验收 307「清空缓存后重跑同一会话，输出逐字节一致」里的
/// 「输出逐字节一致」需要 <c>RunCoreAsync</c>，仍未落地；
/// §337/§338 只收口「缓存可丢弃、可重建、前缀改写即失效」这一半。
/// </para>
/// </remarks>
public interface IAgentSessionCache
{
    /// <summary>按 key 取派生句柄；不存在或已失效时返回 <see langword="null"/>。</summary>
    AgentSession? Get(SessionCacheKey key);

    /// <summary>存一份派生句柄；同 key 覆盖。</summary>
    void Store(SessionCacheKey key, AgentSession session);

    /// <summary>清空全部派生句柄（缓存可丢弃，日志不受影响）。</summary>
    void Clear();
}

/// <summary><see cref="IAgentSessionCache"/> 的进程内实现。</summary>
/// <remarks>
/// <para>
/// ⚠️ **按 <c>key.Value</c> 分槽，再用 <see cref="SessionCacheKey.IsStaleFor"/> 作独立 oracle**：
/// <c>Value</c> 是三项用 <c>|</c> 拼出来的字符串，理论上存在分隔符歧义
/// （<c>("a|b","c","d")</c> 与 <c>("a","b|c","d")</c> 会拼成同一个字符串）。
/// 只比分槽字符串就会把两份不同 key 的缓存「尽力合并」——这正是
/// <c>C026.decision</c> 明令禁止的。所以命中之后必须再逐项比一次。
/// </para>
/// </remarks>
public sealed class InMemoryAgentSessionCache : IAgentSessionCache
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public AgentSession? Get(SessionCacheKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (_entries.TryGetValue(key.Value, out var entry)
            && !entry.Key.IsStaleFor(key))
        {
            return entry.Session;
        }

        return null;
    }

    /// <inheritdoc />
    public void Store(SessionCacheKey key, AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(session);

        _entries[key.Value] = new Entry(key, session);
    }

    /// <inheritdoc />
    public void Clear() => _entries.Clear();

    private sealed record Entry(SessionCacheKey Key, AgentSession Session);
}
