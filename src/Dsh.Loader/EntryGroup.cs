namespace Dsh.Loader;

using Dsh.Cordis;

/// <summary>
/// 一组并列的配置节点（上游 <c>EntryGroup</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b><see cref="Data"/> 是"配置里写着的"，<see cref="Entry"/> 是"跑起来的"，两者按 id 对齐。</b>
/// 组的更新是<b>双向 diff</b>：新配置里有、旧配置里没有的 → 创建；旧的有、新的没有的 → 移除；
/// 两边都有的 → 交给 <see cref="Entry.UpdateAsync"/> 自己判断要不要重启。
/// 逐项重建会得到一个每次都全量重启的加载器，那不是热重载。
/// </para>
/// <para>
/// <b>为什么 <c>Data</c> 要留在组上。</b> 它是持久化的唯一依据：写回配置文件时读的就是它。
/// 若只留 <see cref="Entry"/> 不留下这份原始声明，写回就会把"用户写的形状"变成
/// "运行时的形状"——比如用户写的 <c>disabled: !!js ...</c> 会变成 <c>disabled: true</c>。
/// </para>
/// </remarks>
public class EntryGroup
{
    /// <summary>创建一组节点。</summary>
    /// <param name="ctx">本组所处的上下文。</param>
    /// <param name="tree">所属的配置树。</param>
    public EntryGroup(Context ctx, EntryTree tree)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(tree);

        Ctx = ctx;
        Tree = tree;

        // 上游：`const entry = ctx.fiber.entry; if (entry) entry.subgroup = this`
        // 即"这个组是挂在哪个节点下的"。根组不属于任何节点，于是这里是 null。
        //
        // 传进来的常常是节点的**子级**上下文（插件自己的 ctx），所以必须沿父链找。
        if (EntryRegistry.Owning(ctx) is { } owner)
        {
            owner.Subgroup = this;
        }
    }

    /// <summary>本组所处的上下文。</summary>
    public Context Ctx { get; }

    /// <summary>所属的配置树。</summary>
    public EntryTree Tree { get; }

    /// <summary>本组的节点声明，顺序即写回顺序。</summary>
    public List<EntryOptions> Data { get; private set; } = [];

    /// <summary>按 id 找本组直接持有的节点（不含嵌套子树）。</summary>
    /// <param name="id">本层 id。</param>
    /// <returns>节点；不存在时为 <see langword="null"/>。</returns>
    public Entry? Find(string id) =>
        Tree.Store.GetValueOrDefault(id) is { } entry && ReferenceEquals(entry.Parent, this) ? entry : null;

    /// <summary>创建（或接管）一个节点并立即加载。</summary>
    /// <param name="options">节点配置；缺 id 时自动分配。</param>
    /// <returns>节点的完整 id。</returns>
    /// <remarks>
    /// <b>已有同 id 的节点会复用，不会新建。</b> 这条不是优化：节点可能在组之间移动
    /// （<see cref="EntryTree.UpdateAsync"/> 支持换组），复用同一个 <see cref="Entry"/>
    /// 才能保住它的上下文与已建好的子组；换一个新的等于把它下面一整棵子树重建。
    /// </remarks>
    public async Task<string> CreateAsync(EntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var normalized = Tree.EnsureId(options);
        var id = normalized.Id!;

        if (!Tree.Store.TryGetValue(id, out var entry))
        {
            entry = new Entry(Tree);
            Tree.Store[id] = entry;
        }

        // 节点可能是从别的组移过来的，父引用必须跟着改。
        entry.Parent = this;

        // create: true → 整体替换，force: true → 即使改不出差异也重建上下文。
        await entry.UpdateAsync(EntryOptionsPatch.From(normalized), create: true, force: true)
            .ConfigureAwait(false);

        return entry.Id;
    }

    /// <summary>从本组的声明里摘掉一条（不动运行时）。</summary>
    /// <param name="options">要摘掉的声明。</param>
    public void Unlink(EntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var index = Data.FindIndex(candidate =>
            string.Equals(candidate.Id, options.Id, StringComparison.Ordinal)
            && ReferenceEquals(candidate, options));

        if (index < 0)
        {
            index = Data.FindIndex(candidate =>
                string.Equals(candidate.Id, options.Id, StringComparison.Ordinal));
        }

        if (index >= 0)
        {
            Data.RemoveAt(index);
        }
    }

    /// <summary>移除一个节点：卸载 fiber、摘掉声明、从树里删掉。</summary>
    /// <param name="id">本层 id。</param>
    /// <param name="isDispose">是否是"整组正在卸载"（此时不改声明，因为整份声明都要没了）。</param>
    public void Remove(string id, bool isDispose = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);

        if (!Tree.Store.TryGetValue(id, out var entry))
        {
            return;
        }

        // 不等待：本方法可能在某个 fiber 自己的清理流程里被调用，同步等待就是死锁。
        if (entry.Fiber is { } fiber)
        {
            _ = fiber.DisposeAsync();
        }

        if (!isDispose)
        {
            Unlink(entry.Options);
        }

        Tree.Store.Remove(id);

        Ctx.Emit(LoaderEvents.PartialDispose, entry, entry.Options, false);
    }

    /// <summary>按一份新的声明列表双向对齐本组。</summary>
    /// <param name="config">新的声明列表。</param>
    /// <returns>全部对齐完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>并集是键，不是列表。</b> 只在旧表里的 id 要移除，只在表里的 id 要创建，
    /// 都在的交给自己判断——三者并发推进（上游 <c>Promise.all</c>）。
    /// 串行会让"一个慢插件"卡住整组的更新。
    /// </para>
    /// <para>
    /// <b>匿名声明要在这里就补上 id。</b> 上游的 <c>options</c> 是可变对象，
    /// <c>create</c> 时 <c>ensureId</c> 会把 id 直接写进去，于是下一次 update 能认出"这是同一个节点"。
    /// C# 的 record 不可变，若不在替换 <see cref="Data"/> 之前补齐，
    /// 同一个匿名节点每次 update 都会被当成新的——表现是每次保存配置都重启所有匿名插件。
    /// </para>
    /// </remarks>
    public async Task UpdateAsync(IReadOnlyList<EntryOptions> config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var normalized = new List<EntryOptions>(config.Count);
        foreach (var options in config)
        {
            normalized.Add(Tree.EnsureId(options));
        }

        var previous = Data;
        Data = normalized;

        var next = new Dictionary<string, EntryOptions>(StringComparer.Ordinal);
        foreach (var options in normalized)
        {
            next[options.Id!] = options;
        }

        var ids = new List<string>(next.Keys);
        foreach (var options in previous)
        {
            if (options.Id is { } id && !next.ContainsKey(id))
            {
                ids.Add(id);
            }
        }

        var work = new List<Task>(ids.Count);
        foreach (var id in ids)
        {
            if (next.TryGetValue(id, out var options))
            {
                work.Add(AlignedCreateAsync(options));
            }
            else
            {
                Remove(id);
            }
        }

        await Task.WhenAll(work).ConfigureAwait(false);
    }

    /// <summary>用一份新的声明替换掉声明列表里同一个 id 的那条（不改顺序）。</summary>
    /// <param name="options">新声明。</param>
    /// <remarks>
    /// <b>这是不可变 record 与上游可变对象之间的那道缝。</b> 上游 <c>options</c> 是一个对象，
    /// <c>entry.update()</c> 就地改它的字段，于是 <c>data</c> 里那个引用自动看到新值。
    /// C# 的 record 每次修改都产出新实例，若不回写，<see cref="Data"/> 会一直停在旧值——
    /// 表现是"用户在配置里改了、运行时也生效了，但写回文件时写的是旧值"。
    /// </remarks>
    internal void ReplaceOptions(EntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var index = Data.FindIndex(candidate =>
            string.Equals(candidate.Id, options.Id, StringComparison.Ordinal));

        if (index >= 0)
        {
            Data[index] = options;
        }
    }

    /// <summary>卸载本组下所有节点（仍打包在声明里的那些）。</summary>
    public void Stop()
    {
        foreach (var options in Data.ToArray())
        {
            if (options.Id is { } id)
            {
                Remove(id, isDispose: true);
            }
        }
    }

    private async Task AlignedCreateAsync(EntryOptions options)
    {
        try
        {
            await CreateAsync(options).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // 一行配置坏掉不该让同组的其余行不更新。
            Ctx.Logger.Error(error);
        }
    }
}
