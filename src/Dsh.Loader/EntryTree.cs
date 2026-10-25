namespace Dsh.Loader;

using Dsh.Cordis;

/// <summary>
/// 一棵可持久化的配置节点树（上游 <c>EntryTree</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"配置"与"运行"之间那条界线本身。</b> 左边是 <see cref="Root"/> 下的声明列表，
/// 右边是 <see cref="Store"/> 里跑着的 fiber；<see cref="Write"/> 是左边往外走的口
/// （子类决定写成 YAML、JSON 还是什么都不写），<see cref="IPluginSource"/> 是右边往里走的口。
/// </para>
/// <para>
/// <b>持久化留给子类，是刻意的。</b> 上游用抽象类 + 抽象 <c>write()</c>，
/// 于是同一个 loader 既能跑"内存树"（测试、嵌入式），也能跑"文件树"（CLI）。
/// C# 照抄这个形状：本类不碰文件系统，也就不需要 <c>IEnvironment</c> 就能测。
/// </para>
/// </remarks>
public abstract class EntryTree
{
    /// <summary>嵌套 id 的分隔符。</summary>
    /// <remarks>
    /// 选 <c>:</c> 是为了与上游一致（配置文件里手写的复合 id 已经在用这个字符）。
    /// 它带来一个约束：<b>id 本身不能含冒号</b>。随机生成的 id 是十六进制，不会踩到。
    /// </remarks>
    public const char Separator = ':';

    /// <summary>创建一棵树。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="plugins">插件解析器。</param>
    protected EntryTree(Context ctx, IPluginSource plugins)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(plugins);

        Context = ctx.Extend();
        Plugins = plugins;
        Root = new EntryGroup(Context, this);

        // 隔离域必须在任何节点加载之前就位：它是通过 `loader/patch-context` 起作用的，
        // 而那个事件在第一个节点加载时就会发。晚一步装上，第一批节点就全是"未隔离"的。
        Isolation = new IsolationService(this);

        // 上游：`const entry = this.ctx.fiber.entry; if (entry) entry.subtree = this`
        // 即"这棵树是挂在哪个节点下的"。顶层树不属于任何节点，于是这里是 null。
        //
        // **必须沿父链找，不能只问一层。** 上游读的是 `ctx.fiber.entry`——一个沿上下文原型链继承到的字段；
        // 而本仓的 <see cref="Context"/> 不带继承，`Context` 又是宿主上下文的 <c>Extend()</c>，
        // 精确匹配永远查不到。写反了不会报错，只是嵌套树的 id 解析整条失效。
        if (EntryRegistry.Owning(Context) is { } owner)
        {
            owner.Subtree = this;
        }
    }

    /// <summary>隔离与拦截域。</summary>
    public IsolationService Isolation { get; }

    /// <summary>本树的上下文（所有节点的父级）。</summary>
    public Context Context { get; }

    /// <summary>插件解析器。</summary>
    public IPluginSource Plugins { get; }

    /// <summary>根组。</summary>
    public EntryGroup Root { get; }

    /// <summary>是否把加载/卸载写进日志。</summary>
    /// <remarks>
    /// 默认关闭。上游也是可选开启——因为"每次热重载打一行"在开发时有用，
    /// 在发布版里就是噪声，而配置树的重写频率并不低。
    /// </remarks>
    public bool EnableLogs { get; set; }

    /// <summary>本树直接持有的节点（<b>不含</b>嵌套子树的节点）。</summary>
    internal Dictionary<string, Entry> Store { get; } = new(StringComparer.Ordinal);

    /// <summary>id 生成器；可替换以便测试得到确定结果。</summary>
    internal Func<string> IdGenerator { get; set; } = DefaultIdGenerator;

    /// <summary>按 id 找本层直接持有的节点（不含嵌套子树）。</summary>
    /// <param name="id">本层 id。</param>
    /// <returns>节点；不存在时为 <see langword="null"/>。</returns>
    public Entry? Find(string id) => Store.GetValueOrDefault(id);

    /// <summary>遍历本树与所有嵌套子树里的节点。</summary>
    /// <returns>节点序列（先父后子）。</returns>
    public IEnumerable<Entry> Entries()
    {
        foreach (var entry in Store.Values.ToArray())
        {
            yield return entry;

            if (entry.Subtree is { } subtree)
            {
                foreach (var nested in subtree.Entries())
                {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>本树里所有还在进行中的加载 / 生命周期任务。</summary>
    /// <returns>任务列表。</returns>
    public IReadOnlyList<Task> GetTasks()
    {
        var tasks = new List<Task>();
        foreach (var entry in Entries())
        {
            if (entry.PendingTask is { } task)
            {
                tasks.Add(task);
            }
        }

        return tasks;
    }

    /// <summary>等到本树没有进行中的任务为止。</summary>
    /// <returns>稳定。</returns>
    /// <remarks>
    /// <b>循环是必要的，不是保险。</b> 等待期间某个 fiber 可能又起了子加载
    /// （依赖就绪后按需加载子插件），一轮等待结束不等于树静了。
    /// 每一轮都用 allSettled 的语义：一个插件加载失败不该让 <c>await</c> 抛出去——
    /// 那会把"等树稳定"变成"看谁先炸"。
    /// </remarks>
    public async Task AwaitAsync()
    {
        while (true)
        {
            var tasks = GetTasks();
            if (tasks.Count == 0)
            {
                return;
            }

            foreach (var task in tasks)
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 失败已经由 fiber 自己记进日志了（见 Fiber.ReloadAsync）。
                    // 这里再抛一次只是让 AwaitAsync 变成"随机把一个插件的错误算在调用方头上"。
                }
            }
        }
    }

    /// <summary>给一份声明补上 id（已有则原样返回）。</summary>
    /// <param name="options">声明。</param>
    /// <returns>带 id 的声明。</returns>
    public EntryOptions EnsureId(EntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.IsNullOrEmpty(options.Id))
        {
            return options;
        }

        string id;
        do
        {
            id = IdGenerator();
        }
        while (Store.ContainsKey(id));

        return options with { Id = id };
    }

    /// <summary>按复合 id 找节点。</summary>
    /// <param name="id">形如 <c>parent:child</c> 的 id。</param>
    /// <returns>节点。</returns>
    /// <exception cref="InvalidOperationException">找不到。</exception>
    public Entry Resolve(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        var parts = id.Split(Separator);
        var tree = this;

        for (var index = 0; index < parts.Length - 1; index++)
        {
            tree = tree.Store.GetValueOrDefault(parts[index])?.Subtree
                ?? throw new InvalidOperationException($"cannot resolve entry {id}");
        }

        return tree.Store.GetValueOrDefault(parts[^1])
            ?? throw new InvalidOperationException($"cannot resolve entry {id}");
    }

    /// <summary>按 id 找组（空表示根组）。</summary>
    /// <param name="id">复合 id；<see langword="null"/> 或空表示根组。</param>
    /// <returns>组。</returns>
    /// <exception cref="InvalidOperationException">该节点不是组。</exception>
    public EntryGroup ResolveGroup(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return Root;
        }

        var entry = Resolve(id);
        return entry.Subgroup ?? throw new InvalidOperationException($"entry {id} is not a group");
    }

    /// <summary>往某个组里追加一条声明并加载。</summary>
    /// <param name="options">声明。</param>
    /// <param name="parent">目标组 id；为空表示根组。</param>
    /// <param name="position">插入位置；超出范围追加到末尾。</param>
    /// <returns>节点的完整 id。</returns>
    public async Task<string> CreateAsync(
        EntryOptions options,
        string? parent = null,
        int position = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(options);

        var group = ResolveGroup(parent);

        // 先补 id 再进 Data：C# 的声明是不可变 record，事后补 id 补不回 Data 里那个对象，
        // 于是下一次对齐会把这一行当成"新节点"重建一遍。
        var normalized = EnsureId(options);
        group.Data.Insert(Math.Min(position, group.Data.Count), normalized);
        Write();

        return await group.CreateAsync(normalized).ConfigureAwait(false);
    }

    /// <summary>移除一个节点。</summary>
    /// <param name="id">复合 id。</param>
    public void Remove(string id)
    {
        var entry = Resolve(id);
        entry.Parent.Remove(entry.Options.Id!);
        Write();
    }

    /// <summary>修改一个节点（不换组）。</summary>
    /// <param name="id">复合 id。</param>
    /// <param name="patch">修改。</param>
    /// <returns>完成。</returns>
    public Task UpdateAsync(string id, EntryOptionsPatch patch)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        var entry = Resolve(id);
        Write();
        return entry.UpdateAsync(patch, create: false, force: true);
    }

    /// <summary>修改一个节点并可换组。</summary>
    /// <param name="id">复合 id。</param>
    /// <param name="patch">修改。</param>
    /// <param name="parent">目标组 id；<see langword="null"/> 表示根组。</param>
    /// <param name="position">插入位置；超出范围追加到末尾。</param>
    /// <returns>完成。</returns>
    public async Task UpdateAsync(string id, EntryOptionsPatch patch, string? parent, int? position = null)
    {
        var entry = Resolve(id);
        var source = entry.Parent;
        var target = ResolveGroup(parent);

        source.Unlink(entry.Options);
        target.Data.Insert(
            position is { } at ? Math.Min(at, target.Data.Count) : target.Data.Count,
            entry.Options);

        target.Tree.Write();
        entry.Parent = target;

        source.Tree.Write();

        await entry.UpdateAsync(patch, create: false, force: true).ConfigureAwait(false);
    }

    /// <summary>写一行加载/卸载日志（<see cref="EnableLogs"/> 关闭时什么都不做）。</summary>
    /// <param name="entry">节点。</param>
    /// <param name="type">动作名（<c>apply</c> / <c>reload</c> / <c>unload</c>）。</param>
    public void ShowLog(Entry entry, string type)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // 组不是"运行中的东西"，给它打 apply/unload 只会让人以为组会被加载。
        if (entry.Options.IsGroup || !EnableLogs)
        {
            return;
        }

        Context.Logger.Log(LogLevel.Information, $"{type} plugin {entry.Options.Name}");
    }

    /// <summary>把当前声明写回持久层。</summary>
    /// <remarks>内存树实现为空操作即可（上游 <c>Loader.write()</c> 就是空的）。</remarks>
    public abstract void Write();

    /// <summary>
    /// 承载本树的那个节点所属父树的日志开关（上游 <c>ctx.fiber.entry?.parent.tree.enableLogs</c>）。
    /// </summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <returns>父树的开关；本树不是挂在某个节点下时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>取的是"父树"而不是"本树"</b>：本树的 <see cref="EnableLogs"/> 还没有定值，
    /// 而嵌套的树（文件树挂在某个组下面）要继承的是外层那棵树的设置。
    /// 这也是 <see cref="EntryRegistry"/> 保持 internal 的同时，唯一需要给子类开的口子——
    /// 把整个注册表公开出去会让"节点归属"变成任何人可改的状态。
    /// </remarks>
    protected static bool? OwnerEnableLogs(Context ctx) =>
        EntryRegistry.Owning(ctx)?.Parent.Tree.EnableLogs;

    private static string DefaultIdGenerator() => Guid.NewGuid().ToString("N")[..8];
}
