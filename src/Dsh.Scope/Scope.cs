namespace Dsh.Scope;

using Dsh.Cordis;

/// <summary>一个已铸出的注册作用域，附两档销毁边界（上游 <c>Scope</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两档销毁不是重复。</b> <see cref="RawDispose"/> 是底层 fiber 的清理函数本体，
/// 用来把一个作用域塞进**有序的复合 effect**（"先关内层、再关外层"这类顺序只有
/// 持有者知道）；<see cref="DisposeAsync"/> 是"等它真的静下来"，绕开 fiber 的
/// inertia 链。
/// </para>
/// <para>
/// <b>静默等待是必须的。</b> 上游那句 <c>while (fiber.inertia !== undefined) await fiber.inertia</c>
/// 处理的是一个具体场景：清理本身触发了又一次生命周期迁移，于是第一次
/// <c>dispose()</c> 完成时还有一层没跑完。只等一次会得到一个"看起来关了、其实还在收尾"
/// 的作用域，而它的注册在下一帧又冒出来一次。
/// </para>
/// </remarks>
public sealed class Scope
{
    /// <summary>铸作用域用的共享空插件。</summary>
    /// <remarks>
    /// <b>必须是同一个实例。</b> 上游是一个模块级函数，于是所有作用域共享一份插件运行时；
    /// 每次新建一个插件对象会让 registry 里堆出 N 份"同一个空插件"的记录。
    /// </remarks>
    private static readonly Plugin ScopePlugin =
        new(static (_, _) => Effect.None.Instance, "dsh.scope");

    private readonly Fiber _fiber;
    private Task? _disposing;

    private Scope(Context ctx, Fiber fiber, object key)
    {
        Ctx = ctx;
        _fiber = fiber;
        Key = key;
    }

    /// <summary>作用域自有的注册都经由这个上下文。</summary>
    public Context Ctx { get; }

    /// <summary>这个作用域的作用域键。</summary>
    public object Key { get; }

    /// <summary>底层 fiber 的清理函数本体，用于有序复合销毁。</summary>
    public DisposableFn RawDispose => () => new ValueTask(_fiber.DisposeAsync());

    /// <summary>销毁这个作用域自有的全部注册；并发的调用等同一个完成。</summary>
    /// <returns>清理完成。</returns>
    public Task DisposeAsync() => _disposing ??= QuiesceAsync(_fiber);

    /// <summary>在 <paramref name="ctx"/> 之下铸一个作用域。</summary>
    /// <param name="ctx">提供上下文；作用域继承它的依赖 API。</param>
    /// <param name="key">用于监听器路由的不透明身份。</param>
    /// <param name="parent">外层作用域键；给了就先绑定。</param>
    /// <returns>带两档销毁边界的作用域上下文。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException"><paramref name="parent"/> 造成环或已绑定。</exception>
    /// <remarks>
    /// <b>同步可用，不必等 fiber 激活。</b> 上游 spec 有一条专门钉住它：在
    /// <c>ctx.plugin(...)</c> 的回调里铸出作用域、立刻在它上面注册 effect，
    /// 那个 effect 必须在回调返回前就完成注册（而不是等 fiber 起来）。
    /// 本仓的 <see cref="Context.Plugin"/> 同样同步返回 fiber，于是这条自然成立——
    /// 但它值得一条测试，因为"改成延迟加载"这种重构会让它悄悄失效。
    /// </remarks>
    public static Scope Mint(Context ctx, object key, object? parent = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(key);

        if (parent is not null)
        {
            ScopeGraph.Bind(key, parent);
        }

        var fiber = ctx.Plugin(ScopePlugin);
        var scoped = fiber.Ctx.Extend();
        ScopeGraph.Tag(scoped, key);
        return new Scope(scoped, fiber, key);
    }

    /// <summary>沿 fiber 走完异步拆卸，即使它的清理函数已经被别处认领。</summary>
    private static async Task QuiesceAsync(Fiber fiber)
    {
        await fiber.DisposeAsync().ConfigureAwait(false);

        // **等 PendingMigration，不等 Inertia**：裸指针可能指着一个早已跑完的迁移（`C320`），
        // 那样 `await inertia` 每轮立即返回 ⇒ 这里同步空转（Fiber 里那两个等待循环是同一族）。
        while (fiber.PendingMigration is { } inertia)
        {
            await inertia.ConfigureAwait(false);
        }
    }
}
