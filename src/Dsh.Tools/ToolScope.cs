namespace Dsh.Tools;

using Dsh.Cordis;

/// <summary>注册表在某个调用方上下文上的视图（上游 <c>ctx.tools</c> 的替身）。</summary>
/// <remarks>
/// <para>
/// <b>只转发四个写入口。</b> 读入口（<see cref="ToolRuntime.Get"/> / <see cref="ToolRuntime.Schemas"/> /
/// <see cref="ToolRuntime.ExecutionMode"/> / <see cref="ToolRuntime.ResolveExecution"/>）收的是
/// <b>观察作用域的键</b>（上游的 <c>scope?: ScopeKey</c>，即那个代理对象），不是上下文——
/// 那是另一根轴，绑在这里只会让"读谁的表"和"写谁的层"混成同一件事。
/// </para>
/// <para>
/// <b>它是转发不是第二道闸门。</b> 四个方法各自只有一句，校验全在被转发的那一侧；
/// 判据走的是 <see cref="ToolRuntime.At"/> 造出来的这个视图，于是转发本身也被判到。
/// </para>
/// </remarks>
/// <param name="Runtime">被绑定的注册表。</param>
/// <param name="Caller">调用方的上下文。</param>
public readonly record struct ToolScope(ToolRuntime Runtime, Context Caller)
{
    /// <summary>注册一个工具；落进 <see cref="Caller"/> 所在的那一层。</summary>
    /// <param name="definition">工具声明。</param>
    /// <returns>撤销这一次注册的精确句柄。</returns>
    public Action Register(ToolDefinition definition) => Runtime.Register(definition, Caller);

    /// <summary>为 <see cref="Caller"/> 所在的代理作用域限制全局工具。</summary>
    /// <param name="filter">全局工具掩码。</param>
    /// <returns>撤销这一次限制的精确句柄。</returns>
    public Action Restrict(ToolRestriction filter) => Runtime.Restrict(filter, Caller);

    /// <summary>注册一个单调守卫。</summary>
    /// <param name="guard">同步检查；返回字符串即拒绝这次执行。</param>
    /// <returns>撤销这一次注册的精确句柄。</returns>
    public Action Guard(ToolGuard guard) => Runtime.Guard(guard, Caller);

    /// <summary>把 <see cref="Caller"/> 的作用域声明成某种呈现形式。</summary>
    /// <param name="mode">该作用域里的模型看到的形式。</param>
    /// <returns>恢复部署默认的精确句柄。</returns>
    public Action PresentAs(ToolPresentationMode mode) => Runtime.PresentAs(mode, Caller);
}
