namespace Dsh.Scope;

using Dsh.Cordis;

/// <summary>一个作用域对某个注册表的聚合贡献（上游 <c>ScopeLayer</c>）。</summary>
/// <remarks>
/// <b>"空"是回收的唯一判据。</b> 一个作用域层可以同时装若干张表；只有**全部**为空时
/// 才能从聚合里摘掉。否则会出现"层还在、但里面某张表已经没人用"的半死状态——
/// 而更糟的是反过来：只因为其中一张空了就摘层，会把另一张里还活着的注册一起丢掉。
/// </remarks>
public interface IScopeLayer
{
    /// <summary>这个层里的每一张表是否都空。</summary>
    /// <returns>是否为空。</returns>
    bool IsEmpty();
}

/// <summary>按名字索引、保持插入序的条目表（上游 <c>NamedEntries</c>）。</summary>
/// <typeparam name="V">借来的值。</typeparam>
/// <remarks>
/// <para>
/// <b>三条语义各自都有一个坑。</b>
/// </para>
/// <list type="number">
/// <item><b>撤销是幂等且只撤自己那一次。</b> 先插入 <c>a</c>、撤销、再插入 <c>a</c>、
/// 又撤销第一次——最终 <c>a</c> 必须在。所以撤销闭包认的是**那一次插入的条目**，
/// 不是"名字为 a 的当前条目"。</item>
/// <item><b>迭代是活的，但只活在这一"代"里。</b> 拿到枚举器之后新增的条目要能看见；
/// 而表被清空之后又插入的新条目**不能**看见——上游为此在清空时换了一个 <c>Map</c>。</item>
/// <item><b>删除再插入会排到末尾。</b> 这与 <c>Map</c> 的语义一致，也是"名字唯一"
/// 这件事的必然结果：同名条目在表里的位置由**最近一次插入**决定。</item>
/// </list>
/// <para>
/// 第 2 条靠"代"实现：每次清空换一个新的条目列表，枚举器握住它出生时的那一代。
/// .NET 的 <c>List&lt;T&gt;</c> 版本号会让枚举在修改时抛异常，所以这里不能用它自带的枚举器，
/// 而是按下标读一个不校验版本号的视图。
/// </para>
/// </remarks>
public sealed class NamedEntries<V>
{
    private readonly Func<string, Exception> _duplicateError;
    private Generation _data = new();

    /// <summary>造一张按名字索引的表。</summary>
    /// <param name="duplicateError">同名插入时抛什么错；诊断文字归调用方。</param>
    /// <exception cref="ArgumentNullException"><paramref name="duplicateError"/> 为 <see langword="null"/>。</exception>
    public NamedEntries(Func<string, Exception> duplicateError)
    {
        ArgumentNullException.ThrowIfNull(duplicateError);

        _duplicateError = duplicateError;
    }

    /// <summary>这张表里还没有条目。</summary>
    public bool IsEmpty => _data.Index.Count == 0;

    /// <summary>插入一个唯一的名字。</summary>
    /// <param name="name">在本表内唯一的名字。</param>
    /// <param name="value">要保留的借来值。</param>
    /// <returns>只撤销这一次插入的幂等动作。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">这个名字已经在表里。</exception>
    public Action Insert(string name, V value)
    {
        ArgumentNullException.ThrowIfNull(name);

        var generation = _data;
        if (generation.Index.ContainsKey(name))
        {
            throw _duplicateError(name);
        }

        var entry = new Entry(name, value);
        generation.Index[name] = entry;
        generation.Items.Add(entry);

        return () =>
        {
            if (!entry.Active)
            {
                return;
            }

            entry.Active = false;
            generation.Index.Remove(name);

            // 只有"我这一代"清空了才换代：一个来自旧代的撤销不该把新代一起丢掉。
            if (generation.Index.Count == 0 && ReferenceEquals(_data, generation))
            {
                _data = new Generation();
            }
        };
    }

    /// <summary>读一个名字对应的值。</summary>
    /// <param name="name">要解析的名字。</param>
    /// <param name="value">保留的值；缺席时为 <see langword="default"/>。</param>
    /// <returns>是否命中。</returns>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out V value)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (_data.Index.TryGetValue(name, out var entry))
        {
            value = entry.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>某个名字在不在表里。</summary>
    /// <param name="name">要检查的名字。</param>
    /// <returns>是否在表里。</returns>
    public bool Has(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return _data.Index.ContainsKey(name);
    }

    /// <summary>按插入序迭代活着的名字（活视图，受"代"约束）。</summary>
    /// <returns>名字序列。</returns>
    public IEnumerable<string> Keys()
    {
        var generation = _data;
        for (var index = 0; index < generation.Items.Count; index++)
        {
            if (generation.Items[index].Active)
            {
                yield return generation.Items[index].Name;
            }
        }
    }

    /// <summary>按插入序迭代活着的条目（活视图，受"代"约束）。</summary>
    /// <returns>名值对序列。</returns>
    public IEnumerable<KeyValuePair<string, V>> Entries()
    {
        var generation = _data;
        for (var index = 0; index < generation.Items.Count; index++)
        {
            if (generation.Items[index].Active)
            {
                yield return new KeyValuePair<string, V>(
                    generation.Items[index].Name,
                    generation.Items[index].Value);
            }
        }
    }

    /// <summary>按插入序迭代活着的值（活视图，受"代"约束）。</summary>
    /// <returns>值序列。</returns>
    public IEnumerable<V> Values()
    {
        var generation = _data;
        for (var index = 0; index < generation.Items.Count; index++)
        {
            if (generation.Items[index].Active)
            {
                yield return generation.Items[index].Value;
            }
        }
    }

    /// <summary>一个条目；删除用 <see cref="Active"/> 打墓碑，顺序由列表位置保留。</summary>
    private sealed class Entry(string name, V value)
    {
        public string Name { get; } = name;

        public V Value { get; } = value;

        public bool Active { get; set; } = true;
    }

    /// <summary>一"代"条目：清空时整代换掉，于是旧的枚举器自然结束。</summary>
    private sealed class Generation
    {
        public List<Entry> Items { get; } = [];

        public Dictionary<string, Entry> Index { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>按注册身份区分、保持插入序的匿名条目表（上游 <c>AnonymousEntries</c>）。</summary>
/// <typeparam name="V">借来的值。</typeparam>
/// <remarks>
/// <b>相等的值仍然是两次注册。</b> 这里没有"名字"，身份就是插入时造出来的那个 token；
/// 于是同一个值注册两次、撤销其中一次，另一次必须还在。用字典以值为键会静默合并它们。
/// </remarks>
public sealed class AnonymousEntries<V>
{
    private Generation _data = new();

    /// <summary>这张表里还没有条目。</summary>
    public bool IsEmpty => _data.Live == 0;

    /// <summary>追加一个独立持有的值。</summary>
    /// <param name="value">要保留的借来值。</param>
    /// <returns>只撤销这一次追加的幂等动作。</returns>
    public Action Append(V value)
    {
        var generation = _data;
        var entry = new Entry(value);
        generation.Items.Add(entry);
        generation.Live++;

        return () =>
        {
            if (!entry.Active)
            {
                return;
            }

            entry.Active = false;
            generation.Live--;

            if (generation.Live == 0 && ReferenceEquals(_data, generation))
            {
                _data = new Generation();
            }
        };
    }

    /// <summary>按插入序迭代活着的值（活视图，受"代"约束）。</summary>
    /// <returns>值序列。</returns>
    public IEnumerable<V> Values()
    {
        var generation = _data;
        for (var index = 0; index < generation.Items.Count; index++)
        {
            if (generation.Items[index].Active)
            {
                yield return generation.Items[index].Value;
            }
        }
    }

    /// <summary>一个条目。</summary>
    private sealed class Entry(V value)
    {
        public V Value { get; } = value;

        public bool Active { get; set; } = true;
    }

    /// <summary>一"代"条目。</summary>
    private sealed class Generation
    {
        public List<Entry> Items { get; } = [];

        public int Live { get; set; }
    }
}

/// <summary>一个注册表的全局层与各作用域的精确层（上游 <c>ScopedLayers</c>）。</summary>
/// <typeparam name="L">层类型。</typeparam>
/// <remarks>
/// <para>
/// <b>读从不建层。</b> 上游把这条写在注释第一句：查询一个从没注册过东西的作用域，
/// 不应该在聚合里留下一具空壳。于是 <see cref="Peek"/> 与 <see cref="Merge{V}"/>
/// 都是只读的，唯一建层的入口是 <see cref="Effect"/>。
/// </para>
/// <para>
/// <b>注册的可见性与 effect 的所有权来自同一个上下文。</b> 这是整个模块最要紧的一处：
/// 用哪个 <see cref="Context"/> 注册，就决定了（一）它落在哪一层的表里，
/// （二）它的清理挂在哪个 fiber 上。两者必须同源，否则"作用域销毁了但注册还在"
/// 或者"注册销毁了但表里还留着"这两种症状都会出现，而它们都不报错。
/// </para>
/// <para>
/// <b>回收只在整层为空时发生。</b> 一次撤销之后要看"这一层全部的表是否都空了"，
/// 而不是"我刚删的那张表空了"。
/// </para>
/// </remarks>
public sealed class ScopeLayers<L>
    where L : class, IScopeLayer
{
    private readonly Func<object?, L> _createLayer;
    private readonly Action _onChange;
    private readonly Dictionary<object, L> _scoped = new(ReferenceEqualityComparer.Instance);

    /// <summary>造一个聚合，并立刻建出全局层。</summary>
    /// <param name="createLayer">造一层；参数是作用域键，<see langword="null"/> 表示全局。</param>
    /// <param name="onChange">注册或撤销之后的变更通知。</param>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <remarks><b>全局层是急建的</b>：它是每个人都会用到的那一层，懒建只会让第一次注册多一个分支。</remarks>
    public ScopeLayers(Func<object?, L> createLayer, Action onChange)
    {
        ArgumentNullException.ThrowIfNull(createLayer);
        ArgumentNullException.ThrowIfNull(onChange);

        _createLayer = createLayer;
        _onChange = onChange;
        Global = createLayer(null);
    }

    /// <summary>上下文全局层，随聚合一起建好。</summary>
    public L Global { get; }

    /// <summary>读一个已存在的精确作用域层，<b>不建层</b>。</summary>
    /// <param name="scope">精确作用域键；<see langword="null"/> 表示没有层。</param>
    /// <returns>已存在的作用域层；不存在时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>刻意不看父链。</b> 问"这个作用域自己的贡献"（它自己的限制、它自己的守卫）的人，
    /// 不该悄悄捡到祖先的——要继承就用 <see cref="ChainLayers"/>。
    /// </remarks>
    public L? Peek(object? scope) =>
        scope is not null && _scoped.TryGetValue(scope, out var layer) ? layer : null;

    /// <summary>沿父链读已存在的层，<b>最远的祖先在前</b>、精确作用域在最后。</summary>
    /// <param name="scope">观察作用域；<see langword="null"/> 表示没有任何层。</param>
    /// <returns>已存在的层，最近的排在最后；缺席的层跳过。</returns>
    /// <remarks>按返回顺序逐层施加，得到的就是"最近的作用域说了算"。</remarks>
    public IReadOnlyList<L> ChainLayers(object? scope)
    {
        var chain = ScopeGraph.ChainOf(scope);
        var layers = new List<L>(chain.Count);

        for (var index = chain.Count - 1; index >= 0; index--)
        {
            if (_scoped.TryGetValue(chain[index], out var layer))
            {
                layers.Add(layer);
            }
        }

        return layers;
    }

    /// <summary>把全局层与作用域链的影子条目合并成一张按插入序的生效表。</summary>
    /// <typeparam name="V">条目值类型。</typeparam>
    /// <param name="scope">观察作用域；<see langword="null"/> 表示只看全局。</param>
    /// <param name="pick">从一层里挑出要合并的那张名字表。</param>
    /// <returns>插入序的生效映射：同名条目由最近的作用域覆盖，**位置保留首次出现处**。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pick"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>位置保留不是巧合。</b> 上游用的是 <c>Map.set</c>：给已存在的键赋新值不改变它在
    /// 迭代序里的位置。换成"先删再插"会让被覆盖的名字跑到表尾，于是模型看到的工具顺序
    /// 会因为"某一个作用域覆盖了一个工具"而改变——而工具顺序是请求字节的一部分。
    /// </remarks>
    public OrderedDictionary<string, V> Merge<V>(object? scope, Func<L, NamedEntries<V>> pick)
    {
        ArgumentNullException.ThrowIfNull(pick);

        var merged = new OrderedDictionary<string, V>(StringComparer.Ordinal);
        foreach (var entry in pick(Global).Entries())
        {
            merged[entry.Key] = entry.Value;
        }

        foreach (var layer in ChainLayers(scope))
        {
            foreach (var entry in pick(layer).Entries())
            {
                merged[entry.Key] = entry.Value;
            }
        }

        return merged;
    }

    /// <summary>把一次同步的层变更挂到它的注册上下文上。</summary>
    /// <param name="ctx">决定"落在哪一层"与"清理挂在谁身上"的上下文。</param>
    /// <param name="action">原子的变更，返回它的同步撤销。</param>
    /// <param name="label">effect 标签（诊断用）。</param>
    /// <param name="notify">变更前后是否通知。</param>
    /// <returns>上下文给出的清理句柄。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>顺序是：建层 → 变更 → 通知；撤销时是：撤销 → 空则回收 → 通知。</b>
    /// 上游把它写成生成器，因为"通知抛错要回滚"这件事在 cordis 里是生成器的天然行为
    /// （抛出发生在 yield 之后，cordis 会跑已 yield 的清理条目）。本仓的
    /// <see cref="Context.Effect"/> 一次性返回清理条目，所以那条回滚要显式写出来——
    /// 见下面那个 <c>catch</c>：通知抛错时先手动跑一次清理，再把原始异常抛出去。
    /// </para>
    /// <para>
    /// <b>两条失败路径不同。</b> 造层或变更抛错时，若这一层是刚建出来且空的，
    /// 要把它从聚合里摘掉（否则留下空壳）；但若这一层**本来就存在**，它里面的东西
    /// 一个都不能动——那是别人的注册。
    /// </para>
    /// </remarks>
    public IEffectHandle Effect(
        Context ctx,
        Func<L, Action> action,
        string label,
        bool notify = true)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(action);

        var scope = ScopeGraph.Of(ctx);
        L layer = Global;
        var created = false;

        var handle = ctx.Effect(
            () =>
            {
                var undo = Setup();

                return new Effect.Disposer(() =>
                {
                    undo();
                    ReclaimIfEmpty(scope, layer);
                    if (notify)
                    {
                        _onChange();
                    }

                    return ValueTask.CompletedTask;
                });

                Action Setup()
                {
                    if (scope is null)
                    {
                        layer = Global;
                        return action(Global);
                    }

                    if (!_scoped.TryGetValue(scope, out var existing))
                    {
                        var fresh = _createLayer(scope);
                        _scoped[scope] = fresh;
                        created = true;
                        layer = fresh;
                    }
                    else
                    {
                        layer = existing;
                    }

                    try
                    {
                        return action(layer);
                    }
                    catch (Exception)
                    {
                        // 刚建出来、又什么都没装进去 → 摘掉，别留空壳。
                        if (created)
                        {
                            ReclaimIfEmpty(scope, layer);
                        }

                        throw;
                    }
                }
            },
            label);

        if (notify)
        {
            try
            {
                _onChange();
            }
            catch (Exception)
            {
                // 回滚：跑一次清理（它自己会再通知一次），然后把原始异常抛出去。
                handle.Dispose();
                throw;
            }
        }

        return handle;
    }

    /// <summary>整层空了才从聚合里摘掉；非作用域层（全局）永远留着。</summary>
    private void ReclaimIfEmpty(object? scope, L layer)
    {
        if (scope is not null && layer.IsEmpty())
        {
            _scoped.Remove(scope);
        }
    }
}
