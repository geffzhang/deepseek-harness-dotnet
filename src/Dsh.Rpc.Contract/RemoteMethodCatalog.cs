namespace Dsh.Rpc;

/// <summary>
/// 一个服务上全部远端方法的调用契约集合（上游 <c>TypertContribution.invocations</c> 的本仓投影）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这与上游的注册表不是一回事。</b> 上游的 <c>TypertRegistry</c> 是运行期的**全局**表，
/// 支持按 package/face 过滤、原子注册与撤回。本仓的 RPC 载具还没落（<c>C081</c>），
/// 这个类只做一件事：**把"某个服务的远端方法契约"收成一份可校验的清单**，
/// 让守卫有东西可查、让调用方能按端点名找到契约。
/// </para>
/// <para>
/// <b>⚠️ 它刻意不是单例。</b> 每个服务自己持有一份（<c>static readonly</c> 常量），
/// 因为契约是**类型级事实**，不是进程级状态——两个测试并行跑同一份契约不该互相影响。
/// 全局注册表那件事要等载具落地时再做，那时才需要"撤回"语义。
/// </para>
/// </remarks>
public sealed class RemoteMethodCatalog
{
    private readonly Dictionary<string, RemoteMethodDescriptor> _byEndpoint;

    /// <summary>从一份描述符清单建立目录。</summary>
    /// <param name="descriptors">该服务的全部远端方法契约。</param>
    /// <exception cref="ArgumentException">两个描述符指向同一个端点。</exception>
    /// <remarks>
    /// <b>⚠️ 端点重复必须当场抛。</b> 上游 registry 的"一包一次原子注册"就是这个意思的放大版：
    /// 两个 descriptor 抢同一个端点时，调用方拿到哪一个取决于字典的插入顺序——
    /// 那是**不可复现**的行为，比"少一个端点"难查得多。
    /// </remarks>
    public RemoteMethodCatalog(IEnumerable<RemoteMethodDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        _byEndpoint = new Dictionary<string, RemoteMethodDescriptor>(StringComparer.Ordinal);
        var all = new List<RemoteMethodDescriptor>();
        foreach (var descriptor in descriptors)
        {
            var endpoint = EndpointOf(descriptor);
            if (!_byEndpoint.TryAdd(endpoint, descriptor))
            {
                throw new ArgumentException(
                    $"duplicate Remote endpoint '{endpoint}' declared twice in one catalog",
                    nameof(descriptors));
            }

            all.Add(descriptor);
        }

        Descriptors = all;
    }

    /// <summary>全部描述符，按声明顺序。</summary>
    public IReadOnlyList<RemoteMethodDescriptor> Descriptors { get; }

    /// <summary>按端点名取契约。</summary>
    /// <param name="endpoint"><c>&lt;namespace&gt;/&lt;method&gt;</c> 形式（见 <see cref="EndpointOf"/>）。</param>
    /// <returns>契约；不存在时 <see langword="null"/>。</returns>
    public RemoteMethodDescriptor? Find(string endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return _byEndpoint.GetValueOrDefault(endpoint);
    }

    /// <summary>按命名空间与方法名取契约。</summary>
    /// <param name="namespace">线上命名空间。</param>
    /// <param name="method">线上方法名（导出名，不是实现名）。</param>
    /// <returns>契约；不存在时 <see langword="null"/>。</returns>
    public RemoteMethodDescriptor? Find(string @namespace, string method)
    {
        ArgumentNullException.ThrowIfNull(@namespace);
        ArgumentNullException.ThrowIfNull(method);
        return _byEndpoint.GetValueOrDefault($"{@namespace}/{method}");
    }

    /// <summary>
    /// 一个描述符的端点名（上游 <c>endpointOf(namespace, method)</c>）。
    /// </summary>
    /// <param name="descriptor">描述符。</param>
    /// <returns><c>&lt;namespace&gt;/&lt;method&gt;</c>。</returns>
    /// <remarks>
    /// <b>⚠️ <c>Namespace</c> 省略时等于 <c>Service</c>。</b> 这与上游
    /// <c>namespace: options.namespace ?? serviceKey</c> 的默认规则一致——
    /// 但默认值只在**这里**求一次，不要在别处再写一遍同样的回落逻辑。
    /// </remarks>
    public static string EndpointOf(RemoteMethodDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return $"{descriptor.Namespace ?? descriptor.Service}/{descriptor.WireMethod}";
    }
}
