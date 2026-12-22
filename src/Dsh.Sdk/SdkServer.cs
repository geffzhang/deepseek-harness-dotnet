using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk;

/// <summary>
/// SDK 服务层的**宿主装配根**：对应上游 `new HarnessSdkJsonRpcServer(ctx, transport)`
/// 里「把一个挂载上下文变成一组可分发 handler」那一步。
/// </summary>
/// <remarks>
/// <para>
/// §395 的 <see cref="ISdkRouteValidator"/> 是可选注入、缺省跳过的过渡落点；§396 把校验器
/// 改成**必需**，并由这里给出唯一的真实装配：<see cref="SdkLlmRouteValidator"/> 读
/// `llm` 服务、<see cref="SdkInitializeHandler"/> 消费它。判据里的 recording 替身仍可直接
/// 构造 handler（那是线边界判据的注入缝），但宿主路径不可能再静默跳过路由校验。
/// </para>
/// <para>
/// ⚠️ 本片只装配 handler，**不装配 transport、生命周期订阅与完整的会话表**：上游构造函数还订阅
/// 5 条事件、持有 `sessions`、`subagents` 与 working-directory 服务，那些仍是 `N016` 的
/// `gap`。所以这里返回的是 <see cref="ISdkRequestHandlers"/>，不是一个假的 server 类。
/// </para>
/// <para>
/// ⚠️ **【§415 时效标注】** 按 §337 保留上一段作历史：§411／§412／§415 已用
/// <b>独立生命周期入口</b>逐条挂上 5 条订阅里的第 1／4／3 条
/// （<c>session/event</c> → <c>session.event</c>、<c>session/created</c> →
/// <c>subagent.started</c>、<c>agent/status</c> → <c>session.status</c>）。
/// 仍是 <c>N016</c> <c>gap</c> 的是第 2／5 条（<c>agent/error</c> 清
/// <c>record.failure</c>、<c>subagent/end</c> → <c>subagent.finished</c>）、
/// <c>sessions</c>／<c>subagents</c> 表本体与六个 handler 的业务实现。
/// <c>CreateHandlers</c> <b>至今不持有 transport</b>，这一点没变。
/// </para>
/// <para>
/// ⚠️ **【§400】会话目录这一格不再是空的**：`wait` 的「unknown SDK session」准入需要一张
/// 「本服务拥有的会话」表，本仓不另造平行表，而是注入
/// <see cref="AgentRegistrySessionDirectory"/> 读已有的 `agents` 服务
/// （上游 `assertLiveAgent` 查的也是 `ctx.agents.get(...)`）。
/// 它只回答「在不在表里」，`whenIdle`／`subagents.waitForChildren` 与六个 handler 的
/// 业务实现仍是 `N016` 的 `gap`。形状差见 `N021`。
/// </para>
/// </remarks>
public static class SdkServer
{
    /// <summary>把一个挂载上下文装配成一组可交给帧层分发器的 handler。</summary>
    /// <param name="ctx">能读到 `llm` 与 `agents` 服务的上下文。</param>
    /// <param name="imageStore">显式图片准入存储；省略时读 Context 上的服务。</param>
    /// <returns>已接好真实路由校验器与真实会话目录的 handler。</returns>
    public static ISdkRequestHandlers CreateHandlers(Context ctx, ISdkImageStore? imageStore = null) =>
        new SdkInitializeHandler(
            new SdkLlmRouteValidator(ctx),
            new AgentRegistrySessionDirectory(ctx),
            new AgentRegistryWorkingDirectoryReader(ctx),
            ResolveImageStore(ctx, imageStore),
            new AgentRegistryWorkingDirectoryWriter(ctx),
            new AgentRegistrySessionOpener(ctx),
            ctx.Get<ISubagentWaiter>(SubagentWaiter.ServiceName, strict: false),
            SdkSessionCoordinator.Attach(ctx),
            new AgentRegistrySessionCreator(ctx),
            new AgentRegistrySubagentDrainer(ctx));

    /// <summary>显式 store 优先；没有则读 Context 服务，都没有才让内联图片按上游 `:364` 拒绝。</summary>
    public static ISdkImageStore? ResolveImageStore(
        Context ctx,
        ISdkImageStore? explicitStore = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return explicitStore ?? ctx.Get<ISdkImageStore>(SdkDirectoryImageStore.ServiceName, strict: false);
    }

    /// <summary>把 <c>subagent/end</c> → <c>subagent.finished</c> 桥挂到宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    /// <param name="sink">必填通知出口。</param>
    /// <param name="maxTokensAsSuccess">max-tokens 是否算成功。</param>
    /// <returns>可卸载的 effect 句柄。</returns>
    public static IEffectHandle MountSubagentFinishedBridge(
        Context ctx, ISdkNotificationSink sink, bool maxTokensAsSuccess = false) =>
        SdkSubagentFinishedBridge.Mount(ctx, sink, maxTokensAsSuccess);

    /// <summary>
    /// 【§411】把 <c>session/event</c> 通知桥挂到宿主上下文，返回可卸载的句柄。
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ **刻意不给 <see cref="CreateHandlers(Context, ISdkImageStore?)"/> 加 transport 参数**：
    /// 上游构造函数是 <c>ctx + transport</c> 一起拿，但本仓的请求分发面已经稳定，
    /// 给装配根改签名会牵动既有 10 部变异脚本的 <c>HOST_WIRING</c> 锚点；
    /// 通知订阅是**独立的生命周期能力**，用独立入口更贴近「一次挂载、一次卸载」。
    /// </para>
    /// <para>
    /// <paramref name="sink"/> 是**必填**的（§396）：宿主必须显式决定通知往哪写，
    /// 不接受「没给就静默丢」。生产实现是 <see cref="JsonRpcNotificationSink"/>。
    /// 上游构造函数订阅 5 条事件，本片只落 1 条，形状差见 <c>N028</c>。
    /// </para>
    /// </remarks>
    /// <param name="ctx">会话存储所在的宿主上下文。</param>
    /// <param name="sink">必填的通知出口。</param>
    /// <returns>监听器 effect 句柄；dispose 后不再发通知。</returns>
    public static IEffectHandle MountEventBridge(Context ctx, ISdkNotificationSink sink) =>
        SdkEventBridge.Mount(ctx, sink);

    /// <summary>
    /// 【§412】把 <c>session/created → subagent.started</c> 通知桥挂到宿主上下文。
    /// </summary>
    /// <remarks>
    /// ⚠️ 与 §411 的 <see cref="MountEventBridge(Context, ISdkNotificationSink)"/>
    /// 一样是**独立入口**：上游构造函数订阅 5 条事件，本仓按片逐条挂，
    /// 不给请求分发面或已有桥改签名。接缝必填，形状差见 <c>N028</c>【§412 复核】。
    /// </remarks>
    /// <param name="ctx">会话存储所在的宿主上下文。</param>
    /// <param name="sink">必填的通知出口。</param>
    /// <returns>监听器 effect 句柄。</returns>
    public static IEffectHandle MountSubagentStartedBridge(Context ctx, ISdkNotificationSink sink) =>
        SdkSubagentStartedBridge.Mount(ctx, sink);

    /// <summary>
    /// 【§415】把 <c>agent/status → session.status</c> 通知桥挂到宿主上下文。
    /// </summary>
    /// <remarks>
    /// ⚠️ 与 §411／§412 一样是**独立入口**：上游构造函数订阅 5 条事件，本仓按片逐条挂，
    /// 不给请求分发面或已有桥改签名。接缝必填，形状差见 <c>N028</c>【§415 复核】。
    /// 事件源是 <c>Dsh.AgentLoop</c> 的 <c>AgentEvents.EmitStatus</c>（自 §400 起已有工程引用），
    /// 不新增工程引用、不落 <c>IAgent</c> 的生产替身。
    /// </remarks>
    /// <param name="ctx">代理事件所在的宿主上下文。</param>
    /// <param name="sink">必填的通知出口。</param>
    /// <returns>监听器 effect 句柄。</returns>
    public static IEffectHandle MountSessionStatusBridge(Context ctx, ISdkNotificationSink sink) =>
        SdkSessionStatusBridge.Mount(ctx, sink);
}
