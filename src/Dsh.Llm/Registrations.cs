namespace Dsh.Llm;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>一条已注册的 provider 路由：适配器 + 展示元数据 + 捕获的重试策略。</summary>
/// <param name="Adapter">为这条路由流式输出调用的适配器。</param>
/// <param name="Provider">这条路由的展示元数据。</param>
/// <param name="RetryPolicy">注册时捕获的重试策略（已套默认值）。</param>
/// <remarks>
/// <b>三重信息绑成一个不可变值，是 <see cref="LlmRuntime"/> 的第一条纪律。</b>
/// 只要"路由"与"适配器"能在不同时刻分别读，就存在"用了 A 代的能力配 B 代的端点"
/// 这种组合；而它不会报错，只会在某次设置变更后产出奇怪的请求。
/// </remarks>
public sealed record AdapterRegistration(
    LlmAdapter Adapter,
    LlmProviderInfo Provider,
    ResolvedRetryPolicy RetryPolicy);

/// <summary>一次已准备、已绑定的 dispatch 上下文。</summary>
/// <param name="Registration">准备阶段捕获的那条注册。</param>
/// <param name="Config">已解析、已套默认值的调用配置。</param>
/// <param name="ModelInfo">与 <paramref name="Dispatch"/> 同一代适配器给出的模型元数据。</param>
/// <param name="Dispatch">通过那一代适配器 dispatch 的入口。</param>
internal sealed record PreparedDispatch(
    AdapterRegistration Registration,
    LlmCallConfig Config,
    LlmResolvedModelInfo ModelInfo,
    Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Dispatch);

/// <summary><see cref="LlmRuntime.RegisterAdapter"/> 的返回值：释放句柄，外加同实例的原子路由替换。</summary>
/// <remarks>
/// 上游把它写成"可调用函数 + 一个 <c>replace</c> 属性"。C# 里没有既可调用又能挂属性的东西，
/// 于是拆成 <see cref="Dispose"/> + <see cref="Replace"/> 两个成员（<c>C081</c>）。
/// </remarks>
public sealed class AdapterRegistrationHandle : IDisposable
{
    private readonly LlmRuntime _runtime;
    private readonly LlmAdapter _adapter;
    private readonly HashSet<string> _owned;
    private readonly Func<bool> _released;
    private IEffectHandle? _effect;

    internal AdapterRegistrationHandle(
        LlmRuntime runtime,
        LlmAdapter adapter,
        HashSet<string> owned,
        Func<bool> released)
    {
        _runtime = runtime;
        _adapter = adapter;
        _owned = owned;
        _released = released;
    }

    internal void Bind(IEffectHandle effect) => _effect = effect;

    /// <summary>用一组新路由替换本注册当前持有的路由，适配器实例不变。</summary>
    /// <param name="providers">本注册的完整下一组路由。</param>
    /// <exception cref="LlmError">
    /// 候选集合整体校验失败（与别的适配器冲突、名字非法、provider 元数据不合规）时抛出，
    /// 且**当前路由保持不变**；本注册已释放时抛 <see cref="LlmServiceErrorCodes.RegistrationDisposed"/>。
    /// </exception>
    /// <remarks>
    /// <b>空数组在这里是合法的</b>（"设置里的这一节被清空了"就是零路由但仍然注册，
    /// 这样它还能被再次 <c>replace</c> 回来），而**初次注册**的空数组是非法的。
    /// 这个不对称是有意的：初次注册什么都不提供根本没有意义。
    /// </remarks>
    public void Replace(IReadOnlyList<string> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        if (_released())
        {
            // 在这里注册会泄漏：effect 的清理已经跑过，之后放进去的东西没人负责释放。
            throw new LlmError(
                "a disposed adapter registration cannot replace its routes",
                LlmServiceErrorCodes.RegistrationDisposed);
        }

        _runtime.CommitRoutes(_owned, _runtime.PrepareRoutes(providers, _adapter, _owned));
    }

    /// <summary>释放本注册当前持有的全部路由。</summary>
    public void Dispose() => _effect?.Dispose();
}

/// <summary><see cref="LlmRuntime.RegisterConfigurableProviders"/> 的返回值。</summary>
/// <remarks>
/// 与 <see cref="AdapterRegistrationHandle"/> 同形，但作用于"可配置 provider 目录"
/// 而不是"已注册路由表"。两者分开是因为它们的**冲突域不同**：
/// 一条路由可以在目录里而不在注册表里（可配置但没启用）。
/// </remarks>
public sealed class DirectoryRegistrationHandle : IDisposable
{
    private readonly Action<IReadOnlyList<LlmConfigurableProvider>> _replace;
    private readonly Func<bool> _disposed;
    private IEffectHandle? _effect;

    internal DirectoryRegistrationHandle(
        Action<IReadOnlyList<LlmConfigurableProvider>> replace,
        Func<bool> disposed)
    {
        _replace = replace;
        _disposed = disposed;
    }

    internal void Bind(IEffectHandle effect) => _effect = effect;

    /// <summary>用一组新条目替换本注册当前持有的条目。</summary>
    /// <param name="entries">本注册的完整下一组条目。</param>
    /// <exception cref="LlmError">候选集合整体校验失败时抛出，当前条目保持不变。</exception>
    public void Replace(IReadOnlyList<LlmConfigurableProvider> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (_disposed())
        {
            throw new LlmError(
                "this configurable-provider registration was disposed",
                LlmServiceErrorCodes.RegistrationDisposed);
        }

        _replace(entries);
    }

    /// <summary>撤下本注册当前持有的全部条目。</summary>
    public void Dispose() => _effect?.Dispose();
}
