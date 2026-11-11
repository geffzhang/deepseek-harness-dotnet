namespace Dsh.Loader;

using System.Runtime.CompilerServices;
using Dsh.Cordis;
using Dsh.Cosmokit;

/// <summary>上下文 → 它所属的配置节点（上游的 <c>Symbol.for('cordis.entry')</c>）。</summary>
/// <remarks>
/// <para>
/// 上游把 entry 挂在上下文的 symbol 属性上（<c>ctx[Entry.key]</c>），于是"这个上下文属于哪个 entry"
/// 是一次属性读取。C# 里 Context 是密封类且不打算为 loader 开一个公开槽位，
/// 所以关系放在一张弱表里：键是上下文，值是 entry。
/// </para>
/// <para>
/// <b>必须是弱键。</b> entry 被移除后，它的上下文可能还被别处短暂持有（fiber 的清理链、
/// 事件里的参数），用强引用表就等于把整棵已删的子树钉在内存里——而配置树是会被反复重写的，
/// 那种泄漏在长时间运行的进程里会稳定增长。
/// </para>
/// </remarks>
internal static class EntryRegistry
{
    private static readonly ConditionalWeakTable<Context, Entry> Table = new();

    /// <summary>把上下文与节点关联起来。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="entry">节点。</param>
    public static void Attach(Context ctx, Entry entry) => Table.Add(ctx, entry);

    /// <summary>查上下文所属的节点。</summary>
    /// <param name="ctx">上下文。</param>
    /// <returns>节点；不属于任何节点时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>问的是"这个上下文属于谁"，不是"这个 fiber 是谁建的"。</b> 两者在大多数地方重合，
    /// 但组是个例外：组的上下文就是承载它的那个节点的上下文（组没有自己的 fiber 层），
    /// 此时沿 fiber 找会走到树外面去。直接查上下文不会有这个问题。
    /// </remarks>
    public static Entry? Of(Context? ctx) =>
        ctx is not null && Table.TryGetValue(ctx, out var entry) ? entry : null;

    /// <summary>沿父链找"这个上下文最终属于哪个节点"。</summary>
    /// <param name="ctx">上下文。</param>
    /// <returns>节点；整条链都不属于任何节点时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么要一路往上找，而不是只问一层。</b> 上游问的是 <c>fiber.entry</c>——一个挂在 fiber 上的字段，
    /// 由 <c>internal/plugin</c> 钩子在"这个 fiber 的父上下文有 entry"时补上。于是插件自己的上下文
    /// （节点上下文的子级）也能回答出"我属于哪个节点"。
    /// </para>
    /// <para>
    /// 本仓把关系放在弱表里，只登记节点自己的上下文，所以子级要靠走父链补上这一段。
    /// 两者回答的是同一个问题：<b>这个上下文是被哪一行配置带起来的</b>。
    /// </para>
    /// </remarks>
    public static Entry? Owning(Context? ctx)
    {
        for (var current = ctx; current is not null; current = current.Parent)
        {
            if (Of(current) is { } entry)
            {
                return entry;
            }
        }

        return null;
    }
}

/// <summary>
/// 配置树里的一个节点（上游 <c>Entry</c>）：一条插件配置 + 它对应的运行中 fiber。
/// </summary>
/// <remarks>
/// <para>
/// <b>节点不等于插件。</b> 节点是配置里的一行；插件是那一行解析出来的可执行体。
/// 同一行配置在重载过程中会经历"卸载旧 fiber、加载新 fiber"，而节点对象本身不变——
/// 这正是配置树能保持稳定的原因，也是 <see cref="Options"/> 必须留在节点上而不是 fiber 上的原因。
/// </para>
/// <para>
/// <b>三类状态要分清</b>，混起来就会写出"看起来对、边界全错"的重载：
/// </para>
/// <list type="bullet">
/// <item><description><see cref="Options"/>：配置**想要**什么（磁盘上的那一行）；</description></item>
/// <item><description><see cref="Fiber"/>：**正在跑**的是什么（可能落后于 Options，比如禁用中）；</description></item>
/// <item><description><see cref="InitTask"/>：**正在加载**的是什么（去重用的进行中任务）。</description></item>
/// </list>
/// </remarks>
public sealed class Entry
{
    internal Entry(EntryTree tree)
    {
        Tree = tree;
        Ctx = tree.Context.Extend();
        EntryRegistry.Attach(Ctx, this);
        Ctx.Emit(LoaderEvents.EntryInit, this);
    }

    /// <summary>所属的配置树。</summary>
    public EntryTree Tree { get; }

    /// <summary>本节点的上下文（子插件都在它下面创建）。</summary>
    public Context Ctx { get; }

    /// <summary>当前运行中的 fiber；未加载或已卸载时为 <see langword="null"/>。</summary>
    public Fiber? Fiber { get; private set; }

    /// <summary>所属的组。</summary>
    public EntryGroup Parent { get; internal set; } = null!;

    /// <summary>本节点的配置。</summary>
    public EntryOptions Options { get; private set; } = new();

    /// <summary>本节点作为组时的子组（<c>group: true</c> 才有）。</summary>
    public EntryGroup? Subgroup { get; internal set; }

    /// <summary>本节点作为嵌套配置树时的子树。</summary>
    public EntryTree? Subtree { get; internal set; }

    /// <summary>本节点独有的隔离域（只有声明了 <c>isolate: { x: true }</c> 才会被创建）。</summary>
    internal LocalRealm? Realm { get; set; }

    /// <summary>进行中的加载任务（去重用）。</summary>
    internal Task? InitTask { get; set; }

    /// <summary>
    /// 本节点在整棵树里的完整 id（含嵌套前缀）。
    /// </summary>
    /// <remarks>
    /// 嵌套树的 id 要带上前缀，否则两层树里同名的 <c>abc</c> 在命令行上无法区分。
    /// 前缀来自"承载这棵树的那棵树"所挂的节点——<b>而不是</b>这棵树的根组，
    /// 因为根组本身不对应任何 entry。
    /// </remarks>
    public string Id
    {
        get
        {
            var id = Options.Id ?? string.Empty;
            var owner = EntryRegistry.Of(Parent.Tree.Context);
            return owner is null ? id : owner.Id + EntryTree.Separator + id;
        }
    }

    /// <summary>
    /// 是否禁用：<b>自己或任一祖先</b>被禁用即禁用。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>组永远不算禁用。</b> 组是容器，禁用一个组的效果是它下面所有节点都禁用，
    /// 而组自己不是一个"运行中的东西"，说它被禁用没有意义——更糟的是，
    /// 若把组判成禁用，组的 fiber 就不会建，于是子节点连"检查自己是否禁用"的机会都没有。
    /// </para>
    /// <para>
    /// <b>向上走的链是"组的父节点"，不是"组的每一个祖先上下文"。</b> 沿
    /// <c>Parent.Ctx.Fiber</c> 找到的节点正是"这个组被谁承载"，一路走到根。
    /// </para>
    /// </remarks>
    public bool Disabled
    {
        get
        {
            if (Options.IsGroup)
            {
                return false;
            }

            Entry? entry = this;
            while (entry is not null)
            {
                if (IsDisabledBy(entry.Options))
                {
                    return true;
                }

                entry = EntryRegistry.Of(entry.Parent.Ctx);
            }

            return false;
        }
    }

    /// <summary>等待本节点的加载任务与 fiber 的生命周期任务。</summary>
    /// <returns>一个代表"这一行彻底稳定下来"的任务。</returns>
    public Task? PendingTask => InitTask ?? Fiber?.Inertia;

    /// <summary>如果还没跑起来就跑起来（禁用时跳过）。</summary>
    /// <returns>完成。</returns>
    public async Task RefreshAsync()
    {
        if (Fiber is not null)
        {
            return;
        }

        if (Disabled)
        {
            return;
        }

        await InitAsync().ConfigureAwait(false);
    }

    /// <summary>应用一次配置修改，必要时重启。</summary>
    /// <param name="patch">修改。</param>
    /// <param name="create">是否整体替换（新建时用）。</param>
    /// <param name="force">改动为空时是否也走一遍上下文重建。</param>
    /// <returns>完成。</returns>
    public async Task UpdateAsync(EntryOptionsPatch patch, bool create = false, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(patch);

        var legacy = Options;

        // 第 1 步：合并配置。
        Options = create ? patch.ApplyTo(new EntryOptions()) : patch.ApplyTo(Options);

        // 让组里的那份声明也看到新值：写回配置文件读的是组，不是这里。
        // 少了这一行，改动只活在运行时，磁盘上永远是旧的那份。
        Parent?.ReplaceOptions(Options);

        // 第 2 步：禁用就卸载，不再往下走。
        if (Disabled)
        {
            if (Fiber is { } disabledFiber)
            {
                await disabledFiber.DisposeAsync().ConfigureAwait(false);
            }

            return;
        }

        // 第 3 步：只有正在跑的节点才谈得上"要不要重启"。
        if (Fiber?.Uid is null)
        {
            await InitAsync().ConfigureAwait(false);
            return;
        }

        var fiber = Fiber;
        var changes = ChangedKeys(Options, legacy);

        // **volatile-only 的四个条件缺一不可**，见 CommitVolatile 的注释。
        var volatileOnly =
            changes.Count == 1
            && string.Equals(changes[0], "config", StringComparison.Ordinal)
            && fiber.State == FiberState.Active
            && IsContextUnmodified()
            && ConfigDiff.EqualExceptVolatile(legacy.Config, Options.Config, fiber.Runtime?.Config);

        if (volatileOnly)
        {
            // 先把新的原始配置记下来：候选值最终要来自"用户真正写的那份"。
            fiber.SetRawConfig(Options.Config);
        }

        var pending = volatileOnly && CommitVolatile(fiber) ? [] : changes;
        if (pending.Count == 0 && !force)
        {
            return;
        }

        Ctx.Emit(LoaderEvents.PartialDispose, this, legacy, true);
        PatchContext(pending);
    }

    /// <summary>
    /// 把新配置里 volatile 字段的值提交进运行中的引用。
    /// </summary>
    /// <param name="fiber">运行中的 fiber。</param>
    /// <returns>
    /// <see langword="true"/> 表示"普通值确实没变，已经处理完（或没什么可处理）"；
    /// <see langword="false"/> 表示普通值变了，调用方要走普通重载。
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>顺序是契约</b>，换一步都会让失败落在不同的位置上：
    /// </para>
    /// <list type="number">
    /// <item><description>先从运行中的配置里收集稳定引用；没有引用就直接成功（这个 entry 没人用 volatile）。</description></item>
    /// <item><description>再算候选值。<b>算不出来就记日志并"成功"返回</b>——因为此时运行中的引用完好无损，
    /// 而配置里那份坏的留到下次激活时再报（那才是它该报错的地方）。</description></item>
    /// <item><description>然后比"除 volatile 之外的普通值"。<b>变了就返回 false</b>，把决定权交回普通重载。</description></item>
    /// <item><description>最后逐个比较引用快照，真的不同才 <see cref="VolatileRef.Update"/>，并记下路径。</description></item>
    /// </list>
    /// <para>
    /// <b>通知失败不算失败。</b> 所有值在通知之前就已经提交完了，此时抛出去只会让调用方
    /// 以为"没提交"从而再来一次——那是重复提交。所以监听器异常只记日志。
    /// </para>
    /// </remarks>
    private bool CommitVolatile(Fiber fiber)
    {
        var references = VolatileRef.Entries(fiber.Config);
        if (references.Count == 0)
        {
            return true;
        }

        object? candidate;
        try
        {
            candidate = fiber.ResolveConfig(Options.Config);
        }
        catch (Exception error)
        {
            Ctx.Logger.Error(error);
            return true;
        }

        // 这行与下面那行**隔四行、语义相反**：这里比的是"装着引用的配置"，
        // 靠 DeepEqual 的引用短路把 volatile 字段视为永远没变；
        // 下面那行比的是 ref.Get() 取出来的快照内容，短路根本不参与。
        if (!CosmoValues.DeepEqual(fiber.Config, candidate, strict: true))
        {
            Ctx.Logger.Log(
                LogLevel.Debug,
                $"ordinary config values of {Options.Id} changed together with volatile values; "
                + "falling back to the ordinary update");
            return false;
        }

        var changedPaths = new List<IReadOnlyList<string>>();
        foreach (var (path, reference) in references)
        {
            var source = ReadPath(candidate, path);
            if (source is not VolatileRef incoming)
            {
                // 新配置里这个位置不再是稳定引用（比如 volatile 标记被去掉了）。
                // 那不是"值没变"，而是形状变了，必须走普通重载。
                return false;
            }

            if (CosmoValues.DeepEqual(reference.Get(), incoming.Get(), strict: true))
            {
                continue;
            }

            VolatileRef.Update(reference, incoming);
            changedPaths.Add(path);
        }

        if (changedPaths.Count == 0)
        {
            return true;
        }

        // 只通知"这个 fiber 自己"：上游造一个带 filter 的上下文再 emit。
        var self = fiber.Ctx.CreateChild(
            fiber.Ctx.Fiber,
            fiber.Ctx.IsolateMap,
            fiber.Ctx.InterceptMap,
            target => ReferenceEquals(target.Fiber, fiber));

        try
        {
            fiber.Ctx.Events.Emit(self, LoaderEvents.VolatileUpdate, [changedPaths]);
        }
        catch (Exception error)
        {
            Ctx.Logger.Error(error);
        }

        return true;
    }

    /// <summary>把插件改过的新配置写回本节点的声明与持久层。</summary>
    /// <param name="config">插件给出的新配置。</param>
    /// <remarks>
    /// <para>
    /// <b>它只在"插件自己调了 <c>ctx.Update(config)</c>"这条路上被调用</b>（<see cref="Loader"/> 的
    /// <c>internal/update</c> 钩子）。配置树驱动的更新不走这里——那条路上的 <see cref="Options"/>
    /// 已经是新的了，再写一次会把自己刚写的东西覆盖成旧值。
    /// </para>
    /// <para>
    /// 上游这里还会先过 schema 的 <c>simplify</c>，把规范化后的配置还原成"用户写得出来的形状"
    /// （比如把默认值去掉）。本仓没做 <c>simplify</c>（B0.5 的切片），等价于"这个 schema 没有 simplify"。
    /// ⚠️ **§374 时效标注**：上面是 §106 时点快照，按 §337 保留作历史。
    /// <c>SchemaNode.Simplify</c> 与 <c>Loader.OnUpdateWriteBack</c> 的接线已由 §374 落地；
    /// 本方法仍只收「已经简化过的值」，不在这里做第二遍 ——
    /// 与上游 <c>unparse.call(Config, config)</c> 在钩子层、<c>entry.options.config =</c> 在树层同形。
    /// </para>
    /// </remarks>
    internal void SetConfigFromPlugin(object? config)
    {
        Options = Options with { Config = config };
        Parent.ReplaceOptions(Options);
        Parent.Tree.Write();
    }

    /// <summary>把本节点标成禁用并写回持久层。</summary>
    /// <remarks>
    /// <b>"插件把自己卸载了"要落回配置。</b> 插件里调 <c>ctx.Fiber.Dispose()</c> 的意图是"别再跑我"；
    /// 不写回的话下一次加载它又回来了，用户会以为禁用没生效。
    /// 同时清掉表达式形式的禁用源——否则 <c>disabled: !!js ...</c> 会盖住刚写下的 <c>true</c>。
    /// </remarks>
    internal void MarkDisabled()
    {
        Options = Options with { Disabled = true, DisabledExpression = null };
        Parent.ReplaceOptions(Options);
        Parent.Tree.Write();
    }

    /// <summary>按统一口径比较两份配置，返回发生变化的键。</summary>
    /// <param name="current">新配置。</param>
    /// <param name="legacy">旧配置。</param>
    /// <returns>变化的键，顺序按新配置的键序。</returns>
    /// <remarks>
    /// <b>只有 <c>config</c> 用严格比较。</b> 这个不对称是上游写的，理由是：
    /// 配置的"删掉一个值为 null 的字段"与别的字段性质不同（前者必须算变化，否则重载不会发生），
    /// 而 <c>name</c>/<c>disabled</c> 这类字段的 null 与 false 同义。
    /// </remarks>
    private static List<string> ChangedKeys(EntryOptions current, EntryOptions legacy)
    {
        var left = ToMap(current);
        var right = ToMap(legacy);

        var keys = new List<string>(left.Keys);
        foreach (var key in right.Keys)
        {
            if (!left.ContainsKey(key))
            {
                keys.Add(key);
            }
        }

        var changed = new List<string>();
        foreach (var key in keys)
        {
            var isConfig = string.Equals(key, "config", StringComparison.Ordinal);
            if (!CosmoValues.DeepEqual(
                    left.GetValueOrDefault(key),
                    right.GetValueOrDefault(key),
                    strict: isConfig))
            {
                changed.Add(key);
            }
        }

        return changed;
    }

    private static Dictionary<string, object?> ToMap(EntryOptions options)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in options.ToOrderedPairs())
        {
            map[key] = value;
        }

        return map;
    }

    /// <summary>重建本节点的上下文关系，并按需把新配置推给 fiber。</summary>
    /// <param name="diff">发生变化的键。</param>
    private void PatchContext(IReadOnlyList<string> diff)
    {
        Ctx.Waterfall(
            LoaderEvents.PatchContext,
            [this],
            () =>
            {
                // 上游这里是 Object.setPrototypeOf(this.ctx, this.parent.ctx)。
                // 它必须在 isLoading 之前完成：fiber 重建上下文时会读 entry.ctx 的作用域链。
                Ctx.Reparent(Parent.Ctx);

                if (Fiber is { Uid: not null } fiber
                    && (diff.Contains("config") || Options.IsGroup))
                {
                    fiber.Update(Options.Config, noSave: true);
                }

                return null;
            });
    }

    /// <summary>加载并启动插件（幂等：同一时刻只有一次加载）。</summary>
    /// <returns>完成。</returns>
    public async Task InitAsync()
    {
        try
        {
            InitTask ??= InitCoreAsync();
            await InitTask.ConfigureAwait(false);
        }
        finally
        {
            InitTask = null;
        }

        if (Fiber is { } fiber)
        {
            _ = NotifyWhenSettledAsync(fiber);
        }
    }

    private async Task InitCoreAsync()
    {
        Plugin plugin;
        try
        {
            plugin = await Tree.Plugins.ResolveAsync(Options.Name).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // 一个插件解析不到不该让整棵树停下：其余插件照常加载，这一行的错误留在日志里。
            Ctx.Logger.Error(error);
            return;
        }
        finally
        {
            InitTask = null;
        }

        PatchContext([]);
        Tree.ShowLog(this, "apply");
        Fiber = Ctx.Registry.Plugin(Ctx, plugin, Options.Config);
    }

    private async Task NotifyWhenSettledAsync(Fiber fiber)
    {
        try
        {
            await fiber.AwaitAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Ctx.Logger.Error(error);
        }

        // 树里还有没跑完的行就先不通知：此时报"loader 就绪"会让依赖者提前读到半个配置。
        if (Tree.GetTasks().Count > 0)
        {
            return;
        }

        Ctx.Reflect.Notify(Ctx, ["loader"]);
    }

    /// <summary>
    /// 本节点的上下文是否仍然直接挂在父组的上下文下（没有被 patch 过）。
    /// </summary>
    /// <returns>没被 patch 过则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>这是 volatile-only 更新的第三个条件，也是最容易被忽略的那个。</b>
    /// 上游写的是 <c>Object.getPrototypeOf(this.ctx) === this.parent.ctx</c>：
    /// 只要上下文被重建过（换了组、或 isolate 重建过作用域），原型就不再是父组的上下文，
    /// 此时"不重挂、只换值"的捷径不成立——因为上下文本身正要换，值换了也守不住。
    /// </remarks>
    private bool IsContextUnmodified() =>
        Parent is { } parent && ReferenceEquals(Ctx.Parent, parent.Ctx);

    private bool IsDisabledBy(EntryOptions options)
    {
        if (options.DisabledExpression is { } expression)
        {
            throw new NotSupportedException(
                $"entry \"{options.Id}\" uses a config expression for `disabled` "
                + $"(`{expression}`), which is not supported (C047)");
        }

        return options.Disabled is true;
    }

    private static object? ReadPath(object? root, IReadOnlyList<string> path)
    {
        var current = root;
        foreach (var key in path)
        {
            current = current switch
            {
                System.Collections.IDictionary map when map.Contains(key) => map[key],
                System.Collections.IList list when int.TryParse(key, out var index) && index >= 0 && index < list.Count => list[index],
                _ => null,
            };
        }

        return current;
    }
}
