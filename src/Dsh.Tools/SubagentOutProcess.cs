namespace Dsh.Tools;

/// <summary>
/// 跨进程后端的启动能力广告（上游 <c>subagent/src/out-of-process.ts</c> 的
/// <c>NO_START_CAPABILITIES</c>）：**什么都不能兑现**。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么四项全 false 而不是"运行时再拒绝"。</b> 另一个进程里的孩子无法兑现父端强制的
/// 启动特性（agentOptions/agentPreset/outputSchema/depthLimit），所以服务在 <c>start</c> 之前
/// 就拒绝需要这些特性的请求——绝不"先答应、再忽略"。广告与执行一致，模型不会以为设置了
/// 一个实际没生效的约束。
/// <para>
/// <b>形状差：<c>Object.isFrozen</c> 用 init-only 属性表达。</b> 上游冻结一个对象让运行期改不了；
/// 本仓用不可变 record（属性只有 <c>init</c> 访问器）在**编译期**挡住改写，比运行时冻结更早发现。
/// 共享实例用 <see cref="Shared"/>，不每次 new 一个等价物。
/// </para>
/// </remarks>
public sealed record NoStartCapabilities
{
    /// <summary>共享的不可变实例。</summary>
    public static NoStartCapabilities Shared { get; } = new();

    /// <summary>不能接受调用方指定的 agent 选项。</summary>
    public bool AgentOptions { get; init; }

    /// <summary>不能接受调用方指定的 agent preset。</summary>
    public bool AgentPreset { get; init; }

    /// <summary>不能兑现输出 schema。</summary>
    public bool OutputSchema { get; init; }

    /// <summary>不能兑现深度上限。</summary>
    public bool DepthLimit { get; init; }
}

/// <summary>跨进程后端的纯校验辅助（上游 <c>assertPositiveFinite</c>）。</summary>
public static class SubagentOutProcess
{
    /// <summary>
    /// 断言一个配置的时序界限是正数有限值（它约束 teardown/shutdown 等待；零、负数或 NaN
    /// 会跳过或卡住等待）。
    /// </summary>
    /// <param name="prefix">消费方的诊断前缀（如 <c>subagent-acp</c>）。</param>
    /// <param name="name">配置字段名，用于诊断。</param>
    /// <param name="value">配置值。</param>
    /// <exception cref="ArgumentException">值不是正数有限数。</exception>
    public static void AssertPositiveFinite(string prefix, string name, double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentException($"{prefix}: {name} must be a positive finite number");
        }
    }
}
