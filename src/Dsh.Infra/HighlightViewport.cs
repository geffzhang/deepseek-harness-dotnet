namespace Dsh.Infra;

/// <summary>一个被观察的代码块：命中后一次性激活，之后不再观察。</summary>
public sealed class HighlightViewportEntry(string id, Action activate)
{
    public string Id { get; } = id;

    private readonly Action _activate = activate;

    public void Invoke() => _activate();

    public override string ToString() => Id;
}

/// <summary>视口观察者接缝：宿主用 IntersectionObserver 实现，测试用假实现。</summary>
public interface IHighlightViewportObserver
{
    void Observe(HighlightViewportEntry entry);
    void Unobserve(HighlightViewportEntry entry);
    void Disconnect();
}

/// <summary>
/// 文档级共享观察器；元素首次相交即激活并永久移出观察集合，
/// 最后一个待激活元素退出时释放观察器。不含 React hook 与真实 IntersectionObserver。
/// </summary>
public sealed class HighlightViewport
{
    private readonly Func<IHighlightViewportObserver?> _createObserver;
    private readonly Dictionary<string, HighlightViewportEntry> _activators = new(StringComparer.Ordinal);
    private IHighlightViewportObserver? _observer;
    private int _createdObservers;
    private int _activations;

    public HighlightViewport(Func<IHighlightViewportObserver?> createObserver)
    {
        ArgumentNullException.ThrowIfNull(createObserver);
        _createObserver = createObserver;
    }

    /// <summary>宿主创建过几个观察器；整份生命周期最多一个。</summary>
    public int CreatedObservers => _createdObservers;

    /// <summary>累计激活次数；每个元素至多激活一次。</summary>
    public int Activations => _activations;

    /// <summary>当前仍在等待首次相交的元素数。</summary>
    public int PendingCount => _activators.Count;

    /// <summary>当前观察器是否已释放；无待观察元素时必为已释放。</summary>
    public bool ObserverReleased => _observer is null;

    /// <summary>注册一个元素；宿主无 IntersectionObserver 时立即激活并返回空退订。</summary>
    public Action Observe(string id, Action activate)
    {
        ArgumentNullException.ThrowIfNull(activate);
        var entry = new HighlightViewportEntry(id, activate);

        if (_observer is null)
        {
            _observer = _createObserver();
            if (_observer is not null) _createdObservers += 1;
        }
        if (_observer is null)
        {
            _activations += 1;
            entry.Invoke();
            return () => { };
        }

        _activators.Add(id, entry);
        _observer.Observe(entry);
        var released = false;
        return () =>
        {
            if (released) return;
            released = true;
            Remove(id);
        };
    }

    /// <summary>宿主把相交事件回放进来；非相交项不改状态。</summary>
    public void Intersect(params (string Id, bool IsIntersecting)[] entries)
    {
        foreach (var (id, isIntersecting) in entries)
        {
            if (!isIntersecting) continue;
            if (!_activators.Remove(id, out var entry)) continue;
            _observer?.Unobserve(entry);
            _activations += 1;
            entry.Invoke();
        }
        ReleaseEmptyObserver();
    }

    private void Remove(string id)
    {
        if (!_activators.Remove(id, out var entry)) return;
        _observer?.Unobserve(entry);
        ReleaseEmptyObserver();
    }

    private void ReleaseEmptyObserver()
    {
        if (_activators.Count > 0) return;
        _observer?.Disconnect();
        _observer = null;
    }
}
