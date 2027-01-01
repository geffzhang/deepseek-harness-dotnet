namespace Dsh.Tools;

using System.Diagnostics;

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

/// <summary>
/// 跨进程后端的纯校验辅助（上游 <c>out-of-process.ts</c> 的 <c>assertPositiveFinite</c> 与
/// <c>assertUsableCwd</c>＋<c>isEnterableDirectory</c>）。
/// </summary>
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

    /// <summary>
    /// 断言 <paramref name="cwd"/> 真能容纳孩子：绝对（它兼作孩子的工作区身份；相对路径会被
    /// 重新锚到服务进程的启动目录）且是可进入的现存目录（在进程边界之前失败，而不是落成
    /// 一条含混的 spawn ENOENT）。校验通过时原样返回 <paramref name="cwd"/>。
    /// </summary>
    /// <param name="prefix">消费方的诊断前缀。</param>
    /// <param name="label">是哪一路供给的值，用于诊断。</param>
    /// <param name="cwd">候选工作目录。</param>
    /// <returns>校验后的 <paramref name="cwd"/>。</returns>
    /// <exception cref="ArgumentException">cwd 不是绝对路径，或不是可进入的现存目录。</exception>
    /// <remarks>
    /// <b>形状差：上游的搜索权限探测（<c>accessSync(X_OK)</c>）在 Windows 无对应物。</b>
    /// 上游用 <c>statSync().isDirectory() ＋ accessSync(X_OK)</c>——mode 600 的目录
    /// <c>isDirectory()</c> 为真但 spawn 会 EACCES；C# 的 <see cref="Directory.Exists"/>
    /// 只回答"存在且是目录"，进入权限由 spawn 自己去撞。判据钉两支文案。
    /// </remarks>
    public static string AssertUsableCwd(string prefix, string label, string cwd)
    {
        if (!Path.IsPathFullyQualified(cwd))
        {
            throw new ArgumentException($"{prefix}: {label} must be an absolute path: {cwd}");
        }

        if (!IsEnterableDirectory(cwd))
        {
            throw new ArgumentException($"{prefix}: {label} is not an accessible directory: {cwd}");
        }

        return cwd;
    }

    /// <summary>路径是否指向一个存在的目录。抛出的都只是文件系统访问错误（ENOENT/EACCES/…），一律视为不可用。</summary>
    private static bool IsEnterableDirectory(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
