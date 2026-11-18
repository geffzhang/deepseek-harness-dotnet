namespace Dsh.Cordis;

using System.Collections.Concurrent;

/// <summary>
/// 服务名的隔离作用域映射：名字 → 作用域标签。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是标签而不是"子上下文自带一份服务表"。</b> 上游的语义是：
/// 同一标签下的读与写落在同一份实现上，不同标签彼此不可见但可以共享同一个父实现。
/// 用标签（对象引用）表示作用域，正好一句话说完这件事；用"每个上下文一份表"则要额外维护继承规则，
/// 而且无法表达"两个不同分支 join 同一个作用域"（<c>isolate(name, label)</c> 的第二个参数就是干这个的）。
/// </para>
/// <para>
/// <b>根上首次 provide 时才建标签</b>（<c>ctx.root.isolate[name] ??= Symbol(name)</c>）。
/// 这一点决定了"没人 provide 的名字"没有标签，于是任何作用域查它都是 <c>null</c>——
/// 而不是一个"空作用域"，那会让"未提供"与"提供了空值"混为一谈。
/// </para>
/// <para>
/// 结构是写时复制的链：子作用域只持有自己那一条，查不到就沿父链上溯。
/// 因此 <c>Isolate</c> 是廉价的，也不需要在卸载时回滚。
/// </para>
/// </remarks>
public sealed class IsolateScope
{
    private IsolateScope? _parent;
    private readonly ConcurrentDictionary<string, object> _own;

    internal IsolateScope()
        : this(parent: null)
    {
    }

    private IsolateScope(IsolateScope? parent)
    {
        _parent = parent;
        _own = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);
    }

    private IsolateScope(IsolateScope parent, string name, object label)
        : this(parent)
    {
        _own[name] = label;
    }

    /// <summary>本层直接定义的映射（不含父链）。</summary>
    internal IReadOnlyDictionary<string, object> Own => _own;

    /// <summary>父作用域。</summary>
    internal IsolateScope? Parent => _parent;

    /// <summary>以给定父级与条目建一个单层作用域。</summary>
    /// <param name="parent">父作用域。</param>
    /// <param name="entries">本层映射。</param>
    /// <returns>作用域。</returns>
    /// <remarks>
    /// <b>只要一层。</b> 上游 <c>Object.create(parent)</c> 加若干次键赋值，得到的正是"父 + 一层自己的键"，
    /// 不会出现三层链。本仓必须保持同样的形状，因为 <see cref="Reset"/> 只会保留一层 own。
    /// </remarks>
    internal static IsolateScope Build(
        IsolateScope? parent,
        IEnumerable<KeyValuePair<string, object>> entries)
    {
        var scope = new IsolateScope(parent);
        foreach (var (name, label) in entries)
        {
            scope._own[name] = label;
        }

        return scope;
    }

    /// <summary>
    /// <b>就地换内容</b>：换父、清空本层、重填 —— 对象身份不变。
    /// </summary>
    /// <param name="newParent">新的父作用域。</param>
    /// <param name="entries">新的本层映射。</param>
    /// <remarks>
    /// <para>
    /// <b>身份不变这一条是必须的，不是风格。</b> 子上下文的作用域链里存着对父作用域的
    /// <b>引用</b>；如果父换成一个新对象，子就永远停在旧映射上——表现是"父组改了 isolate，
    /// 父自己生效了，子节点还读旧标签"。上游的 <c>swap</c> 正是为此存在：
    /// 它改的是那个被所有子级引用着的对象的<b>内容</b>。
    /// </para>
    /// <para>
    /// 也因此不能用"造一个新对象"来做这件事：新对象对已经建立的子链毫无影响。
    /// </para>
    /// </remarks>
    internal void Reset(IsolateScope? newParent, IEnumerable<KeyValuePair<string, object>> entries)
    {
        // **必须真的复制。** 调用方常用 `this.Own` 作为入参（换父但保留本层），
        // 而 `_own.Clear()` 就在下一行——不复制的话等于先清空再枚举一个空集合，映射全丢。
        var snapshot = entries.ToArray();

        _parent = newParent;
        _own.Clear();
        foreach (var (name, label) in snapshot)
        {
            _own[name] = label;
        }
    }

    /// <summary>查一个名字的作用域标签。</summary>
    /// <param name="name">服务名。</param>
    /// <returns>标签；未在任何一层定义时为 <see langword="null"/>。</returns>
    public object? this[string name]
    {
        get
        {
            for (var scope = this; scope is not null; scope = scope._parent)
            {
                if (scope._own.TryGetValue(name, out var label))
                {
                    return label;
                }
            }

            return null;
        }
    }

    /// <summary>创建一个只多了一条映射的子作用域。</summary>
    /// <param name="name">服务名。</param>
    /// <param name="label">作用域标签。</param>
    /// <returns>子作用域。</returns>
    public IsolateScope With(string name, object label)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(label);
        return new IsolateScope(this, name, label);
    }

    /// <summary>确保根作用域上这个名字有标签。</summary>
    /// <param name="name">服务名。</param>
    /// <returns>该名字最终使用的标签。</returns>
    /// <remarks>
    /// 只允许在根上调用。子作用域是只读视图，往里写会破坏"父看不到子"的隔离。
    /// </remarks>
    internal object EnsureRootLabel(string name)
    {
        if (_parent is not null)
        {
            throw new InvalidOperationException("isolate labels can only be created on the root scope");
        }

        if (!_own.TryGetValue(name, out var label))
        {
            _own[name] = label = new object();
        }

        return label;
    }
}

/// <summary>
/// 服务名的拦截配置映射：名字 → 配置。
/// </summary>
/// <remarks>
/// 同样写时复制。区别是这里允许存在值为 <see langword="null"/> 的条目——
/// 上游 <c>Inject.resolve</c> 把"声明了但没配置"记成 <c>null</c>，
/// 而"没声明"与"声明为 null"在 <c>resolveConfig</c> 里结果不同：前者不参与合并，后者参与但不贡献字段。
/// </remarks>
public sealed class InterceptScope
{
    private InterceptScope? _parent;
    private readonly Dictionary<string, object?> _own;

    internal InterceptScope()
        : this(parent: null)
    {
    }

    private InterceptScope(InterceptScope? parent)
    {
        _parent = parent;
        _own = new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    private InterceptScope(InterceptScope parent, string name, object? config)
        : this(parent)
    {
        _own[name] = config;
    }

    /// <summary>本层直接定义的映射（不含父链）。</summary>
    internal IReadOnlyDictionary<string, object?> Own => _own;

    /// <summary>查一个名字的拦截配置。</summary>
    /// <param name="name">服务名。</param>
    /// <returns>配置；未定义时为 <see langword="null"/>。</returns>
    public object? this[string name]
    {
        get
        {
            for (var scope = this; scope is not null; scope = scope._parent)
            {
                if (scope._own.TryGetValue(name, out var config))
                {
                    return config;
                }
            }

            return null;
        }
    }

    /// <summary>判断某一层是否直接声明了这个名字（用于区分"未声明"与"声明为 null"）。</summary>
    /// <param name="name">服务名。</param>
    /// <returns>声明过则为 <see langword="true"/>。</returns>
    public bool Declares(string name)
    {
        for (var scope = this; scope is not null; scope = scope._parent)
        {
            if (scope._own.ContainsKey(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>创建一个只多了一条映射的子作用域。</summary>
    /// <param name="name">服务名。</param>
    /// <param name="config">拦截配置。</param>
    /// <returns>子作用域。</returns>
    public InterceptScope With(string name, object? config)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new InterceptScope(this, name, config);
    }

    /// <summary>以给定父级与条目建一个单层作用域。</summary>
    /// <param name="parent">父作用域。</param>
    /// <param name="entries">本层映射。</param>
    /// <returns>作用域。</returns>
    internal static InterceptScope Build(
        InterceptScope? parent,
        IEnumerable<KeyValuePair<string, object?>> entries)
    {
        var scope = new InterceptScope(parent);
        foreach (var (name, config) in entries)
        {
            scope._own[name] = config;
        }

        return scope;
    }

    /// <summary>就地换内容：换父、清空本层、重填 —— 对象身份不变。</summary>
    /// <param name="newParent">新的父作用域。</param>
    /// <param name="entries">新的本层映射。</param>
    /// <remarks>理由与 <see cref="IsolateScope.Reset"/> 完全相同：子上下文持有的是本对象的引用。</remarks>
    internal void Reset(InterceptScope? newParent, IEnumerable<KeyValuePair<string, object?>> entries)
    {
        // 先复制：调用方可能把 `Own` 自身作为入参，而下一行就 `Clear()`。
        var snapshot = entries.ToArray();

        _parent = newParent;
        _own.Clear();
        foreach (var (name, config) in snapshot)
        {
            _own[name] = config;
        }
    }

    /// <summary>
    /// 沿父链收集某个名字的拦截配置，<b>根在前、叶在后</b>。
    /// </summary>
    /// <param name="name">服务名。</param>
    /// <returns>各层的配置值（可能含 <see langword="null"/>）。</returns>
    /// <remarks>
    /// <para>
    /// <b>顺序就是这个方法的全部意义。</b> 上游的 <c>Service[resolveConfig]</c> 用 <c>unshift</c> 把
    /// 靠近叶子的配置放到前面，于是按从左到右合并时<b>越靠近依赖方的配置越优先</b>。
    /// 反过来（根优先）会让内层组件永远改不动外层给它的默认值。
    /// </para>
    /// <para>
    /// <b>值为 <see langword="null"/> 的条目要保留。</b> 上游 <c>Object.assign({}, null)</c> 什么也不做，
    /// 但"有这个条目"与"没这个条目"在链上位置不同——先收齐再合并，才能让上层的一条覆盖下层的一条。
    /// </para>
    /// </remarks>
    internal IReadOnlyList<object?> ChainFor(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        var chain = new List<object?>();
        var scope = this;
        while (scope is not null)
        {
            if (scope._own.TryGetValue(name, out var config))
            {
                chain.Insert(0, config);
            }

            scope = scope._parent;
        }

        return chain;
    }

    /// <summary>把一个名字到配置的映射合并进一个副本。</summary>
    /// <param name="entries">要合并的条目。</param>
    /// <returns>合并后的作用域。</returns>
    internal InterceptScope Merged(IEnumerable<KeyValuePair<string, object?>> entries)
    {
        var result = this;
        foreach (var (name, config) in entries)
        {
            result = result.With(name, config);
        }

        return result;
    }
}
