namespace Dsh.SystemPrompt;

using System.Collections.Generic;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 本次装配的装配主体：只回答"这一装配属于哪个会话"（上游由 `dsh-agent` 合并进
/// <see cref="AssembleContext"/> 的 `agent?: Agent` 那一格，收窄后的形状）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是一个只有一格的接口，而不是把 <c>Agent</c> 整个搬进来。</b>
/// 上游的文本提供者只用到 <c>context.agent?.session</c> 这一个成员；把完整代理接口搬进
/// <c>Dsh.SystemPrompt</c> 会让这个**底层**包反过来依赖 <c>Dsh.AgentLoop</c>，而后者正依赖
/// 它——成环。收窄到"会话"这一格既够用、又让依赖方向保持向下（`C292`）。
/// </para>
/// <para>
/// <b>它的实现方是 <c>IAgent</c>（`Dsh.AgentLoop`）。</b> 那个接口的 <c>Session</c> 成员形状
/// 与本接口一致，于是"代理参与装配"这件事在类型上就成立，不需要运行期强转或鸭子类型。
/// </para>
/// </remarks>
public interface IPromptSubject
{
    /// <summary>这个主体驱动的活会话；它的日志是耐久真源。</summary>
    Session Session { get; }
}

/// <summary>
/// 一次提示词装配的调用方上下文（上游 <c>AssembleContext</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 上游这个 interface 是**可合并扩展**的：别的包用 <c>declare module</c> 往里加字段
/// （`agent-loop` 加 `agent`，上游的测试往里塞一个 `who` 标记）。C# 没有声明合并，
/// 这一格落在 `C242`：本仓把它做成**可继承的普通类**——需要的包派生一层加属性，
/// 而不是往同一个类型上"再声明一次"。
/// </para>
/// <para>
/// <b>唯一破例的那一格是 <see cref="Agent"/>，理由不是"它常用"而是"它必须向下看"。</b>
/// 会话模式的运行时上下文（<c>sandbox:policy</c>）这类**低层**消费者也要读"本次装配属于哪个会话"，
/// 它们不可能派生一个属于 `Dsh.AgentLoop` 的上下文类。于是这一格以
/// <see cref="IPromptSubject"/> 的形状进基类，其余字段照 `C242` 走派生（`C292`）。
/// </para>
/// <para>
/// <b><see cref="Signal"/> 只是「这一次显式装配请求」的控制信号。</b> 上游把这句话写进事件注释：
/// 不许留着它去控制后续回合。空值与「有不取消的信号」是两件事，所以用可空
/// <see cref="CancellationToken"/> 而不是默认值——默认值那个 `None` 恰好是"永不取消"，
/// 用它当哨兵就把两个状态压成一个（与 `C234` 的 `out` 布尔同族）。
/// </para>
/// </remarks>
public class AssembleContext
{
    /// <summary>参与本次装配的作用域；为空时只有全局注册与无主体监听器参与。</summary>
    public object? Scope { get; init; }

    /// <summary>本次装配的装配主体；为空表示这次装配不属于任何代理。</summary>
    /// <remarks>
    /// <b>它影响的是"提供者能看到什么"，不是"谁参与装配"。</b> 参与方由 <see cref="Scope"/>
    /// 决定：没有主体时全局提供者与无主体监听器照样跑（上游原话："When absent, only global providers
    /// and subject-less listeners participate"）。所以 <c>sandbox:policy</c> 在没有代理时
    /// 贡献空串，而不是整条上下文消失——判据 `OmitsDiagnosticsWithoutAnAgent` 判的就是这个区别。
    /// </remarks>
    public IPromptSubject? Agent { get; init; }

    /// <summary>请求本次装配的那个回合的控制信号；没有就为空。</summary>
    public CancellationToken? Signal { get; init; }
}

/// <summary>
/// 一段提示词正文：常量文本，或每次装配时求值的提供者
/// （上游 <c>string | ((context) =&gt; string)</c>）。
/// </summary>
/// <remarks>
/// 上游用联合类型表达，本仓用带隐式转换的只读结构体：常量那一侧调用点仍是
/// <c>Text = "Be precise."</c>。**提供者那一侧不能靠隐式转换**——C# 不允许 lambda
/// 作为用户定义转换的源（`Text = context =&gt; …` 编译不过，B3.4a 的注释当初写错了），
/// 所以提供者写成 <see cref="Dynamic"/>。
/// 用结构体而不是"两个可空字段"，是为了让"既没有常量也没有提供者"在类型上就不可能出现。
/// </remarks>
public readonly struct PromptText
{
    private readonly string? _literal;
    private readonly Func<AssembleContext, string>? _provider;

    private PromptText(string? literal, Func<AssembleContext, string>? provider)
    {
        _literal = literal;
        _provider = provider;
    }

    /// <summary>用一段常量正文构造。</summary>
    /// <param name="text">正文。</param>
    /// <remarks>
    /// <b>空引用收窄成空串，不报错。</b> 上游的人格模板来自可空配置
    /// （<c>config.personaPrefix ?? ''</c>），"没配人格"是一件正常的事——
    /// 它到这里必须变成"空正文"，由渲染时过滤掉，而不是抛。
    /// </remarks>
    public static implicit operator PromptText(string? text) => new(text ?? string.Empty, null);

    /// <summary>用一个按装配上下文求值的提供者构造。</summary>
    /// <param name="provider">提供者。</param>
    public static implicit operator PromptText(Func<AssembleContext, string> provider) =>
        new(null, provider ?? throw new ArgumentNullException(nameof(provider)));

    /// <summary>用一个按装配上下文求值的提供者构造（lambda 的显式入口）。</summary>
    /// <param name="provider">提供者。</param>
    /// <returns>提供者形态的正文。</returns>
    /// <remarks>
    /// <b>这个工厂不是多余的。</b> 上面的隐式转换只对 <see cref="Func{T,TResult}"/> 型的
    /// **变量**生效：写 <c>Text = context =&gt; "x"</c> 时源是 lambda 表达式，而 C# 不允许
    /// lambda 直接走用户定义转换（要先有委托类型，委托类型的隐式转换又不在候选里）。
    /// 于是调用点分两种写法：常量用隐式转换、提供者用本方法。
    /// </remarks>
    public static PromptText Dynamic(Func<AssembleContext, string> provider) => provider;

    /// <summary>按当前装配上下文求出正文。</summary>
    /// <param name="context">本次装配的上下文。</param>
    /// <returns>正文；常量分支原样返回。</returns>
    /// <exception cref="InvalidOperationException">既没有常量也没有提供者（即结构体的默认值）。</exception>
    public string Resolve(AssembleContext context) =>
        _provider is not null
            ? _provider(context)
            : _literal ?? throw new InvalidOperationException("prompt text is neither a literal nor a provider");

    /// <summary>是否由提供者产生（而不是常量）。</summary>
    public bool IsProvider => _provider is not null;
}

/// <summary>一条已注册的系统提示词分区（上游 <c>PromptSection</c>）。</summary>
/// <remarks>
/// <para>
/// <see cref="Order"/> 升序拼接；<b>同序按名字的 code-unit 序</b>——用序数比较而不是
/// 文化相关比较，否则同一份注册在 zh-CN 与 de-DE 的机器上会排出两种提示词。
/// </para>
/// <para>
/// <see cref="Complete"/> 为真时，本次装配跑完合作式瀑布之后把这一条**还原成唯一分区**；
/// 两条生效的 complete 让装配失败。
/// </para>
/// </remarks>
public sealed class PromptSection
{
    /// <summary>唯一名字；同名注册抛错。</summary>
    public required string Name { get; init; }

    /// <summary>拼接顺序，必须是有限数。</summary>
    public required double Order { get; init; }

    /// <summary>静态正文或按装配求值的提供者；正文里可以引用 <c>{{variable}}</c>。</summary>
    public required PromptText Text { get; init; }

    /// <summary>是否插值。缺省（<see langword="null"/>）等同真；<see langword="false"/> 保留字面量。</summary>
    public bool? Interpolate { get; init; }

    /// <summary>把这一条当作完整系统提示词。</summary>
    public bool? Complete { get; init; }
}

/// <summary>一条动态运行时上下文（上游 <c>PromptContext</c>）。</summary>
/// <remarks>
/// 空正文不贡献任何东西——这是"提供者活着、但此刻没有话要说"的唯一表达方式，
/// 与 `runtime-context` 里那个三态之一的 <c>''</c> 是同一条约定。
/// </remarks>
public sealed class PromptContext
{
    /// <summary>唯一名字；同名注册抛错。</summary>
    public required string Name { get; init; }

    /// <summary>拼接顺序，升序。</summary>
    public required double Order { get; init; }

    /// <summary>静态正文或按装配求值的提供者。</summary>
    public required PromptText Text { get; init; }

    /// <summary>是否插值。缺省（<see langword="null"/>）等同真；<see langword="false"/> 保留字面量。</summary>
    public bool? Interpolate { get; init; }

    /// <summary>关闭可选运行时上下文时仍然保留这一条。</summary>
    public bool? Required { get; init; }
}

/// <summary>装配结果里的一条分区：<see cref="PromptSection"/> 加上已求值的正文。</summary>
/// <remarks>
/// <see cref="Text"/> 可写：合作式瀑布里的监听器可以改写它，而 <c>complete</c> 分区
/// 在瀑布之后要按**装配前**的副本还原——上游就是靠"先存一份、事后覆盖"做到"监听器改不动
/// 完整分区"的。
/// </remarks>
public sealed class AssembledSection
{
    /// <summary>贡献这条分区的名字。</summary>
    public required string Name { get; set; }

    /// <summary>已求值、<b>尚未插值</b>的正文。</summary>
    public required string Text { get; set; }

    /// <summary>是否插值；<see langword="null"/> 表示注册时没写（等同真）。</summary>
    public bool? Interpolate { get; init; }
}

/// <summary>装配结果里的一条运行时上下文。</summary>
public sealed class AssembledContext
{
    /// <summary>贡献这条上下文的名字。</summary>
    public required string Name { get; set; }

    /// <summary>插值之前的正文。</summary>
    public required string Text { get; set; }

    /// <summary>是否插值；<see langword="null"/> 表示注册时没写（等同真）。</summary>
    public bool? Interpolate { get; init; }
}

/// <summary>一个工具声明提供者给本次装配的答案（上游 <c>ToolProviderResult</c>）。</summary>
/// <param name="Schemas">本次装配可见的声明。</param>
/// <param name="KnownNames">
/// 限制之前的名字全集，用于配置校验；缺省（<see langword="null"/>）取 <paramref name="Schemas"/> 的名字。
/// </param>
public sealed record ToolProviderResult(
    IReadOnlyList<ToolSchema> Schemas,
    IReadOnlyList<string>? KnownNames = null);

/// <summary>装配出来的模型输入（上游 <c>PromptAssembly</c>）。</summary>
/// <remarks>
/// <para>
/// 分区与上下文在渲染之前**都不插值**；工具已经排成规范顺序（顺序与校验在 `B3.4b`）。
/// </para>
/// <para>
/// <b><see cref="Variables"/> 用 <see cref="OrderedDictionary{TKey,TValue}"/>。</b>
/// 上游是 <c>Record&lt;string, string | undefined&gt;</c>：键序即插入序，而"注册过但这个装配里
/// 没有值"用 <see langword="null"/> 表达——与"压根没注册"分成两件事，两条错误文案不同。
/// <see cref="Dictionary{TKey,TValue}"/> 的枚举序是未定义的，用它会把
/// "registered variables: …" 那句里的名字顺序变成一个不可依赖的东西。
/// </para>
/// </remarks>
public sealed class PromptAssembly
{
    /// <summary>按顺序列好的分区。</summary>
    public required List<AssembledSection> Sections { get; init; }

    /// <summary>按顺序列好的运行时上下文。</summary>
    public required List<AssembledContext> Contexts { get; init; }

    /// <summary>已排成规范顺序的工具声明。</summary>
    public required List<ToolSchema> Tools { get; init; }

    /// <summary>变量名到值；<see langword="null"/> 表示"注册过，但本次装配没有值"。</summary>
    public required OrderedDictionary<string, string?> Variables { get; init; }

    /// <summary>造一份空装配（四个通道都空）。</summary>
    /// <returns>可继续填充的空装配。</returns>
    public static PromptAssembly Empty() => new()
    {
        Sections = [],
        Contexts = [],
        Tools = [],
        Variables = [],
    };
}
