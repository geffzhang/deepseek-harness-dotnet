namespace Dsh.Tools;

/// <summary>
/// 围绕一次昂贵加载的"成功结果缓存"（上游 <c>util/lazy-require</c> 的 <c>createLazyRequire</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是 <see cref="Lazy{T}"/> 的**反面**，别混用。</b>
/// .NET 的 <see cref="Lazy{T}"/> 默认会**缓存异常**（<c>LazyThreadSafetyMode.ExecutionAndPublication</c>
/// 下第一次失败后每次都抛同一个异常）。而这里要的是"**失败不缓存**"：一次加载失败之后，
/// 修好安装（补上依赖、改好路径）再试必须能成功。
/// </para>
/// <para>
/// <b>为什么这条差别重要。</b> 上游这个工具服务于"可选依赖"：某个 provider 包可能因为
/// 安装方式不同而缺席。如果失败被缓存，用户装上它之后**必须重启进程**才能生效——
/// 而重启会丢掉当前会话。不缓存失败，一次重试就够了。
/// </para>
/// <para>
/// <b>⚠️ 加载函数由调用方注入，不在这里绑定任何具体加载机制。</b> 上游用
/// <c>createRequire(parentURL)</c> 做"相对调用方解析"；本仓的依赖是程序集加载与
/// 插件发现，那属于 <c>Dsh.Loader</c> 的职责。这里只约定"缓存成功的值、不缓存失败"。
/// </para>
/// </remarks>
public sealed class LazyLoad<T>
    where T : class
{
    private readonly Func<T> _load;
    private readonly Lock _gate = new();
    private T? _value;

    /// <summary>创建一个惰性加载器。</summary>
    /// <param name="load">真正的加载动作；只在首次成功之前被调用。</param>
    public LazyLoad(Func<T> load)
    {
        ArgumentNullException.ThrowIfNull(load);
        _load = load;
    }

    /// <summary>已经成功加载过吗（判据用它确认"没提前加载"）。</summary>
    public bool IsLoaded
    {
        get
        {
            lock (_gate) return _value is not null;
        }
    }

    /// <summary>已经调用过加载动作的次数（含失败）。</summary>
    public int Attempts { get; private set; }

    /// <summary>
    /// 取值；首次调用时执行加载。
    /// </summary>
    /// <returns>加载得到的值。</returns>
    /// <exception cref="Exception">加载失败时原样抛出——**且不缓存**，下次调用会重试。</exception>
    /// <remarks>
    /// <b>⚠️ 锁只保护"读缓存"与"写缓存"，不保护加载动作本身。</b> 若把加载放在锁里，
    /// 一次慢加载会阻塞所有读者；而"两个读者同时加载"的代价只是多加载一次，
    /// 语义上无害（上游是单线程的，它的 <c>loaded</c> 标志没有并发含义）。
    /// </remarks>
    public T Value
    {
        get
        {
            lock (_gate)
            {
                if (_value is not null) return _value;
            }

            Attempts += 1;
            // 失败时 `_value` 保持 null ⇒ 下次还会再试。这是本类唯一的"不缓存"点。
            var loaded = _load();

            lock (_gate)
            {
                _value ??= loaded;
                return _value;
            }
        }
    }
}
