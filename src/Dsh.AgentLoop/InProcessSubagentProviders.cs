namespace Dsh.AgentLoop;

using Dsh.Cordis;

/// <summary>
/// 进程内 fork 子代理 provider（上游 <c>packages/subagent/subagent-fork-in-process</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 每个子代理都作为进程内子代理启动，并以父会话日志中「已完成回合」的连续前缀作为种子：
/// 子会话因此继承父对话上下文，而不是从空会话开始。种子在最后一次 <c>turn/end</c> 处截断——
/// 当前正在进行的工具调用回合不平衡，不能作为合法子会话重放。
/// </para>
/// <para>
/// 上游模块导出形状为 <c>name = 'subagent-fork-in-process'</c>、<c>inject = ['subagents']</c>、
/// <c>apply(ctx, config)</c> 与默认 <c>providerName = 'fork'</c>；本仓以
/// <see cref="Install"/> 表达同一注册后果，注册句柄随调用方 fiber 一起卸载。
/// </para>
/// </remarks>
public sealed class ForkInProcessProvider : ISubagentProvider
{
    /// <summary>上游模块名（命名空间插件导出形状的一半）。</summary>
    public const string ModuleName = "subagent-fork-in-process";

    /// <summary>缺省注册名 <c>fork</c>。</summary>
    public const string DefaultProviderName = ForkInProcessPolicy.DefaultProviderName;

    /// <summary>以可选覆盖名构造 provider。</summary>
    public ForkInProcessProvider(string? providerName = null)
    {
        Name = ForkInProcessPolicy.ResolveProviderName(providerName);
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public SubagentCapabilities Capabilities => ForkInProcessPolicy.Capabilities;

    /// <inheritdoc />
    public bool InheritsParentContext => ForkInProcessPolicy.InheritsParentContext;

    /// <inheritdoc />
    public bool IsInProcess => true;

    /// <inheritdoc />
    public bool StartsExternalRuns => false;

    /// <summary>
    /// 捕获父会话的已完成回合前缀作为唯一一次创建种子（对齐上游
    /// <c>prepareContinuable</c>：种子只在首次创建时取一次，之后成为子会话自己的耐久记录）。
    /// </summary>
    public ValueTask<SubagentContinuableSpec> PrepareContinuableAsync(SubagentContinuableCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Parent);
        var seed = ForkInProcessPolicy.CompletedTurnPrefix(request.Parent.Session.SnapshotEvents());
        return ValueTask.FromResult(new SubagentContinuableSpec(seed.Count > 0 ? seed : null));
    }

    /// <summary>把本 provider 注册进运行时；释放返回句柄即注销。</summary>
    public static IEffectHandle Install(ISubagentProviderRuntime runtime, string? providerName = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return runtime.RegisterProvider(new ForkInProcessProvider(providerName));
    }
}

/// <summary>
/// 进程内 spawn 子代理 provider（上游 <c>packages/subagent/subagent-spawn-in-process</c>）。
/// </summary>
/// <remarks>
/// 每个子代理都在同一上下文上作为全新子代理启动：自己的会话、自己的系统提示词、零父上下文。
/// 它声明支持全部启动期能力（独立 preset、agent options、结构化输出、深度限制），
/// 且从不贡献种子。
/// </remarks>
public sealed class SpawnInProcessProvider : ISubagentProvider
{
    /// <summary>上游模块名。</summary>
    public const string ModuleName = "subagent-spawn-in-process";

    /// <summary>缺省注册名 <c>spawn</c>。</summary>
    public const string DefaultProviderName = SpawnInProcessPolicy.DefaultProviderName;

    /// <summary>以可选覆盖名构造 provider。</summary>
    public SpawnInProcessProvider(string? providerName = null)
    {
        Name = SpawnInProcessPolicy.ResolveProviderName(providerName);
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public SubagentCapabilities Capabilities => SpawnInProcessPolicy.Capabilities;

    /// <inheritdoc />
    public bool InheritsParentContext => SpawnInProcessPolicy.InheritsParentContext;

    /// <inheritdoc />
    public bool IsInProcess => true;

    /// <inheritdoc />
    public bool StartsExternalRuns => false;

    /// <summary>
    /// 提交空的创建规格：spawn 子代理从空会话开始，续跑管理器拥有此后的一切操作。
    /// </summary>
    public ValueTask<SubagentContinuableSpec> PrepareContinuableAsync(SubagentContinuableCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromResult(new SubagentContinuableSpec());
    }

    /// <summary>把本 provider 注册进运行时；释放返回句柄即注销。</summary>
    public static IEffectHandle Install(ISubagentProviderRuntime runtime, string? providerName = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return runtime.RegisterProvider(new SpawnInProcessProvider(providerName));
    }
}
