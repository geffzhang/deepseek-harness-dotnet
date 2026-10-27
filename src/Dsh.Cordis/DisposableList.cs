namespace Dsh.Cordis;

/// <summary>
/// 有序、可按值 O(1) 删除的集合。
/// </summary>
/// <remarks>
/// <para>
/// 上游用它做两件事：装 fiber 的 effect 句柄、装某个插件 Runtime 下所有活着的 fiber。
/// 两处都要求"按插入顺序遍历"，因为清理顺序与启动顺序互为镜像。
/// </para>
/// <para>
/// <b><see cref="Clear"/> 返回逆序快照，这一点是契约。</b> fiber 卸载时拿这个快照去跑清理，
/// "后注册的先清理"靠的就是它；把它改成正序，所有依赖"先建后拆"的插件都会在卸载时出错，
/// 而这种错误在测试里通常表现为"偶发"。
/// </para>
/// <para>
/// <b>它是线程安全的，而这在 JS 那边不需要。</b> 上游的 Cordis 跑在单线程事件循环上，
/// 一个 <c>Set</c> 上同时增删是不可能的；本仓的拆树是**真并发**——每个 fiber 的清理各跑各的
/// continuation，可能落在不同线程上。<see cref="Notify"/> 在遍历某个 Runtime 的 fiber 列表时，
/// 另一个 fiber 正在把自己从这个列表里摘掉——那是 `Dictionary` 上的并发读写，
/// .NET 会抛 <c>InvalidOperationException</c>（"Operations that change non-concurrent
/// collections must have exclusive access"）。症状是**偶发**：§156 的十连跑里大约每五次崩一次，
/// 崩在 `Boot.RunAsync` 的 `DisposeAsync` 里、报 <c>TestPipelineException</c>。
/// </para>
/// </remarks>
/// <typeparam name="T">元素类型（引用类型，按引用判等）。</typeparam>
public sealed class DisposableList<T> : IEnumerable<T>
    where T : class
{
    private readonly Lock _gate = new();
    private readonly Dictionary<long, T> _items = [];
    private readonly List<long> _order = [];
    private readonly Dictionary<T, long> _serialByValue = new(ReferenceEqualityComparer.Instance);
    private long _serial;

    /// <summary>当前元素个数。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _order.Count;
            }
        }
    }

    /// <summary>加入一个元素。</summary>
    /// <param name="value">元素。</param>
    /// <returns>只删除这一个元素的动作。</returns>
    public Action Push(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            var serial = ++_serial;
            _items[serial] = value;
            _order.Add(serial);
            _serialByValue[value] = serial;

            return () => Remove(serial);
        }
    }

    /// <summary>按值删除。</summary>
    /// <param name="value">元素。</param>
    /// <returns>删掉了则为 <see langword="true"/>。</returns>
    public bool Delete(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            return _serialByValue.TryGetValue(value, out var serial) && RemoveLocked(serial);
        }
    }

    /// <summary>清空并返回<b>逆序</b>快照。</summary>
    /// <returns>逆序的元素列表。</returns>
    public IReadOnlyList<T> Clear()
    {
        lock (_gate)
        {
            var snapshot = new List<T>(_order.Count);
            for (var index = _order.Count - 1; index >= 0; index--)
            {
                snapshot.Add(_items[_order[index]]);
            }

            _items.Clear();
            _order.Clear();
            _serialByValue.Clear();
            return snapshot;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>先取一份快照，再在锁外遍历。</b> 遍历期间别的线程可以照旧增删——这正是原来那句
    /// "遍历期间允许删除"的意思，只是现在连"另一个线程正在删"也一并成立。
    /// 快照的语义与原来那个 <c>_order.ToArray()</c> 一样：**遍历期间新加进来的不会出现在这一次里**。
    /// </remarks>
    public IEnumerator<T> GetEnumerator() => Snapshot().GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    private List<T> Snapshot()
    {
        lock (_gate)
        {
            var snapshot = new List<T>(_order.Count);
            foreach (var serial in _order)
            {
                if (_items.TryGetValue(serial, out var value))
                {
                    snapshot.Add(value);
                }
            }

            return snapshot;
        }
    }

    private bool Remove(long serial)
    {
        lock (_gate)
        {
            return RemoveLocked(serial);
        }
    }

    private bool RemoveLocked(long serial)
    {
        if (!_items.Remove(serial, out var value))
        {
            return false;
        }

        _order.Remove(serial);
        _serialByValue.Remove(value);
        return true;
    }
}
