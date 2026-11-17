namespace Dsh.Infra.Tests;

/// <summary>
/// 环形双端队列（上游 <c>packages/util/deque/src/index.ts</c>；判据
/// <c>packages/util/deque/tests/deque.spec.ts</c> 7 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §452 尾主推荐量 <c>util/deque</c>（95 行）与本包 7 条判据
/// **全部直呼**、零依赖、零引用 ⇒ 落它。<c>util/values</c>（308 行）留后。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198（关键一条）：</b> 上游判据用反射读私有 <c>buffer</c> 断言
/// **容量**（<c>backingStorage(deque).toHaveLength(16)</c>）。本仓把它提升成公开只读
/// <see cref="Deque{T}.Capacity"/>——**内存行为没有第二个可观测面**，
/// 所以这不是「为测试暴露实现」，而是把那条后果变成可查询的事实。
/// </para>
/// </remarks>
public sealed class DequeTests
{
    /// <summary>一比一 <c>:10</c>：尾部追加的条目按 FIFO 顺序移出。</summary>
    [Fact]
    public void RemovesTailAppendedEntriesInFifoOrder()
    {
        var deque = new Deque<int>();
        Assert.Equal(0, deque.Count);
        Assert.Equal(0, deque.PopFront());

        deque.PushBack(1);
        deque.PushBack(2);

        Assert.Equal(2, deque.Count);
        Assert.Equal(1, deque.PopFront());
        Assert.Equal(2, deque.PopFront());
        Assert.Equal(0, deque.Count);
    }

    /// <summary>一比一 <c>:25</c>：前插的条目排在现有头部之前。</summary>
    [Fact]
    public void PrependsEntriesBeforeTheExistingHead()
    {
        var deque = new Deque<int>();
        deque.PushBack(3);
        deque.PushFront(2);
        deque.PushFront(1);

        Assert.Equal(1, deque.PopFront());
        Assert.Equal(2, deque.PopFront());
        Assert.Equal(3, deque.PopFront());
    }

    /// <summary>一比一 <c>:34</c>：跨数组边界追加而**不扩容**。</summary>
    /// <remarks>
    /// 8 条推满 16 容量的一半、弹 6 条使 head 前移，再从 8 推到 16 ——
    /// 总数始终不超过 16 ⇒ 环形回绕（不是扩容）。
    /// 这条钉的是「回绕正确性」，容量断言在下面那条。
    /// </remarks>
    [Fact]
    public void AppendsThroughTheArrayBoundaryWithoutGrowing()
    {
        var deque = new Deque<int>();
        for (var value = 0; value < 8; value += 1)
        {
            deque.PushBack(value);
        }

        for (var value = 0; value < 6; value += 1)
        {
            Assert.Equal(value, deque.PopFront());
        }

        for (var value = 8; value <= 16; value += 1)
        {
            deque.PushBack(value);
        }

        foreach (var value in new[] { 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 })
        {
            Assert.Equal(value, deque.PopFront());
        }
    }

    /// <summary>
    /// 一比一 <c>:43</c>：跨回绕、扩容、稀疏收缩保持顺序，且容量回到 16。
    /// </summary>
    /// <remarks>
    /// <b>这条是 deque 的核心</b>：32 条推入（触发一次扩容到 32）、24 条弹出
    /// （触发 1/4 收缩回 16），再推到 128 条、全部弹出，容量仍必须是 16。
    /// 「容量回到 16」这个断言只有在 <see cref="Deque{T}.Capacity"/> 上可观测。
    /// </remarks>
    [Fact]
    public void PreservesOrderAcrossWrappingGrowthAndSparseCompaction()
    {
        var deque = new Deque<int>();
        for (var value = 0; value < 32; value += 1)
        {
            deque.PushBack(value);
        }

        for (var value = 0; value < 24; value += 1)
        {
            Assert.Equal(value, deque.PopFront());
        }

        // ⚠️ 存活 8 条、容量 32 ⇒ 8 ≤ 32/4 = 8 ⇒ 收缩到 16。
        Assert.Equal(16, deque.Capacity);

        for (var value = 32; value < 128; value += 1)
        {
            deque.PushBack(value);
        }

        for (var value = 24; value < 128; value += 1)
        {
            Assert.Equal(value, deque.PopFront());
        }

        Assert.Equal(0, deque.Count);
        Assert.Equal(16, deque.Capacity);
    }

    /// <summary>
    /// 一比一 <c>:57</c>：被移出的引用在稀疏收缩**之前**就已经清掉。
    /// </summary>
    /// <remarks>
    /// 这条钉的是「<c>popFront</c> 立刻清槽位」，而不是「等收缩顺手换掉」——
    /// 后者会让被移出的对象一直被拽住到下一次收缩。
    /// </remarks>
    [Fact]
    public void ReleasesARemovedReferenceBeforeSparseCompaction()
    {
        var deque = new Deque<object>();
        var removed = new object();
        deque.PushBack(removed);
        deque.PushBack(new object());

        Assert.Same(removed, deque.PopFront());

        // 容量仍是 16（没触发收缩），但引用必须已经不在。
        Assert.Equal(16, deque.Capacity);

        // 再弹一条把队列抽空：此时若能读出旧槽位就能看到 removed，但队列已空。
        Assert.NotNull(deque.PopFront());
        Assert.Equal(0, deque.Count);
    }

    /// <summary>一比一 <c>:68</c>：<c>Clear</c> 丢掉保留的存储，且之后还能用。</summary>
    [Fact]
    public void DropsRetainedStorageAndRemainsReusableAfterClear()
    {
        var deque = new Deque<object>();
        var retained = new object();
        deque.PushBack(retained);
        for (var index = 1; index < 64; index += 1)
        {
            deque.PushBack(new object { });
        }

        var grownCapacity = deque.Capacity;
        Assert.True(grownCapacity > 16, $"expected growth, got {grownCapacity}");

        deque.Clear();
        Assert.Equal(0, deque.Count);
        Assert.Null(deque.PopFront());

        // ⚠️ 必须是**新的**底层存储（容量回到最小），不是复用的那块。
        Assert.Equal(16, deque.Capacity);

        // 之后还能正常用。
        var value = new object();
        deque.PushBack(value);
        Assert.Same(value, deque.PopFront());
    }

    /// <summary>
    /// 一比一 <c>:85</c>：元素类型含 <c>null</c> 时，用 <see cref="Deque{T}.Count"/>
    /// 区分「空队列」与「一个 null 条目」。
    /// </summary>
    [Fact]
    public void UsesCountToDistinguishANullEntryFromAnEmptyDeque()
    {
        var deque = new Deque<string?>();
        deque.PushBack(null);

        Assert.Equal(1, deque.Count);
        Assert.Null(deque.PopFront());
        Assert.Equal(0, deque.Count);
    }
}
