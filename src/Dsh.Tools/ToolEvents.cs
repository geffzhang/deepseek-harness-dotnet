namespace Dsh.Tools;

/// <summary>注册表发出 / 接听的五个事件名（上游 <c>declare module</c> 里那五条）。</summary>
/// <remarks>
/// <para>
/// <b>事件名是常量，不是散落的字面量。</b> 它们同时被注册表、策略包与几份判据使用；写成
/// 字面量时拼错一次也不会报错——监听器只是永远收不到东西（这条在本仓已踩过，见 `C285` 一族）。
/// </para>
/// <para>
/// <b>四条是瀑布，一条是通知，一条是发射。</b> 语义差别不是风格：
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
}
