namespace Dsh.Loader;

/// <summary>
/// loader 与外界之间的事件契约（上游 <c>declare module '@deepseek-ai/cordis'</c> 那段增强）。
/// </summary>
/// <remarks>
/// <para>
/// <b>名字集中在这里是有原因的。</b> 上游把这些事件名写在类型声明里，靠 TS 的模块增强让
/// <c>ctx.on('loader/xxx')</c> 编译期就能检查参数；C# 的事件系统是"名字 + object?[]"（<c>C035</c>），
/// 编译期什么都不检查。把名字收成一个常量类，至少让拼错在编译期就挂，
/// 而参数形状只能写在注释里——这是这种松散事件模型的真实代价，不掩饰。
/// </para>
/// </remarks>
public static class LoaderEvents
{
    /// <summary>树被整体写回过一次（无参数）。</summary>
    public const string ConfigUpdate = "loader/config-update";

    /// <summary>一个节点刚被创建，还没有加载插件。</summary>
    /// <remarks>参数：<c>[Entry]</c>。<b>此时 Options 还是空的</b>，不要在里面读配置。</remarks>
    public const string EntryInit = "loader/entry-init";

    /// <summary>一个节点被部分拆掉（不是整棵树卸载）。</summary>
    /// <remarks>
    /// 参数：<c>[Entry entry, EntryOptions legacy, bool active]</c>。
    /// <c>legacy</c> 是变更<b>之前</b>的配置——用它是为了回答"刚才还声明着什么"，
    /// 而 <c>entry.Options</c> 已经是新的了。
    /// <c>active</c> 为 <see langword="false"/> 表示这个节点是被彻底移除（而非重载）。
    /// </remarks>
    public const string PartialDispose = "loader/partial-dispose";

    /// <summary>volatile 字段的新值已经提交进运行中的引用。</summary>
    /// <remarks>
    /// 参数：<c>[IReadOnlyList&lt;IReadOnlyList&lt;string&gt;&gt; paths]</c>。
    /// <b>只分发给所属 fiber</b>（上游用一个带 filter 的上下文做到这一点）。
    /// 所有值在分发之前就已经提交完了——监听器抛异常不会回滚任何东西，
    /// 所以这个事件只能用来"刷新派生状态"，不能用来"决定要不要接受这次变更"。
    /// </remarks>
    public const string VolatileUpdate = "loader/volatile-update";

    /// <summary>应用配置之前刷新节点的上下文（环绕分发）。</summary>
    /// <remarks>
    /// 参数：<c>[Entry entry]</c>，外加 <c>next</c>。<b>这是本仓唯一一处由 loader
    /// 主动发起环绕分发的地方</b>：不调 <c>next()</c> 就能否决掉上下文重建与 fiber 重启。
    /// 上游的 isolate 插件正是挂在这里做隔离域重建的。
    /// </remarks>
    public const string PatchContext = "loader/patch-context";

    /// <summary>一个 fiber 被创建或销毁（cordis 的 <c>internal/plugin</c>）。</summary>
    /// <remarks>
    /// 参数：<c>[Fiber fiber]</c>。<b>创建与销毁都发这一个事件</b>，靠
    /// <see cref="Cordis.Fiber.Uid"/> 是否为 <see langword="null"/> 区分——销毁时它已经被清空。
    /// 之所以不复用 cordis 的常量：那个常量是 <c>internal</c> 的，而这里是本仓对外的契约面。
    /// </remarks>
    public const string InternalPlugin = "internal/plugin";

    /// <summary>某个 fiber 的配置要更新（cordis 的 <c>internal/update</c>，环绕分发）。</summary>
    /// <remarks>
    /// 参数：<c>[object? config, bool noSave]</c>，外加 <c>next</c>。
    /// <b>非全局注册时它只对"那个 fiber"生效</b>（<c>Group</c> 就是这样接住自己的配置变更的）。
    /// </remarks>
    public const string InternalUpdate = "internal/update";
}
