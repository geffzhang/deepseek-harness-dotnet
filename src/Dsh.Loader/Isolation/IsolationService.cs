namespace Dsh.Loader;

using Dsh.Cordis;

/// <summary>
/// 让配置里的 <c>isolate</c> 与 <c>intercept</c> 真正生效（上游 <c>config/isolate.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它解决一个具体问题：两个组里都提供 <c>compaction</c>，怎么保证各自用各自的。</b>
/// 配置里写 <c>isolate: { compaction: true }</c> 就是这个意思。做法是把"服务名 → 实现"
/// 这条边拆成"服务名 → 标签 → 实现"：标签由本服务分配，同一个节点下的读与写落在同一个标签上，
/// 不同节点拿到不同标签，于是查不到对方的实现。
/// </para>
/// <para>
/// <b>三件事必须一起做，少一件就有一半场景错：</b>
/// </para>
/// <list type="number">
/// <item><description>重载前按新声明重建映射（否则新加的 <c>isolate</c> 不生效）；</description></item>
/// <item><description>重载后把"仍在本子树内提供的实现"从旧标签搬到新标签（否则改一次声明就把服务杀掉，
/// 订阅者手里的引用变成悬空）；</description></item>
/// <item><description>通知那些"绑定在旧/新标签上"的 fiber（子树内的会随重载自己重建，所以要按符号反选）。</description></item>
/// </list>
/// <para>
/// <b>与上游最实质的差异是"归属判定"的表达方式。</b> 上游在上下文对象上挂一个 Symbol 世代替换标记
/// （<c>entry.ctx[delim]</c>），谁的原型链通向它就读到同一个标记，于是 <c>impl.fiber.ctx[delim]</c>
/// 相等于"这个实现是我这棵子树提供的"。C# 的 <see cref="Context.Parent"/> 链不携带属性，
/// 所以直接问"这个上下文在不在我这棵子树里"（<see cref="ReflectService.IsWithin"/>）——
/// 两者回答的是同一个问题，只是上游比较两个 Symbol、本仓走一次祖先链。
/// </para>
/// <para>
/// <b>标签是"就地换内容"的，不是"换对象"。</b> 子上下文持有的是作用域对象的引用，
/// 换对象等于让它们永远停在旧映射上——见 <see cref="IsolateScope.Reset"/>。
/// </para>
/// </remarks>
public sealed class IsolationService
{
    private readonly EntryTree _tree;
    private readonly Dictionary<string, GlobalRealm> _realms = new(StringComparer.Ordinal);

    /// <summary>
    /// 曾经发生过变化的服务名集合（上游模块级的 <c>delims</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它必须跨节点累积，这是照抄上游的可观测后果。</b> 每轮要看的名字是"本轮声明了的" ∪ "历史上变过的"：
    /// 只看前者会漏掉"这一轮把某条 <c>isolate</c> 删掉了"的情况——那一条恰恰最需要处理（标签即将消失）。
    /// </para>
    /// <para>
    /// <b>于是上游有个不对称：某条声明第一次被删除时不会被处理，第二次才会。</b>
    /// 因为集合是"变过之后"才加进去的，而删除动作发生时它还没进集合。这不是本仓引入的偏差，
    /// 原样保留的理由是它可观测：同一份配置改动序列在两边留下相同的标签集合。
    /// 顺手"修好"它会让本仓在这一点上不再是 dsh 的等价物。
    /// </para>
    /// </remarks>
    private readonly HashSet<string> _delims = new(StringComparer.Ordinal);

    /// <summary>把隔离能力挂到一棵树上。</summary>
    /// <param name="tree">配置树。</param>
    public IsolationService(EntryTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        _tree = tree;

        // 上游是 `ctx.plugin(isolate)`，钩子随 Loader 的 fiber 卸载。
        // 本仓挂在树自己的根上下文上：树的寿命就是这些钩子的寿命。
        //
        // **不能用 global: true。** 本仓的事件过滤只服务于 `internal/service` 那次分发，
        // 普通事件是所有监听器都收——多树（嵌套配置树）场景里，外层树的钩子会收到内层树的事件。
        // 所以每个钩子第一件事就是确认"这个节点属于我这棵树"。
        tree.Context.On(LoaderEvents.EntryInit, OnEntryInit);
        tree.Context.On(LoaderEvents.PatchContext, OnPatchContext);
        tree.Context.On(LoaderEvents.PartialDispose, OnPartialDispose);
    }

    /// <summary>当前活着的命名隔离域数量（诊断与回收测试用）。</summary>
    public int GlobalRealmCount => _realms.Count;

    /// <summary>查一个节点上某个服务的隔离标签。</summary>
    /// <param name="entry">节点。</param>
    /// <param name="name">服务名。</param>
    /// <param name="create">是否创建并记住标签。</param>
    /// <returns>标签；该节点没有隔离这个名字时为 <see langword="null"/>。</returns>
    public object? Access(Entry entry, string name, bool create = false)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (entry.Options.Isolate is not { } declared || !declared.TryGetValue(name, out var raw))
        {
            return null;
        }

        Realm? realm = raw switch
        {
            // `isolate: { x: true }` → 本节点独享。realm 挂在节点上，随节点消失，无需回收。
            true => entry.Realm ??= new LocalRealm(entry),

            // `isolate: { x: 'shared' }` → 同名共享。realm 比节点活得久，需要显式回收。
            string label => ResolveGlobalRealm(label, create),

            // 其它值（含 false）等于"没声明"：校验层会拒掉 false，这里只是不猜。
            _ => null,
        };

        return realm?.Access(name, create);
    }

    /// <summary>
    /// 给节点配上"自己的一层"作用域（上游 <c>loader/entry-init</c> 钩子的全部内容）。
    /// </summary>
    /// <param name="args">事件参数，第一个是节点。</param>
    /// <returns>恒为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>不这样做的话，节点改隔离声明会顺手改掉父组的映射。</b> 节点上下文默认与父组共用同一个
    /// 作用域对象（<see cref="Context.Extend"/> 只换 fiber），而 <see cref="IsolateScope.Reset"/>
    /// 改的是对象内容。共用 + 就地改 = 把父的映射一起改掉。
    /// </remarks>
    private object? OnEntryInit(object?[] args)
    {
        if (args[0] is Entry entry && ReferenceEquals(entry.Tree, _tree))
        {
            entry.Ctx.GiveOwnScopes();
        }

        return null;
    }

    /// <summary>
    /// 重建节点的隔离/拦截映射，然后重载，再把实现搬过去、最后通知外部依赖者。
    /// </summary>
    /// <param name="args">事件参数：节点、<c>next</c>。</param>
    /// <returns><c>next</c> 的返回值。</returns>
    /// <remarks>
    /// <b>七步的顺序是契约。</b> 换一步就会落在不同的失败形态上：
    /// 先搬实现再重载，新 fiber 会读到旧标签；先通知再搬，被通知的 fiber 刷新时拿到的还是旧实现。
    /// </remarks>
    private object? OnPatchContext(object?[] args)
    {
        var entry = (Entry)args[0]!;
        var next = (Func<object?>)args[^1]!;

        // 不是我的节点：直接放行，别去碰别人的作用域。
        if (!ReferenceEquals(entry.Tree, _tree))
        {
            return next();
        }

        var parent = entry.Parent.Ctx;

        // 第 1 步：算出"本层该有哪些映射"。
        // 只算本层——父的那一份由作用域链提供（上游 `Object.create(parent.ctx[isolate])`）。
        var isolate = new Dictionary<string, object>(StringComparer.Ordinal);
        if (entry.Options.Isolate is { } declared)
        {
            foreach (var name in declared.Keys)
            {
                if (Access(entry, name, create: true) is { } tag)
                {
                    isolate[name] = tag;
                }
            }
        }

        var intercept = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (entry.Options.Intercept is { } intercepts)
        {
            foreach (var (name, config) in intercepts)
            {
                intercept[name] = config;
            }
        }

        // 第 2 步：算出哪些名字的标签真的变了，以及它们在服务表里的实现。
        var changes = new List<IsolateChange>();
        foreach (var name in CandidateNames(isolate))
        {
            var before = entry.Ctx.IsolateMap[name];
            var after = isolate.TryGetValue(name, out var own) ? own : parent.IsolateMap[name];
            if (ReferenceEquals(before, after))
            {
                continue;
            }

            _delims.Add(name);

            // 上游这里两个标签都会看一遍，但"第一个找到的实现"决定一切：
            // 它先看旧标签，再看新标签，且在"这个实现在我子树外"处立刻停下。
            // 净效果就是下面这三行。
            var beforeImpl = before is null ? null : entry.Ctx.Reflect.Find(before);
            var afterImpl = after is null ? null : entry.Ctx.Reflect.Find(after);
            if (beforeImpl is null && afterImpl is null)
            {
                // 一个实现都没有的名字不进 diff：没东西可搬，也没有依赖者需要为它醒来。
                continue;
            }

            // `flag1 === flag2`：找到的那个实现是不是在本子树里提供的。
            var source = beforeImpl ?? afterImpl!;
            var inside = ReflectService.IsWithin(source.Fiber.Ctx, entry.Ctx);
            changes.Add(new IsolateChange(name, before, after, inside));
        }

        // 第 3 步：就地换内容（**不是**换对象），先隔离、后拦截。
        entry.Ctx.IsolateMap.Reset(parent.IsolateMap, isolate);
        entry.Ctx.InterceptMap.Reset(parent.InterceptMap, intercept);

        // 第 4 步：重载。换父也在这里面（上游 `setPrototypeOf(ctx, parent.ctx)`）。
        var result = next();

        // 第 5 步：把"仍在我这棵子树里提供的实现"搬到新标签下。
        foreach (var change in changes)
        {
            if (!change.ProvidedHere || change.Before is not { } from || change.After is not { } to)
            {
                continue;
            }

            entry.Ctx.Reflect.TryMoveIsolated(from, to, entry.Ctx);
        }

        // 第 6 步：通知那些绑定在旧/新标签上的 fiber。
        if (changes.Count > 0)
        {
            Notify(entry, changes);
        }

        // 第 7 步在上游是"清掉不再需要的 delim 标记"。本仓没有 delim 标记，
        // 归属判定直接走祖先链，所以没有对应动作——不是漏了。

        return result;
    }

    /// <summary>本轮要看哪些名字：本轮声明了的 ∪ 历史上变过的。</summary>
    /// <param name="isolate">本轮的本层映射。</param>
    /// <returns>名字集合。</returns>
    private IEnumerable<string> CandidateNames(IReadOnlyDictionary<string, object> isolate)
    {
        var names = new HashSet<string>(isolate.Keys, StringComparer.Ordinal);
        names.UnionWith(_delims);
        return names;
    }

    /// <summary>
    /// 通知依赖了这些服务、且受这次标签变化影响的 fiber。
    /// </summary>
    /// <param name="entry">发生变化的节点。</param>
    /// <param name="changes">本轮的标签变化。</param>
    /// <remarks>
    /// <para>
    /// <b>筛选条件是上游那个布尔表达式的直译：</b>
    /// <c>(symbol1 === symbol3 || symbol2 === symbol3) &amp;&amp; (flag1 === flag3) !== (flag1 === flag2)</c>。
    /// 其中 <c>symbol3</c> 是依赖者实际看到的标签，<c>flag3</c> 问的是"依赖者在不在本子树里"。
    /// </para>
    /// <para>
    /// <b>它分成两种互补的情形，而不是"只通知子树外"：</b>
    /// 实现在本子树内时，通知子树<b>外</b>那些绑在旧/新标签上的；
    /// 实现在子树外时，通知子树<b>内</b>的那些。后者看起来多余（子树内的正要重载），
    /// 但实现来自父作用域时，重载不会重新提供它——依赖者必须被单独唤醒一次。
    /// </para>
    /// </remarks>
    private void Notify(Entry entry, IReadOnlyList<IsolateChange> changes)
    {
        var names = new List<string>(changes.Count);
        var byName = new Dictionary<string, IsolateChange>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            names.Add(change.Name);
            byName[change.Name] = change;
        }

        // 用树自己的上下文当发起方：上游用的是 `isolate()` 插件所在的那个 ctx，
        // 而不是被改的节点——它决定 `internal/service` 事件里那个"根链上的实现"取到哪一个。
        _tree.Context.Reflect.Notify(
            _tree.Context,
            names,
            (ctx, name) =>
            {
                var change = byName[name];
                var actual = ctx.IsolateMap[name];
                var related = ReferenceEquals(change.Before, actual) || ReferenceEquals(change.After, actual);
                var dependentInside = ReflectService.IsWithin(ctx, entry.Ctx);
                return related && dependentInside != change.ProvidedHere;
            });
    }

    /// <summary>处理节点被移除 / 重载时的命名域回收。</summary>
    /// <param name="args">事件参数：节点、旧配置、是否仍在用。</param>
    /// <returns>恒为 <see langword="null"/>。</returns>
    private object? OnPartialDispose(object?[] args)
    {
        var entry = (Entry)args[0]!;
        var legacy = (EntryOptions)args[1]!;
        var active = args[2] is true;

        if (!ReferenceEquals(entry.Tree, _tree) || legacy.Isolate is not { } declared)
        {
            return null;
        }

        foreach (var (name, raw) in declared)
        {
            // 本地域的标签挂在节点上，节点没了标签就没人引用，不需要回收。
            if (raw is not string label)
            {
                continue;
            }

            // 重载且新声明还写着同一个标签：这个 realm 仍在被本节点使用。
            if (active
                && entry.Options.Isolate is { } now
                && now.TryGetValue(name, out var still)
                && still is string stillLabel
                && string.Equals(stillLabel, label, StringComparison.Ordinal))
            {
                continue;
            }

            if (!_realms.TryGetValue(label, out var realm))
            {
                continue;
            }

            // 还有别的节点在引用这个 realm 吗？
            //
            // **这里用 return 而不是 continue，是照抄上游。** 后果不是错，而是"推迟"：
            // 一个标签还有人用时，后面的标签这一轮都跳过回收，等下一次 partial-dispose 再试。
            // 照抄的理由是它可观测——同一份配置在两边得到相同的 realm 存活集合。
            foreach (var other in _tree.Entries())
            {
                if (other.Options.Isolate is { } map
                    && map.TryGetValue(name, out var value)
                    && value is string otherLabel
                    && string.Equals(otherLabel, realm.Label, StringComparison.Ordinal))
                {
                    return null;
                }
            }

            realm.Delete(name);
            if (realm.Size == 0)
            {
                _realms.Remove(realm.Label);
            }
        }

        return null;
    }

    private GlobalRealm? ResolveGlobalRealm(string label, bool create)
    {
        if (_realms.TryGetValue(label, out var realm))
        {
            return realm;
        }

        if (!create)
        {
            return null;
        }

        realm = new GlobalRealm(label);
        _realms[label] = realm;
        return realm;
    }

    /// <summary>一次标签变化。</summary>
    /// <param name="Name">服务名。</param>
    /// <param name="Before">旧标签。</param>
    /// <param name="After">新标签。</param>
    /// <param name="ProvidedHere">受影响的那个实现是否由本子树提供。</param>
    private sealed record IsolateChange(string Name, object? Before, object? After, bool ProvidedHere);
}
