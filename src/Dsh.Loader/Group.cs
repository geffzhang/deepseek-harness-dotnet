namespace Dsh.Loader;

using Dsh.Cordis;

/// <summary>
/// 把一组配置行变成一个可以被配置树承载的插件（上游 <c>config/group.ts</c> 的 <c>class Group</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"组"这件事的运行时形态。</b> 配置里的 <c>{ group: true, name: "cordis:group", config: [...] }</c>
/// 这一行被加载成一个插件，插件体就是这个类：它建一个 <see cref="EntryGroup"/>，
/// 把 <c>config</c> 里那些行当作自己的子节点挂上去。
/// </para>
/// <para>
/// <b>两个入口不能少。</b> 第一次加载时子节点来自构造参数（<see cref="Mount"/>）；
/// 之后配置行被改写时，新的一批行不再经过构造函数，而是作为 <c>internal/update</c> 到达
/// （见 <see cref="Watch"/>）——少了后者，改一个组的配置只会重启组自己，里面那些行一个都不会更新。
/// </para>
/// <para>
/// <b>名字写死成 <c>cordis:group</c> 是上游的约定。</b> 它不是"随便一个模块名"：
/// <see cref="IPluginSource"/> 的文档里已经写明，这条就是内置插件表里的一条。
/// </para>
/// </remarks>
public sealed class Group : EntryGroup
{
    /// <summary>配置里用的插件名。</summary>
    public const string PluginName = "cordis:group";

    private readonly IReadOnlyList<EntryOptions> _config;

    private Group(Context ctx, IReadOnlyList<EntryOptions> config)
        : base(ctx, OwnerTreeOf(ctx))
    {
        _config = config;
        Watch(ctx);
    }

    /// <summary>一个可以直接注册进插件表（<c>PluginTable.Register("cordis:group", ...)</c>）的声明。</summary>
    /// <returns>插件声明。</returns>
    public static Plugin Define() => new(Create, PluginName) { Carrier = TreeCarrier.Group };

    /// <summary>把 <c>config</c> 规范成一批配置行。</summary>
    /// <param name="config">配置值。</param>
    /// <returns>配置行。</returns>
    /// <exception cref="ArgumentException">配置不是一批配置行。</exception>
    /// <remarks>
    /// <b>只接受已经成形的 <see cref="EntryOptions"/>。</b> 配置文件里的 YAML 到 <see cref="EntryOptions"/>
    /// 的映射属于配置前端（B4），不在这里做——在这里猜键名，等于把"配置文件的形状"
    /// 偷偷定义进运行时，而写回时用的是另一套（<see cref="EntryOptions.ToOrderedPairs"/>），两边迟早对不上。
    /// </remarks>
    public static IReadOnlyList<EntryOptions> ParseConfig(object? config) => config switch
    {
        null => [],
        IReadOnlyList<EntryOptions> rows => rows,
        IEnumerable<EntryOptions> rows => [.. rows],
        _ => throw new ArgumentException(
            $"{PluginName} expects a sequence of EntryOptions, got {config.GetType().Name}",
            nameof(config)),
    };

    private static Effect Create(Context ctx, object? config)
    {
        var group = new Group(ctx, ParseConfig(config));
        return new Effect.DeferredMany(group.Mount());
    }

    /// <summary>本组所处的上下文属于哪棵树（上游 <c>ctx.fiber.entry!.parent.tree</c>）。</summary>
    /// <param name="ctx">插件上下文。</param>
    /// <returns>配置树。</returns>
    /// <exception cref="InvalidOperationException">这个上下文不属于任何配置行。</exception>
    /// <remarks>
    /// <b>取的是"承载这一行的那棵树"，不是"这棵树"。</b> 两者在顶层相同，在嵌套树里不同——
    /// 用错了会把子节点注册到外层的 <see cref="EntryTree.Store"/> 里，于是同一个 id 在两棵树里各有一份。
    /// </remarks>
    private static EntryTree OwnerTreeOf(Context ctx) =>
        EntryRegistry.Owning(ctx)?.Parent.Tree
        ?? throw new InvalidOperationException(
            $"{PluginName} must be loaded as a configured entry; the context has no owning entry");

    /// <summary>接住"这一行的配置变了"。</summary>
    /// <param name="ctx">插件上下文。</param>
    /// <remarks>
    /// <para>
    /// 非全局注册，于是这条钩子只在这个 fiber 更新时跑（见 <see cref="EventService"/> 的注释）。
    /// </para>
    /// <para>
    /// <b>刻意不调 <c>next</c>。</b> 上游也是这样：组是个容器，它的"配置"就是一批别人的配置行，
    /// 让后面的全局钩子（loader 的写回、日志）再处理一次会把子行的配置当成组自己的配置写到磁盘上。
    /// 这也是把 <c>next</c> 留在外面的唯一理由——不是为了省一次调用。
    /// </para>
    /// </remarks>
    private void Watch(Context ctx) =>
        ctx.On(
            LoaderEvents.InternalUpdate,
            args =>
            {
                // 上游同样不等这次对齐完成（钩子是同步的，`this.update(config)` 只是被发起）。
                // 逐行的失败已经由 AlignedCreateAsync 收进日志，所以这里不需要观察异常。
                _ = UpdateAsync(ParseConfig(args[0]));
                return null;
            });

    /// <summary>先登记清理、再建子节点（上游 <c>async* [Service.init]</c>）。</summary>
    /// <returns>清理条目的异步序列。</returns>
    /// <remarks>
    /// <para>
    /// <b>顺序是契约：清理先交出去，活后干。</b> 若反过来，加载到一半被卸载就会留下半组建好的子节点——
    /// 它们已经登记进 <see cref="EntryTree.Store"/>、也各自建了 fiber，却没有任何人负责清掉。
    /// 返回 <see cref="Effect.DeferredMany"/> 的异步序列正好表达这件事：
    /// 每 <c>yield</c> 一个清理条目，fiber 就立刻收下它，然后才继续往下跑。
    /// </para>
    /// <para>
    /// 这条路径也让"树等组"成立：fiber 的生命周期任务覆盖整段对齐，于是
    /// <see cref="EntryTree.AwaitAsync"/> 会等到子节点都建好，<c>loader</c> 的
    /// <c>await</c> 判据也才说得出准确的答案。
    /// </para>
    /// </remarks>
    private async IAsyncEnumerable<DisposableFn> Mount()
    {
        yield return () =>
        {
            Stop();
            return ValueTask.CompletedTask;
        };

        await UpdateAsync(_config).ConfigureAwait(false);
    }
}
