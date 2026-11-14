using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

namespace Dsh.Sdk;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:242` 的
/// `const rec = this.sessions.get(params.sessionId)` 那张「本服务拥有的会话表」。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **它是依赖倒置接缝，不是 `IAgent` 的替身。** 上游 `wait` 拿到 `rec` 之后还要
/// `agent.whenIdle()` 与 `subagents.waitForChildren`，那些仍是 `N016` 的 `gap`；
/// 本仓此刻只需要回答「这条 sessionId 在不在表里」，把「未知会话」这一格准入落到真入口。
/// 直接造一个完整 `IAgent` 测试替身（`Id`／`Options`／`Inbox`／`Status`／`Ctx`／
/// `Cancel`／`WhenIdleAsync`／维护任务…）是 §198 说的「补夹具」，刻意不做。
/// </para>
/// <para>
/// ⚠️ **【§416 时效标注】** 按 §337 保留上一段作历史：§415 已证伪
/// 「因此连 <c>agent/status</c> 通知桥都不能落」，§416 进一步把
/// <b>生产目录的真注册表在场档</b>在宿主真入口上闭合 ——
/// `test/Dsh.Sdk.Tests/SdkRegistryBackedDirectoryTests.cs` 五条判据用
/// 与 `Dsh.AgentLoop.Tests/AgentStubs.cs` 同形的轻量 `IAgent` 替身
/// 调 `AgentRegistry.Register`，逐格钉住 `Has` 确实读活表。
/// ⚠️ 本段禁的是 **`IAgent` 的生产替身**（给 `src` 造假实现），
/// 那条判据至今成立、没被推翻；被推翻的只是「测试侧也不能有轻量替身」这个推论。
/// 本片 `src` **行为 0 改动**。
/// </para>
/// <para>
/// ⚠️ **必填，没有默认值**（§396 的同一条纪律）：宿主由
/// <see cref="SdkServer.CreateHandlers(Dsh.Cordis.Context, ISdkImageStore?)"/>
/// 注入 <see cref="AgentRegistrySessionDirectory"/>；直接构造 handler 的低层缝
/// 必须显式给出目录，不让「缺省跳过」变成永久静默降级。
/// </para>
/// </remarks>
public interface ISdkSessionDirectory
{
    /// <summary>这条 SDK 会话 id 当前是否归本服务所有。</summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串。</param>
    /// <returns>在场返回 <see langword="true"/>；缺席返回 <see langword="false"/>。</returns>
    bool Has(string sessionId);
}

/// <summary>
/// 生产实现：把「拥有会话」这件事交给本仓已有的 <see cref="AgentRegistry"/>，
/// 而不是在 SDK 层再维护一张平行表（上游 `this.sessions` 里装的正是活着的
/// `AgentHandle`，`assertLiveAgent` 也查 `ctx.agents.get(...)`）。
/// </summary>
/// <remarks>
/// <para>
/// **服务表是活的**：每次 `Has` 当场 `Get`，不缓存 `AgentRegistry`；
/// 与 §396 的 `SdkLlmRouteValidator` 同一条理由（晚挂载的正对照才钉得住）。
/// `AgentRegistry` 缺席（宿主还没挂 agent-loop）时返回 `false`、不抛 —— 
/// 这正是上游「`sessions` Map 是空的」那个真实初始状态。
/// </para>
/// <para>
/// ⚠️ `SessionId` 是 brand 值类型，构造时不校验存在性；
/// `AgentRegistry.Get` 只按字典键查，不会因此创建任何东西。
/// </para>
/// </remarks>
public sealed class AgentRegistrySessionDirectory : ISdkSessionDirectory
{
    private readonly Context _ctx;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    public AgentRegistrySessionDirectory(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public bool Has(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?.Get(new SessionId(sessionId)) is not null;
    }
}
