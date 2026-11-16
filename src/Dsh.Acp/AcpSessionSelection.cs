namespace Dsh.Acp;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 恢复一个 ACP 会话时该选哪条路由（上游 <c>session.ts</c> 的 <c>selectionFor</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（按纯函数面切格，不按类切格）：</b> 上游
/// <c>packages/acp/acp/src/session.ts</c> 共 566 行，主体是 <c>AcpSession</c> 类
/// （prompt 准入／回合结算／取消／teardown），依赖 cordis／agent／mcp-client／
/// token-meter 四个包叠加。本片只落其中**零依赖的那个纯函数**——
/// 从已落盘的请求头恢复路由。其余余账如实写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游
/// <c>selectionFor</c> 的入参是**结构化子集**（只要 <c>config</c> 上的
/// provider／model／reasoningEffort 与 <c>adapterDefaults.reasoningEffort</c>），
/// 而调用点传的是整个 <c>agent.session.requestHeader()</c>。本仓取
/// <see cref="EpochHeader"/> 全形——它的 <see cref="EpochHeader.Config"/> 就是
/// <see cref="LlmCallConfig"/>、<see cref="EpochHeader.AdapterDefaults"/> 就是
/// <see cref="LlmCallConfigAdapterDefaults"/>，两者的字段与上游逐个对应，
/// 因此本仓这条纯函数与上游**观察面完全一致**，不另造 DTO。
/// </para>
/// <para>
/// <b>⚠️ 上游 <c>reasoningEffort</c> 的三态是「缺席／有值」两态加一个适配器物化标记：</b>
/// 上游 <c>adapterDefaults.reasoningEffort</c> 的类型是
/// <c>{ reasoningEffort?: true }</c>——值只能是真，<c>false</c> 不是合法值。
/// 本仓 <see cref="LlmCallConfigAdapterDefaults.ReasoningEffort"/> 是
/// <see cref="bool"/>，但语义上仍然只会是"真"或"缺席"（见
/// <see cref="SessionRequestHeader.CanonicalHeader"/>：两项皆假的默认值对象会被
/// 规范化成缺席），所以 <c>=== true</c> 这一门在本仓就是
/// <c>AdapterDefaults?.ReasoningEffort == true</c>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里
/// <c>selectionFor</c>／<c>AcpSession</c>／<c>fallbackSelection</c> 零引用；
/// §432–§440 的 ACP 面分别是 update 投影／content 准入／图片持久化／
/// model 配置投影／model 变更面／回合覆盖／会话列表游标，均非同一观察点。
/// </para>
/// </remarks>
public static class AcpSessionSelection
{
    /// <summary>
    /// 从已落盘的请求头恢复路由，退回部署配置兜底（上游 <c>selectionFor</c>）。
    /// </summary>
    /// <param name="logged">
    /// 已落盘的最新请求头（上游 <c>agent.session.requestHeader()</c>）；
    /// <see langword="null"/> 表示日志里还没有任何请求头。
    /// </param>
    /// <param name="fallback">部署配置的兜底路由；可为 <see langword="null"/>。</param>
    /// <returns>该用的路由；<see langword="null"/> 表示两者都没有。</returns>
    /// <remarks>
    /// <para>
    /// 上游是三态：
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// 日志里**没有**请求头 ⇒ 整条退回部署配置（连 provider／model 都不从日志取）。
    /// </description></item>
    /// <item><description>
    /// 日志里有请求头、且 <c>config.reasoningEffort</c> 缺席 ⇒ 恢复 provider／
    /// model，<b>不带</b>推理强度（让所选模型走它自己的默认行为）。
    /// </description></item>
    /// <item><description>
    /// 日志里的推理强度是**适配器物化**的（<c>adapterDefaults.reasoningEffort === true</c>）
    /// ⇒ 同样不带：那档强度属于日志里那次调用的适配器默认值，不是用户选的，
    /// 恢复成"用户选的低档"是编造出一档不存在的选择。
    /// </description></item>
    /// <item><description>
    /// 其余 ⇒ 恢复 provider／model，并把日志里的推理强度原样带回来。
    /// </description></item>
    /// </list>
    /// </remarks>
    public static ModelSelection? Restore(EpochHeader? logged, ModelSelection? fallback)
    {
        if (logged is null)
        {
            return fallback;
        }

        var config = logged.Config;
        var materialized = logged.AdapterDefaults?.ReasoningEffort == true;
        return new ModelSelection
        {
            Provider = config.Provider,
            Model = config.Model,
            ReasoningEffort = config.ReasoningEffort is { } effort && !materialized
                ? effort
                : null,
        };
    }
}
