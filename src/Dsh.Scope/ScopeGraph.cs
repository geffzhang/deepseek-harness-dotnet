namespace Dsh.Scope;

using System.Runtime.CompilerServices;
using Dsh.Cordis;

/// <summary>一个作用域键的父链写入权（上游 <c>ScopeParentBinding</c>）。</summary>
/// <remarks>
/// <b>只有原始绑定者拿得到它。</b> 上游的注释解释了这个设计的理由：作用域的祖先关系
/// 不该被任何人随时改掉，但确实有一个人需要改（把会话挂到另一个预设下面）。
/// 于是"能不能改"不是靠一个校验字段，而是靠**持有这个对象**。
/// </remarks>
public interface IScopeParentBinding
{
    /// <summary>把绑定过的键重新挂到另一个父作用域下，带上同样的环路检查。</summary>
    /// <param name="parent">新的外层作用域键。</param>
    /// <exception cref="InvalidOperationException">这次重挂会形成环。</exception>
    /// <remarks>
    /// <b>只在"旧父之下产出的一切都已被丢弃"时才是合法的</b>——换空会话重组的契约。
    /// 这条约束无法由本类型检查（它看不见某个会话日志里写了什么），所以由持有者保证。
    /// </remarks>
    void Rebind(object parent);
}

/// <summary>
/// 作用域键的父子关系、上下文标签与路由载体（上游 <c>dsh-scope</c> 的模块级状态）。
/// </summary>
/// <remarks>
/// <para>
/// <b>作用域键就是一个 <see cref="object"/>，按引用身份比较。</b> 上游写的是
/// <c>type ScopeKey = object</c> 并把它放进 <c>WeakMap</c>；本仓同样不引入专门的键类型——
/// 引入它只会让"用一个会话对象当键"（`SessionStore` 就是这么干的）多一层包装，
/// 而身份语义一点也不变。
/// </para>
/// <para>
/// <b>两条关系，方向刻意相反。</b> 注册视图沿链**向下**继承（子作用域看得见祖先的层，
/// 见 <see cref="ScopeLayers{L}"/>）；事件准入沿链**向上**扩展（标在祖先上的监听器
/// 收得到派发给后代键的事件，见 <see cref="Target"/>）。写反任何一个的症状都是
/// "某个观察者收不到它该收的事件"，而另一种方向不会报错、只是缺失。
/// </para>
/// <para>
/// <b>两处弱表而不是字典。</b> 上游用 <c>WeakMap</c>，本仓用
/// <see cref="ConditionalWeakTable{TKey,TValue}"/>：作用域键的生命周期由创建者掌握，
/// 这张表不该替它续命。会话作为键时尤其要紧——一个被正常销毁的会话不该因为
/// "它曾经是个作用域键"而永远留在内存里。
/// </para>
/// </remarks>
public static class ScopeGraph
{
    /// <summary>一个键的父链接；用盒子是为了让"已绑定但父为空"这种状态不存在。</summary>
    private sealed class Link
    {
        public Link(object parent) => Parent = parent;

        public object Parent { get; set; }
    }

    /// <summary>上下文上的作用域标签；<b>存在即已打标</b>，与"键是什么"分开。</summary>
    private sealed class TagBox(object key)
    {
        public object Key { get; } = key;
    }

    private static readonly ConditionalWeakTable<object, Link> Parents = new();
    private static readonly ConditionalWeakTable<Context, TagBox> Tags = new();

    /// <summary>把 <paramref name="parent"/> 绑成 <paramref name="key"/> 的外层作用域，只绑一次。</summary>
    /// <param name="key">子作用域键。</param>
    /// <param name="parent">它的外层作用域键。</param>
    /// <returns>唯一被允许重挂这个键的绑定。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 这个键已经有父（没有公开的重挂入口），或这次绑定会形成环。
    /// </exception>
    /// <remarks>
    /// <b>环路必须在这一步就拒。</b> 所有消费方（<see cref="ChainOf"/>、
    /// <see cref="Target"/> 的准入判定、层的链式合并）都靠"沿父链走到根"终止。
    /// 放进一个环，它们会全部变成死循环——而不是给出一个能看出问题的结果。
    /// </remarks>
    public static IScopeParentBinding Bind(object key, object parent)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(parent);

        if (Parents.TryGetValue(key, out _))
        {
            throw new InvalidOperationException(
                "dsh-scope: scope key is already bound to a parent; "
                + "re-linking requires the binding returned by the original bind");
        }

        LinkScopeParent(key, parent);
        return new Binding(key);
    }

    /// <summary>读一个键的外层作用域。</summary>
    /// <param name="key">要查看的作用域键。</param>
    /// <returns>它的父键；根作用域为 <see langword="null"/>。</returns>
    public static object? ParentOf(object key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return Parents.TryGetValue(key, out var link) ? link.Parent : null;
    }

    /// <summary>一个键到根祖先的链。</summary>
    /// <param name="key">起点；<see langword="null"/> 表示空链。</param>
    /// <returns>由近及远：<c>[key, parent, grandparent, …]</c>。</returns>
    public static IReadOnlyList<object> ChainOf(object? key)
    {
        var chain = new List<object>();
        for (var cursor = key; cursor is not null; cursor = ParentOf(cursor))
        {
            chain.Add(cursor);
        }

        return chain;
    }

    /// <summary>读一个上下文从祖先继承来的最近作用域标签。</summary>
    /// <param name="ctx">要查看的上下文。</param>
    /// <returns>它的作用域键；无作用域的上下文为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>要沿父链走，不能只看自己。</b> 上游的标签挂在对象属性上，靠原型链自然继承；
    /// 本仓的 <see cref="Context.Parent"/> 就是那条链，于是"继承"必须显式写出来。
    /// 少了这一步，<c>scope.ctx.Extend()</c> 出来的上下文会被判成无作用域——
    /// 而它下面注册的一切都会变成全局的。
    /// </remarks>
    public static object? Of(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        for (var cursor = ctx; cursor is not null; cursor = cursor.Parent)
        {
            if (Tags.TryGetValue(cursor, out var tag))
            {
                return tag.Key;
            }
        }

        return null;
    }

    /// <summary>给一个上下文打上作用域标签；同一个上下文重复打标是非法的。</summary>
    /// <param name="ctx">要打标的上下文。</param>
    /// <param name="key">作用域键。</param>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">这个上下文已经打过标。</exception>
    internal static void Tag(Context ctx, object key)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(key);

        if (!Tags.TryAdd(ctx, new TagBox(key)))
        {
            throw new InvalidOperationException("dsh-scope: context already carries a scope tag");
        }
    }

    /// <summary>环路检查 + 写入；绑定与每一次重挂共用。</summary>
    private static void LinkScopeParent(object key, object parent)
    {
        for (var cursor = parent; cursor is not null; cursor = ParentOf(cursor))
        {
            if (ReferenceEquals(cursor, key))
            {
                throw new InvalidOperationException("dsh-scope: scope parent link would form a cycle");
            }
        }

        if (Parents.TryGetValue(key, out var link))
        {
            link.Parent = parent;
        }
        else
        {
            Parents.Add(key, new Link(parent));
        }
    }

    /// <summary>唯一能移动某条父链的句柄。</summary>
    private sealed class Binding(object key) : IScopeParentBinding
    {
        public void Rebind(object parent)
        {
            ArgumentNullException.ThrowIfNull(parent);

            LinkScopeParent(key, parent);
        }
    }
}
