namespace Dsh.AgentLoop;

/// <summary>
/// 一次模型请求失败之后，听众能回的那个动作（上游 <c>RequestErrorAction</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只有两态，所以它本该是个联合——但它过 <c>object?</c> 边界。</b>
/// 上游那个类型是 <c>{ kind: 'retry' } | undefined</c>：不重试时**根本不是值**，
/// 而是"没有值"。而本仓这条瀑布的返回值要经过 <c>object?</c>（监听器参数是
/// <c>object?[]</c>），于是"缺席"与"有一个值"在类型上分不开——
/// 联合的事例过不了 <c>case T</c>（<c>C307</c> 的形状）。
/// </para>
/// <para>
/// <b>所以缺席被搬进类型里。</b> <see cref="NoRetry"/> 是"不重试"这个**值**
/// （不是 <see langword="null"/>），<see cref="Retry"/> 是"重试"。瀑布收不到任何返回值时
/// 也落成 <see cref="NoRetry"/>——上游那里是 <c>undefined</c>，语义相同。
/// </para>
/// <para>
/// <b>为什么不是 <see langword="bool"/>。</b> 上游这个类型后面还要长字段（重试预算、
/// 退避覆写），而本仓现在只有"重试／不重试"这一格；写成 <c>bool</c> 会让将来
/// 加字段时**改掉判据的形状**（<c>Assert.True</c> 变 <c>Assert.IsType&lt;Retry&gt;</c>），
/// 而判据的形状一变，读它的人就得重新学一遍。留一个具名类型，将来加字段是加字段。
/// </para>
/// </remarks>
public abstract record RequestErrorAction
{
    /// <summary>不重试：那次失败原样抛出去，回合以错误收口。</summary>
    /// <remarks>上游这里是 <c>undefined</c>——"没有动作"。</remarks>
    public static readonly RequestErrorAction NoRetry = new NoRetryRequestErrorAction();

    /// <summary>重试：驱动器在同一个步里再发一次请求。</summary>
    public static readonly RequestErrorAction Retry = new RetryRequestErrorAction();
}

/// <summary>不重试（上游那个 <c>undefined</c>）。</summary>
public sealed record NoRetryRequestErrorAction : RequestErrorAction;

/// <summary>重试（上游那个 <c>{ kind: 'retry' }</c>）。</summary>
public sealed record RetryRequestErrorAction : RequestErrorAction;
