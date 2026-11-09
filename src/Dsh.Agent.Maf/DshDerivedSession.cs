namespace Dsh.Agent.Maf;

using Microsoft.Agents.AI;

/// <summary>
/// <c>C026</c> 的派生会话句柄：只持有 <see cref="SessionCacheKey"/>，
/// **不持有任何权威会话状态**。
/// </summary>
/// <remarks>
/// <para>
/// dsh 的权威是追加事件日志；MAF 的 <c>AgentSession</c>（含
/// <see cref="AgentSession.StateBag"/>）只是按日志前缀哈希缓存出来的派生物。
/// 所以本类构造时**刻意不往 StateBag 写任何东西**：一旦把消息历史或回合状态塞进去，
/// 日志与缓存就会各说一套，而这类偏移在测试里通常全绿。
/// </para>
/// <para>
/// <see cref="Key"/> 是 §333 落下的缓存 key（日志前缀哈希 ＋ MAF 包版本 ＋ schema 版本）。
/// 前缀被改写或版本变化 ⇒ key 失效 ⇒ 丢弃重建，不做尽力合并。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：§336 起 <c>SerializeSessionCoreAsync</c>／
/// <c>DeserializeSessionCoreAsync</c> 已接线（只往返本句柄的 <see cref="Key"/>）；
/// §337 起 <c>IAgentSessionCache</c> 已落部件，但**尚未接入**
/// <c>CreateSessionCoreAsync</c>（接入会改变 §335 的「每次新建」正对照）；
/// <c>RunCoreAsync</c> 仍是具名拒绝，验收 303 的
/// 「清空缓存后重跑输出逐字节一致」仍未落地。
/// </para>
/// </remarks>
public sealed class DshDerivedSession(SessionCacheKey key) : AgentSession
{
    /// <summary>这份派生句柄对应的缓存 key。</summary>
    public SessionCacheKey Key { get; } = key;
}
