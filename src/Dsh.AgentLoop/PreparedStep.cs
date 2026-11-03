namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Llm;
using Dsh.SystemPrompt;

/// <summary>
/// 一步提议的结果：否决，或者进入，以及**那一步装配好的提示词**（上游 <c>PreparedStep</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它带装配体，是因为上游那个 <c>preStep</c> 就带着它。</b>
/// 上游那个 <c>PreparedStep</c> 是三支：<c>{ kind: 'reject' }</c>、
/// <c>{ kind: 'enter', messages, startsRequestSeries?, assembly }</c>。
/// 装配体住在"进入"那一支里——因为只有进入的那一步才会用提示词。
/// </para>
/// <para>
/// <b>本仓拆成两个可空字段而不是联合。</b> 上游那个三支联合要过
/// <c>object?</c> 边界吗？<b>不过</b>——它只在驱动器内部流转，从来不进
/// <c>object?[]</c>（那是监听器的参数）。按本仓的规矩（"载荷过边界就不写联合"），
/// 它**本可以**是联合。
/// </para>
/// <para>
/// <b>但本仓还是拆了，因为判据要能分别钉住两支。</b> 一个联合的
/// <c>case T</c> 分派在判据里会写成"是 reject 就…否则…"，于是"两支都在"这件事
/// 变成了"else 那一支"——**判据看不出"它真的是 enter"**。拆成两个可空字段之后，
/// "进入那一支"与"否决那一支"是**两件互斥的事实**，判据可以分别断。
/// </para>
/// </remarks>
public sealed record PreparedStep
{
    /// <summary>构造一个"否决"的提议。</summary>
    /// <param name="assembly">这一步装配好的提示词。</param>
    public PreparedStep(PromptAssembly assembly)
    {
        Assembly = assembly;
    }

    /// <summary>构造一个"进入"的提议。</summary>
    /// <param name="assembly">这一步装配好的提示词。</param>
    /// <param name="enter">进入的决定。</param>
    public PreparedStep(PromptAssembly assembly, EnterPreStep enter)
    {
        Assembly = assembly;
        Enter = enter;
    }

    /// <summary>这一步被否决了（<see cref="PreStepDecision.Reject"/>）。</summary>
    /// <remarks>为真时 <see cref="Enter"/> 必为 <see langword="null"/>。</remarks>
    public bool Rejected => Enter is null;

    /// <summary>这一步进入（<see cref="EnterPreStep"/>）；被否决时为 <see langword="null"/>。</summary>
    public EnterPreStep? Enter { get; init; }

    /// <summary>这一步装配好的提示词（含规范顺序的工具声明）。</summary>
    /// <remarks>
    /// <b>它连被否决的那一步也有。</b> 上游那个 <c>preStep</c> 是"先装配、再进瀑布"，
    /// 所以否决发生时装配**已经发生**了。装配有副作用（它跑 <c>system-prompt/assemble</c>
    /// 那个瀑布），于是"被否决的那一步也装配过"这件事是有后果的——
    /// 判据要能看见它。
    /// </remarks>
    public PromptAssembly Assembly { get; init; }

}

/// <summary>
/// 一次请求准备的结果：最终配置，与（可能没有的）已绑定调用（上游 <c>prepareRequest</c> 的返回）。
/// </summary>
/// <remarks>
/// <b>配置与绑定是两件事。</b> 上游那个 <c>prepareRequest</c> 返回
/// <c>{ config, preparedCall? }</c>：<c>config</c> 一定是有的（适配器物化之后的），
/// 而 <c>preparedCall</c> 可能是没有的（那条路由没注册适配器、被中间件容忍了）。
/// </remarks>
public sealed record PreparedRequest
{
    /// <summary>适配器物化之后的最终配置。</summary>
    public required LlmCallConfig Config { get; init; }

    /// <summary>已绑定的调用；这条路由没注册适配器时为 <see langword="null"/>。</summary>
    public PreparedLlmCall? PreparedCall { get; init; }
}
