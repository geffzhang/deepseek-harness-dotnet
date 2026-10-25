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
/// </remarks>
/// <typeparam name="T">元素类型（引用类型，按引用判等）。</typeparam>
public sealed class DisposableList<T> : IEnumerable<T>
    where T : class
{
    private readonly Dictionary<long, T> _items = [];
    private readonly List<long> _order = [];
    private readonly Dictionary<T, long> _serialByValue = new(ReferenceEqualityComparer.Instance);
    private long _serial;

    /// <summary>当前元素个数。</summary>
    public int Count => _order.Count;

    /// <summary>加入一个元素。</summary>
    /// <param name="value">元素。</param>
    /// <returns>只删除这一个元素的动作。</returns>
    public Action Push(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var serial = ++_serial;
        _items[serial] = value;
        _order.Add(serial);
        _serialByValue[value] = serial;

        return () => Remove(serial);
    }

    /// <summary>按值删除。</summary>
    /// <param name="value">元素。</param>
    /// <returns>删掉了则为 <see langword="true"/>。</returns>
    public bool Delete(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _serialByValue.TryGetValue(value, out var serial) && Remove(serial);
    }

    /// <summary>清空并返回<b>逆序</b>快照。</summary>
    /// <returns>逆序的元素列表。</returns>
    public IReadOnlyList<T> Clear()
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

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator()
    {
        // 遍历期间允许删除：先取键快照，跳过已经被移走的项。
        foreach (var serial in _order.ToArray())
        {
            if (_items.TryGetValue(serial, out var value))
            {
                yield return value;
            }
        }
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    private bool Remove(long serial)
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
