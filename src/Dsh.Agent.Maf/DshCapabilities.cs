namespace Dsh.Agent.Maf;

/// <summary>B3.5 车道：<c>jit</c>（动态代码可用）与 <c>aot</c>（源生成、无动态代码）。</summary>
/// <remarks>
/// 照参考 A 的 <c>MafCapabilities</c> 形状自建，只借「两条车道」这个判断，
/// 不借它的 <c>GatewayRuntimeState</c> 与本仓工程基线无关的状态机。
/// </remarks>
public enum DshRuntimeLane
{
    /// <summary>JIT 车道。</summary>
    Jit,

    /// <summary>AOT 车道。</summary>
    Aot,
}

/// <summary>能力矩阵里逐格声明的能力项。</summary>
/// <remarks>
/// ⚠️ 这是**车道准入声明**，不是「部件已交付」的清单：B3.5 的
/// 三幕剧编排／<c>MafTelemetrySink</c>／<c>AIAgentBuilder</c> 等仍在余账里
/// （§337 的 <c>IAgentSessionCache</c> 已落部件，但声明仍不等于交付）。
/// 声明的意义是「这条车道允许不允许」，交付状态另由差异账管。
/// </remarks>
public enum DshCapability
{
    /// <summary>真增量流式响应（<c>C029</c>）。</summary>
    StreamingResponses,

    /// <summary>派生会话缓存（<c>C026</c>）。</summary>
    DerivedSessionCache,

    /// <summary>三幕剧工具编排（<c>C030</c>）。</summary>
    ToolOrchestration,

    /// <summary>遥测旁带（<c>D4</c>）。</summary>
    TelemetrySideband,

    /// <summary>自定义 <c>AIContent</c> 内容块（<c>N006</c>）。</summary>
    CustomContent,

    /// <summary>模块级热替换（<c>C020</c>）。</summary>
    ModuleHmr,
}

/// <summary>
/// 车道能力矩阵与准入闸门（验收 <c>03-acceptance.md:305</c>：<c>aot</c> 仅缺模块级 HMR）。
/// </summary>
/// <remarks>
/// <para>
/// 参考 A 的 <c>EnsureSupported</c> 是空实现（<c>_ = runtimeState;</c>），
/// 只证明两条车道都不抛。本仓要的是**会红的准入**：<c>aot + ModuleHmr</c>
/// 必须显式拒绝并点名车道与能力，不能静默放行。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：<c>jit + ModuleHmr</c> 在这里标为「车道准入通过」，
/// 只表示 JIT 车道具备动态代码这一前提；**不等于**本仓已实现上游
/// <c>dsh-hmr</c> 那种模块级热替换 —— <c>C020</c> 仍是 <c>gap</c>，
/// 本仓只提供配置级热重载与插件重建（上游 config-only 模式）。
/// 不照抄 A 的 <c>jit</c> 声明去假装功能已交付。
/// </para>
/// <para>
/// 未知车道／未知能力一律返回 <see langword="false"/>：能力矩阵是封闭词表，
/// 强转出来的枚举值若被静默当成「支持」，准入闸门就形同虚设。
/// </para>
/// </remarks>
public static class DshCapabilities
{
    /// <summary>封闭的车道词表，顺序也是判据（<c>jit</c> 在前）。</summary>
    public static IReadOnlyList<DshRuntimeLane> Lanes { get; } =
        [DshRuntimeLane.Jit, DshRuntimeLane.Aot];

    /// <summary>封闭的能力词表，顺序也是判据。</summary>
    public static IReadOnlyList<DshCapability> Capabilities { get; } =
    [
        DshCapability.StreamingResponses,
        DshCapability.DerivedSessionCache,
        DshCapability.ToolOrchestration,
        DshCapability.TelemetrySideband,
        DshCapability.CustomContent,
        DshCapability.ModuleHmr,
    ];

    /// <summary>这条车道是否声明了这项能力。</summary>
    public static bool Supports(DshRuntimeLane lane, DshCapability capability)
    {
        if (!IsKnownLane(lane) || !IsKnownCapability(capability))
        {
            return false;
        }

        // aot 唯一缺的一格：模块级 HMR（C020）。其余能力两条车道都声明支持。
        return capability != DshCapability.ModuleHmr || lane == DshRuntimeLane.Jit;
    }

    /// <summary>准入闸门：不支持就抛，并点名车道与能力，不静默放行。</summary>
    /// <exception cref="NotSupportedException"><paramref name="lane"/> 不支持 <paramref name="capability"/>。</exception>
    public static void EnsureSupported(DshRuntimeLane lane, DshCapability capability)
    {
        if (!Supports(lane, capability))
        {
            throw new NotSupportedException(
                $"DshCapabilities: lane '{lane}' does not support capability '{capability}'. "
                + "Module-level HMR is declared only on the jit lane; C020 remains a real gap.");
        }
    }

    private static bool IsKnownLane(DshRuntimeLane lane) =>
        lane is DshRuntimeLane.Jit or DshRuntimeLane.Aot;

    private static bool IsKnownCapability(DshCapability capability) => capability is
        DshCapability.StreamingResponses or
        DshCapability.DerivedSessionCache or
        DshCapability.ToolOrchestration or
        DshCapability.TelemetrySideband or
        DshCapability.CustomContent or
        DshCapability.ModuleHmr;
}
