namespace Dsh.Rpc.Host;

using Dsh.Cordis;

/// <summary>
/// <c>ILookupRegistry</c> 的生产实现（上游 <c>ctx.typert.lookups</c>）。
/// </summary>
/// <remarks>
/// <b>不是一个空表。</b> 上游注册表管三件事：按 key 取 provider、重复注册拒绝、
/// 同一个 registry 生命周期里 wire 声明不许漂移；<c>configure</c> 还能只替换 resolve
/// 而保留声明（冷恢复那条路要靠它）。全都不实现的话，<c>RemoteLookupResolver</c>
/// 的五档失败里只有 "key 不在场" 一档能出现，其余全是假象。
/// <para>
/// <b>声明漂移按 registry 生命周期记，不按当前在场的 provider 记。</b> 上游
/// <c>LookupStore</c> 用一张单独的 wire 表；provider 卸载后再用不同 wire 注册同一个 key
/// 仍要拒绝——否则同一个 gateway 会在热重载前后对同一参数名给出两种身份。
/// </para>
/// </remarks>
public sealed class LookupRegistry : ILookupRegistry
{
    /// <summary>在 Context 上的服务名（上游 <c>ctx.typert.lookups</c>）。</summary>
    public const string ServiceName = "typert.lookups";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, ILookupProvider> _providers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _wires = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<object?, CancellationToken, Task<object?>>> _overrides =
        new(StringComparer.Ordinal);

    private LookupRegistry()
    {
    }

    /// <summary>装一个注册表到 <paramref name="ctx"/>；重复安装是错误。</summary>
    public static LookupRegistry Install(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.Get<LookupRegistry>(ServiceName, strict: false) is not null)
        {
            throw new InvalidOperationException($"service \"{ServiceName}\" is already mounted");
        }

        var registry = new LookupRegistry();
        _ = ctx.Provide(ServiceName, registry);
        return registry;
    }

    /// <inheritdoc />
    public ILookupProvider? Get(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        ILookupProvider? provider;
        Func<object?, CancellationToken, Task<object?>>? resolver;
        lock (_gate)
        {
            _providers.TryGetValue(key, out provider);
            _overrides.TryGetValue(key, out resolver);
        }

        if (provider is null || resolver is null)
        {
            return provider;
        }

        // 覆盖只换 resolve，声明仍来自原 provider（与上游 LookupStore.get 一致）。
        return new ConfiguredProvider(provider, resolver);
    }

    /// <summary>注册一个 provider；返回随调用方 fiber 撤销的句柄。</summary>
    /// <exception cref="InvalidOperationException">key 已在场，或 wire 声明与本次生命周期冲突。</exception>
    public IEffectHandle Register(Context ctx, string key, ILookupProvider provider)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrEmpty(provider.Wire);

        lock (_gate)
        {
            if (_providers.ContainsKey(key))
            {
                throw new InvalidOperationException($"typert: lookup \"{key}\" is already registered");
            }

            if (_wires.TryGetValue(key, out var wire) && !string.Equals(wire, provider.Wire, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"typert: lookup \"{key}\" changed its wire declaration during this registry lifetime");
            }

            _providers.Add(key, provider);
            _wires[key] = provider.Wire;
        }

        return ctx.Effect(
            () => new Effect.Disposer(() =>
            {
                lock (_gate)
                {
                    _providers.Remove(key);
                    _overrides.Remove(key);
                }

                return ValueTask.CompletedTask;
            }),
            $"typert lookup {key}");
    }

    /// <summary>只替换一个 provider 的 resolve；声明保持原样。</summary>
    /// <exception cref="InvalidOperationException">这个 key 已经配置过。</exception>
    public void Configure(string key, Func<object?, CancellationToken, Task<object?>> resolver)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(resolver);

        lock (_gate)
        {
            if (!_providers.ContainsKey(key))
            {
                throw new InvalidOperationException($"typert: lookup \"{key}\" is not registered");
            }

            if (!_overrides.TryAdd(key, resolver))
            {
                throw new InvalidOperationException(
                    $"typert: lookup \"{key}\" resolver is already configured");
            }
        }
    }

    private sealed class ConfiguredProvider(
        ILookupProvider inner,
        Func<object?, CancellationToken, Task<object?>> resolver) : ILookupProvider
    {
        public string Wire => inner.Wire;

        public Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default) =>
            resolver(wireIdentity, signal);
    }
}
