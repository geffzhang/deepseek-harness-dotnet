namespace Dsh.Tools;

/// <summary>注册表发出 / 接听的六个事件名（上游 <c>declare module</c> 里那六条）。</summary>
/// <remarks>
/// <para>
/// <b>事件名是常量，不是散落的字面量。</b> 它们同时被注册表、策略包与几份判据使用；写成
/// 字面量时拼错一次也不会报错——监听器只是永远收不到东西（这条在本仓已踩过，见 `C285` 一族）。
/// </para>
/// <para>
/// <b>五条是瀑布，一条是通知，一条是发射。</b> 语义差别不是风格：
/// <c>pre-execute</c> / <c>execute</c> / <c>post-execute</c> 是瀑布（<c>next()</c> 决定要不要让
/// 后面的人看到），<c>result</c> 是发射（同步调用一圈观察者，失败只进日志），
/// <c>change</c> 是通知（工具集合变了）。
/// </para>
/// </remarks>
public static class ToolEvents
{
    /// <summary>派发前的策略瀑布；<c>next()</c> 等于放行。</summary>
    public const string PreExecute = "tools/pre-execute";

    /// <summary>环绕派发的瀑布：超时、重试、度量都挂在这里。</summary>
    public const string Execute = "tools/execute";

    /// <summary>派发后的策略瀑布。</summary>
    public const string PostExecute = "tools/post-execute";

    /// <summary>最终结论的观察事件（发射，只看不改）。</summary>
    public const string Result = "tools/result";

    /// <summary>工具集合变了（注册、撤销、或某个作用域的 restrict 变了）。</summary>
    public const string Change = "tools/change";

    /// <summary>
    /// 一条已落定的 `run_code` 子派发在**写日志之前**经过的瀑布：监听器可以把要落盘的那份内容
    /// 换成预览＋定位指针（上游 <c>tools/ptc-dispatch-log</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它换的只是日志里那一份。</b> 程序已经拿到完整的值，模型看到的是 `run_code` 的外层结论
    /// ——两者都不经过这里。上游把这句话写进了事件声明："Only the logged copy is affected"。
    /// </para>
    /// <para>
    /// <b>名字里带 <c>ptc</c>，因为它只属于 PTC 模式的那条子派发路径。</b> 原生派发走
    /// <see cref="Result"/> 与 <c>tool/result</c> 会话事件；子派发没有自己的 <c>tool/result</c>，
    /// 它的落盘副本由 `run_code` 桥写在 <c>tool/ptc-dispatch</c> 上。把这个瀑布挂到
    /// <see cref="Result"/> 上看起来更省事，代价是"**spill 之类的东西会开始改写原生工具结果**"
    /// ——而上游恰好没有让它们改。
    /// </para>
    /// <para>
    /// ⚠️ 它与 L4 会话事件 <c>tool/ptc-dispatch</c> / <c>tool/ptc-dispatch-start</c>
    /// **不是一回事**：那两个是**写进日志的记录**（词表在 `Dsh.Session`，生产者是桥），
    /// 这个是 `ctx` 上的**事件**（不落盘）。
    /// </para>
    /// </remarks>
    public const string PtcDispatchLog = "tools/ptc-dispatch-log";
}
