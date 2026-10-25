namespace Dsh.Scope;

using System.Runtime.CompilerServices;
using Dsh.Cordis;

/// <summary>一个能自己拒收监听器上下文的"接收者"（上游接收者上的 <c>Context.filter</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游把它写成接收者对象上的一个符号键方法。</b> <c>ctx.emit(carrier, …)</c> 时，
/// cordis 会读 <c>carrier[Context.filter]</c>；只要它存在且返回假，这个接收者的事件
/// 一个监听器都收不到。任意对象都能被挂上符号键方法，所以上游可以让
/// 路由载体（<see cref="ScopedCarrier"/>）与业务对象（一个服务、一个会话）
/// 都当接收者。
/// </para>
/// <para>
/// <b>本仓没有属性增强，于是把它提成一个一成员接口。</b> 语义一字不差：
/// 分发前先问接收者"你这个监听器上下文放不放行"。差别只在"身份"这件事上——
/// 上游 spec 断言过滤器被以接收者自身为 <c>this</c> 调用，本仓没有 <c>this</c>，
/// 身份由"在接收者实例上实现这个接口"天然保证。
/// </para>
/// </remarks>
public interface IEventReceiverFilter
{
    /// <summary>这个接收者是否接受某个监听器上下文。</summary>
    /// <param name="listenerContext">正在被考虑的那个监听器所在的上下文。</param>
    /// <returns>是否投递。</returns>
    bool Admits(Context listenerContext);
}

/// <summary>
/// 一个只用于路由的接收者载体（上游 <c>Scoped&lt;T&gt;</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它不暴露被路由对象的任何属性。</b> 上游 spec 用 <c>'value' in carrier === false</c>
/// 钉住这一点：载体不是代理，它只是一个"路由身份 + 准入判定"。真实对象走事件参数传递。
/// </para>
/// <para>
/// <b>准入规则有两条，顺序是契约。</b> 先问基过滤器（接收者自己可能还在别的路由里），
/// 再问作用域：未打标的监听器**全局**收得到；打了标的只在"它就是派发键或派发键的祖先"时
/// 收得到。事件沿链**向上**流，绝不向下——这条方向写反会让一个预设作用域收到它
/// 完全不认识的下级 agent 的事件。
/// </para>
/// </remarks>
public sealed class ScopedCarrier : IEventReceiverFilter
{
    private static readonly ConditionalWeakTable<object, Box> Registry = new();

    private readonly IEventReceiverFilter? _base;

    internal ScopedCarrier(object? key, IEventReceiverFilter? baseFilter)
    {
        Key = key;
        _base = baseFilter;
        Registry.Add(this, new Box(key));
    }

    /// <summary>这个载体的路由键；<see langword="null"/> 表示"无作用域"。参见 <see cref="HasKey"/>。</summary>
    public object? Key { get; }

    /// <summary>这个载体有没有键。</summary>
    /// <remarks>
    /// <b>用 <c>HasKey</c> 而不是 <c>Key is not null</c>，不是洁癖。</b>
    /// 上游靠"弱表里有没有这一项"区分"无键载体"与"根本不是载体"；
    /// 本仓的 <see cref="Key"/> 用 <see langword="null"/> 表示无键，两态仍然分得开
    /// （非载体的 <see cref="CarrierKeyOf"/> 也返回 <see langword="null"/>），
    /// 但**载体身份**这件事要由 <see cref="IsCarrier"/> 回答。这里的属性只是把
    /// "我有键吗"写成一个不说谎的名字。
    /// </remarks>
    public bool HasKey => Key is not null;

    /// <inheritdoc />
    public bool Admits(Context listenerContext)
    {
        ArgumentNullException.ThrowIfNull(listenerContext);

        if (_base is not null && !_base.Admits(listenerContext))
        {
            return false;
        }

        var tag = ScopeGraph.Of(listenerContext);
        if (tag is null)
        {
            return true;
        }

        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))
        {
            if (ReferenceEquals(cursor, tag))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>造一个路由载体。</summary>
    /// <param name="subject">被路由的对象；它自己的过滤器（若有）会被保留。</param>
    /// <param name="key">路由作用域身份；<see langword="null"/> 表示无作用域。</param>
    /// <returns>载体。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="subject"/> 为 <see langword="null"/>。</exception>
    public static ScopedCarrier Target(object subject, object? key)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return new ScopedCarrier(key, subject as IEventReceiverFilter);
    }

    /// <summary>一个值是不是 <see cref="Target"/> 造出来的载体。</summary>
    /// <param name="value">要检查的分发接收者。</param>
    /// <returns>是不是载体。</returns>
    public static bool IsCarrier(object? value) =>
        value is not null && Registry.TryGetValue(value, out _);

    /// <summary>读一个载体的路由键。</summary>
    /// <param name="value">要检查的分发接收者。</param>
    /// <returns>载体键；无键载体与非载体都是 <see langword="null"/>。</returns>
    public static object? CarrierKeyOf(object? value) =>
        value is not null && Registry.TryGetValue(value, out var box) ? box.Key : null;

    /// <summary>载体身份的记录；值可以为空键，所以用盒子。</summary>
    private sealed class Box(object? key)
    {
        public object? Key { get; } = key;
    }
}
