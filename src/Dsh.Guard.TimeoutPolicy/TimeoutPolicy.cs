namespace Dsh.Guard.TimeoutPolicy;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Tools;

/// <summary>
/// 协作式工具调用的超时执行者（上游 <c>@deepseek-ai/dsh-tool-call-timeout-policy</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只做一件事：给"声明了预算的工具"换一条带截止时间的信号，然后等。</b> 工具自己承诺会把
/// <c>exec.signal</c> 转发给一个能在取消后到达静默的实现（声明 <see cref="ToolDefinition.TimeoutMs"/>
/// 就是这份承诺），于是这里**不**去竞赛、也**不**放弃工具那个 promise——上游原话是
/// "arms that deadline and maps its own expiry to <c>TOOL_TIMEOUT</c> without racing or abandoning
/// the tool promise"。取消一个不等它结束的调用，会让"工具还在写文件、模型已经拿到失败"成为常态。
/// </para>
/// <para>
/// <b>为什么挂 <c>tools/execute</c> 而不是 <c>tools/pre-execute</c>。</b> 需要环绕能力：只有瀑布里
/// 那个 <c>next()</c> 之后的返回点，才知道"工具已经跑到静默"，也才有权力把结论换掉。前置事件上
/// 只能拒绝，不能替换。
/// </para>
/// <para>
/// <b>码的作用域是这一层唯一的细活。</b> <see cref="ToolTimeoutCode"/> 同时充当
/// <see cref="Timeouts.Deadline"/> 的分类码与替换结论上的 <c>error.code</c>。回收原因时**必须**
/// 带上这个码：外层还有一条别的 <c>tools/execute</c> 包装器（嵌套死线）时，它先到期的那条
/// 会让这里的信号中止，而按自己的码去问会问不到东西 ⇒ 读成"普通上游取消"⇒ 保留工具自己的取消
/// 结论，而不是误报成这次的超时。
/// </para>
/// </remarks>
public sealed class TimeoutPolicy
{
    /// <summary>本插件拥有的分类码；同时是内部死线的码与替换结论上的 <c>error.code</c>。</summary>
    public const string ToolTimeoutCode = "TOOL_TIMEOUT";

    /// <summary>加载器诊断用的插件名（上游 <c>export const name</c>）。</summary>
    public const string PluginName = "timeout-policy";

    /// <summary>替换结论的错误类名（上游 <c>info.name</c>）。</summary>
    public const string TimeoutErrorName = "ToolTimeoutError";

    /// <summary>作为 cordis 插件加载（零配置）。</summary>
    /// <remarks>
    /// <b>依赖表里写的是 <c>tools</c>，所以这个插件在没有注册表的进程里根本不会激活。</b>
    /// 上游写 <c>static inject = ['tools']</c>；本仓把同一条写进声明，并在构造函数里严格取一次——
    /// 声明负责"别在错的进程里启动"，取一次负责"启动时它真的在"。
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new TimeoutPolicy(ctx);
            return Effect.None.Instance;
        },
        PluginName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [ToolRuntime.ServiceName] = null,
        });

    private readonly ToolRuntime _tools;
    private readonly TimeProvider _time;

    /// <summary>挂上环绕派发的超时包装器。</summary>
    /// <param name="ctx">挂载上下文。</param>
    /// <param name="time">时间源；省略用 <see cref="TimeProvider.System"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">工具注册表没装。</exception>
    /// <remarks>
    /// <b>监听器挂在 <paramref name="ctx"/> 的 fiber 上，所以卸载即摘掉。</b> 上游那条
    /// "disposal (HMR safety)" 判据判的就是这件事：插件 fiber 释放之后，同一个工具的派发必须
    /// 重新看见**调用方**那条信号。写成静态注册的话，热重载一次就多一层包装器，而且没人能摘掉它。
    /// </remarks>
    public TimeoutPolicy(Context ctx, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        _tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException(
                "timeout-policy requires the tools service; load ToolRuntime first");
        _time = time ?? TimeProvider.System;

        _ = ctx.On(ToolEvents.Execute, Listen);
    }

    /// <summary>本插件死线赢了时替换上去的那条结论。</summary>
    /// <param name="timeoutMs">花掉的预算，会被渲染进模型可见的文案。</param>
    /// <returns><c>isError</c> 的失败结论，<c>error.code</c> 就是 <see cref="ToolTimeoutCode"/>。</returns>
    /// <remarks>
    /// <b>文案里的数字是预算，不是实测耗时。</b> 上游同一句
    /// <c>tool call timed out after ${timeoutMs}ms</c>：协作式超时的语义是"预算用完了"，
    /// 而实测耗时在协作式世界里没有定义（工具可能花任意长的时间到静默）。
    /// </remarks>
    public static ToolExecutionResult ToolTimeoutResult(int timeoutMs) =>
        ToolOutcomes.Failure(
            $"tool call timed out after {timeoutMs}ms",
            new ToolErrorInfo(TimeoutErrorName, ToolTimeoutCode));

    /// <summary>瀑布监听器本体：从参数数组里取执行身份与 <c>next</c>。</summary>
    /// <param name="args"><c>[execution, next]</c>。</param>
    /// <returns>一条工具结论（异步，经 <c>SettleResultAsync</c> 摊平）。</returns>
    private object? Listen(object?[] args)
    {
        var execution = (ToolExecution)args[0]!;
        var next = (Func<object?>)args[^1]!;
        return WrapAsync(execution, next);
    }

    /// <summary>换信号 → 委派 → 只在自己那条死线赢了时替换结论 → 还原信号。</summary>
    /// <param name="execution">这次调用的执行身份（唯一可写的字段是它的信号）。</param>
    /// <param name="next">瀑布的下一段。</param>
    /// <returns>派发结论。</returns>
    /// <remarks>
    /// <para>
    /// <b>没有声明预算的工具原样放行，一个字都不改。</b> 不换信号、不造死线、不判结论——
    /// 上游第一句就是 <c>if (timeoutMs === undefined) return next()</c>。给它造一条"永不中止"的
    /// 死线在行为上几乎一样，但它会让"这条路径上没有计时器"从事实变成推断。
    /// </para>
    /// <para>
    /// <b>还原写在 <c>finally</c> 里，因为 <c>post-execute</c> 看见的必须是调用方那条。</b>
    /// 不还原的话，下游监听器拿到的是这条**可能已经中止**的超时信号，于是"调用方有没有放弃"
    /// 这个判断会被一个过期的计时器污染。同理，这里还原的是"进来时读到的那条"，不是某个记下来的
    /// 调用方信号——外面还可能有别的包装器，它换上去的那条才是这个位置的上游。
    /// </para>
    /// <para>
    /// <b>顺序是"先取结论，再判死线"。</b> 反过来（先判后取）会在死线刚好在两者之间到期时，
    /// 用一条超时结论把一次**已经成功**的调用盖掉；上游把 <c>timeoutOf</c> 放在 <c>await next()</c>
    /// 之后，判的是"工具跑到静默时，我的计时器是不是已经响过"。
    /// </para>
    /// </remarks>
    private async Task<ToolExecutionResult> WrapAsync(ToolExecution execution, Func<object?> next)
    {
        var timeoutMs = _tools.Get(execution.Name, execution.Agent)?.TimeoutMs;
        if (timeoutMs is null)
        {
            return await ToolOutcomes.SettleResultAsync(next()).ConfigureAwait(false);
        }

        using var deadline = Timeouts.Deadline(execution.Signal, timeoutMs.Value, ToolTimeoutCode, _time);
        var upstream = execution.Signal;
        execution.Signal = deadline.Signal;
        try
        {
            var result = await ToolOutcomes.SettleResultAsync(next()).ConfigureAwait(false);
            return Timeouts.TimeoutOf(deadline.Signal, ToolTimeoutCode) is not null
                ? ToolTimeoutResult(timeoutMs.Value)
                : result;
        }
        finally
        {
            execution.Signal = upstream;
        }
    }
}
