namespace Dsh.Infra;

/// <summary>
/// 零依赖的环形双端队列，供**跨异步工作**保留条目的队列使用（上游
/// <c>packages/util/deque/src/index.ts</c>，95 行、1 个类；判据
/// <c>packages/util/deque/tests/deque.spec.ts</c> 7 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §452 尾主推荐量 <c>util/deque</c>（95 行）与 <c>util/values</c>
/// （308 行）。deque 更小、判据全直呼、零依赖 ⇒ 落它。<c>util/values</c> 留后。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>Deque</c>／
/// <c>PushBack</c>／<c>PushFront</c>／<c>PopFront</c> 零引用。
/// 本仓的 <c>Queue&lt;T&gt;</c>／<c>List&lt;T&gt;</c> 用法是标准库容器、没有环形缓冲的
/// 「删除即清引用」与「1/4 收缩」语义。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游用 <c>new Array&lt;T | undefined&gt;(capacity)</c>；本仓用
/// <c>T?[]</c>。C# 的 <c>T?</c> 对引用类型是 <see langword="null"/>、
/// 对值类型需要 <c>Nullable&lt;T&gt;</c> ⇒ 本仓按「引用类型的槽位可为 null，
/// 值类型的槽位用 <c>default</c> ＋ <c>_count</c> 判定有效范围」实现，
/// 与上游「用 <c>undefined</c> 表示空槽」等价。
/// </item>
/// <item>
/// <b>判据要读<em>容量</em>，而上游 <c>backingStorage()</c> 是反射私有 <c>buffer</c>。</b>
/// 本仓把这个观察点提升成公开只读属性 <see cref="Capacity"/>——
/// 这不是「为了测试暴露实现」，而是把上游判据钉的那条后果（**稀疏存储会在
/// 存活条目降到容量的 1/4 时收缩**）变成可查询的事实。内存行为没有别的可观测面。
/// </item>
/// <item>
/// 上游 <c>size</c> 是 getter；本仓 <see cref="Count"/>。
/// </item>
/// <item>
/// 上游注释点名：「调用方的元素类型包含 <c>undefined</c> 时，用 <c>size</c>
/// 区分『空队列』与『一个 undefined 条目』」——本仓保留这条语义
/// （<see cref="PopFront"/> 在空队列返回 <see langword="null"/>，
/// 且 <see cref="Count"/> 是唯一的判空手段）。
/// </item>
/// </list>
/// </remarks>
/// <typeparam name="T">元素类型。</typeparam>
public sealed class Deque<T>
{
    /// <summary>环形缓冲的最小容量（上游 <c>MIN_CAPACITY</c>）。</summary>
    public const int MinCapacity = 16;

    private T[] _buffer = new T[MinCapacity];
    private int _head;
    private int _count;

    /// <summary>可移出的条目数（上游 <c>size</c>）。</summary>
    public int Count => _count;

    /// <summary>当前底层存储的容量（上游判据反射读的 <c>buffer.length</c>）。</summary>
    /// <remarks>
    /// <b>它是可观测的，因为内存行为没有第二个观察面。</b> 上游判据用反射读私有
    /// <c>buffer</c> 断言「32 条推入、24 条弹出后容量回到 16」——
    /// 那条后果只能从容量看出来。
    /// </remarks>
    public int Capacity => _buffer.Length;

    /// <summary>在当前尾部之后追加一个条目（上游 <c>pushBack</c>）。</summary>
    /// <param name="value">要追加的条目。</param>
    public void PushBack(T value)
    {
        EnsureCapacity();
        var tail = _head + _count;
        _buffer[tail < _buffer.Length ? tail : tail - _buffer.Length] = value;
        _count += 1;
    }

    /// <summary>在当前头部之前插入一个条目（上游 <c>pushFront</c>）。</summary>
    /// <param name="value">要前插的条目。</param>
    public void PushFront(T value)
    {
        EnsureCapacity();
        _head = _head == 0 ? _buffer.Length - 1 : _head - 1;
        _buffer[_head] = value;
        _count += 1;
    }

    /// <summary>
    /// 移出当前头部条目并**立刻清掉它的引用**（上游 <c>popFront</c>）。
    /// </summary>
    /// <returns>被移出的条目；空队列时是 <see langword="default"/>。</returns>
    /// <remarks>
    /// <b>元素类型含 <see langword="null"/> 的调用方用 <see cref="Count"/> 判空</b>——
    /// 返回值本身分不出「空」与「一个 null 条目」，与上游注释的纪律一致。
    /// <b>清引用是刻意的</b>：不清的话，被移出的对象会一直被槽位拽住，
    /// 直到那次收缩把它换掉。
    /// </remarks>
    public T? PopFront()
    {
        if (_count == 0)
        {
            return default;
        }

        var value = _buffer[_head];
        _buffer[_head] = default!;
        _head += 1;
        if (_head == _buffer.Length)
        {
            _head = 0;
        }

        _count -= 1;
        Compact();
        return value;
    }

    /// <summary>丢掉全部条目并释放当前底层存储（上游 <c>clear</c>）。</summary>
    public void Clear()
    {
        _buffer = new T[MinCapacity];
        _head = 0;
        _count = 0;
    }

    private void EnsureCapacity()
    {
        if (_count < _buffer.Length)
        {
            return;
        }

        Resize(_buffer.Length * 2);
    }

    private void Compact()
    {
        if (_count == 0)
        {
            _head = 0;
            return;
        }

        if (_buffer.Length > MinCapacity && _count <= _buffer.Length / 4)
        {
            Resize(Math.Max(MinCapacity, _buffer.Length / 2));
        }
    }

    private void Resize(int capacity)
    {
        var next = new T[capacity];
        var source = _head;
        for (var index = 0; index < _count; index += 1)
        {
            next[index] = _buffer[source];
            source += 1;
            if (source == _buffer.Length)
            {
                source = 0;
            }
        }

        _buffer = next;
        _head = 0;
    }
}
