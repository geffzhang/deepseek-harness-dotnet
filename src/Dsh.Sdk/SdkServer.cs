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
    /// <param name="imageStore">可选的图片准入存储；不给时内联图片按上游 `:364` 显式拒绝。</param>
    /// <returns>已接好真实路由校验器与真实会话目录的 handler。</returns>
    public static ISdkRequestHandlers CreateHandlers(Context ctx, ISdkImageStore? imageStore = null) =>
        new SdkInitializeHandler(
            new SdkLlmRouteValidator(ctx),
            new AgentRegistrySessionDirectory(ctx),
            new AgentRegistryWorkingDirectoryReader(ctx),
            imageStore);
}
