namespace Dsh.Tools;

/// <summary>调度器要看的那一扇门：四个有序阶段 ＋ 一个并发分类（上游 <c>TOOL_RUNTIME_SCHEDULER</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游用 <c>unique symbol</c> 把同包的 <c>tool-calls.ts</c> 与 <c>ptc.ts</c> 放到同一扇门后面。</b>
/// 两个消费者要的是同一组能力：把一次调用拆成"过闸门 → 派发 → 给策略看 → 收尾"四段，
/// 让**只有派发那一段可以重叠**。本仓的四个门面在 <see cref="ToolRuntime"/> 上是 <c>internal</c>
/// （<see cref="ToolRuntime.PrepareStagedAsync"/> 那一族），而调度器住在 <c>Dsh.AgentLoop</c>——
/// 另一个程序集（<c>internal</c> 是 per-assembly，不是 per-package）。于是这一格要显式开一扇门。
/// </para>
/// <para>
/// <b>为什么不把 <c>StagedStep</c>／<c>ToolStage</c> 改成 public。</b> 那条护栏
/// （<c>ToolSeamVisibilityTests.TheStagedStepTypesAreNotPublic</c>）挡的不是"别人能不能用"，
/// 而是**阶段的形状**：一旦 <c>ToolStage</c> 可公开构造，任何人就能在自己的代码里"决定下一步走哪段"，
/// 而四段的顺序由调度器拥有。这扇门给的是**能力**（你可以按序调用它们），不是**形状**——
/// 它自己的步骤类型 <see cref="ToolSchedulerStep"/> 是三支封闭的联合，取到之后只能按事例分派。
/// </para>
/// <para>
/// <b>它与同族三个接缝（<c>IAgentSessionSeam</c>／<c>IWorkingDirectorySeam</c>／
/// <c>IPtcStateOwnerSeam</c>）方向相反。</b> 那三个是"本层缺一个上游有的东西，让宿主补上"；
/// 这一个是"本层有一组能力，按宿主的需要开出去"。共同点是**都必须显式注册**：没有服务时
/// 调度器根本没法工作，所以这里是硬依赖（取不到就抛），不像那三个可以降级。
/// </para>
/// </remarks>
public interface IToolSchedulerSeam
{
    /// <summary>这一次调用能不能与兄弟重叠（**每次调用前重读**）。</summary>
    /// <param name="input">调用输入（要读工具名与参数）。</param>
    /// <returns>并发许可。</returns>
    /// <remarks>
    /// <b>必须在启动前重新读，而不是在批次开始时读一次。</b> 调度器每提交完一条结果就要重分类
    /// 后面还没启动的调用——那正是"一个互斥调用替换掉某个工具之后，排在它后面的兄弟变成屏障"的实现。
    /// </remarks>
    ToolExecutionMode ExecutionMode(ToolExecutionInput input);

    /// <summary>第 1 步：造执行身份、过闸门。</summary>
    /// <param name="input">调用方给的输入。</param>
    /// <returns>下一步走哪一段；<see cref="ToolSchedulerStep.Dispatch"/> 时还没有结论。</returns>
    ValueTask<ToolSchedulerStep> PrepareAsync(ToolExecutionInput input);

    /// <summary>第 2 步：环绕派发 ＋ 工具体，然后把结论归一化。</summary>
    /// <param name="run">第 1 步交出来的运行上下文。</param>
    /// <returns>策略还看不看得见这个结论（<see cref="ToolSchedulerStep.PostResult"/> 还是终局）。</returns>
    ValueTask<ToolSchedulerStep> DispatchAsync(ToolRunContext run);

    /// <summary>第 3 步（策略看不见）：直接收尾。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">已定的终局结论。</param>
    /// <returns>物化之后的最终结论。</returns>
    ToolExecutionResult Finish(ToolRunContext run, ToolExecutionResult result);

    /// <summary>第 3 步（策略看得见）：给策略看，然后收尾。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">派发段定下的结论。</param>
    /// <returns>物化之后的最终结论。</returns>
    ValueTask<ToolExecutionResult> FinalizeAsync(ToolRunContext run, ToolExecutionResult result);
}

/// <summary>调度器第 1／2 步的结论：下一步该走哪一段（上游 <c>prepared.kind</c> 那个三元联合）。</summary>
/// <remarks>
/// <para>
/// <b>三支各自代表一个真实的分岔，不能压成"结果 ＋ 布尔"。</b>
/// <see cref="Dispatch"/> 表示"还没有结论，去跑工具体"；
/// <see cref="PostResult"/> 与 <see cref="FinalResult"/> 都有结论，差别是**策略还看不看得见它**——
/// 前者要过 <c>tools/post-execute</c>，后者已经绕过（管线失败：坏包装器抛了）。
/// 把它压成一个 <c>bool postExecute</c> 参数，调用点就能把 <see langword="false"/> 传成
/// <see langword="true"/>，而症状是"坏监听器的异常被递给了下一圈策略"（§204 的老坑）。
/// </para>
/// <para>
/// <b>它是公开联合，而 <c>StagedStep</c> 仍留在程序集内。</b> 见
/// <see cref="IToolSchedulerSeam"/> 的注：开出去的是能力，不是形状。
/// </para>
/// </remarks>
public union ToolSchedulerStep(
    ToolSchedulerStep.Dispatch,
    ToolSchedulerStep.PostResult,
    ToolSchedulerStep.FinalResult)
{
    /// <summary>还没跑工具体。</summary>
    /// <param name="Run">这次执行的运行上下文。</param>
    public sealed record Dispatch(ToolRunContext Run);

    /// <summary>有结论了，策略还看得见。</summary>
    /// <param name="Run">这次执行的运行上下文。</param>
    /// <param name="Result">派发段定下的结论。</param>
    public sealed record PostResult(ToolRunContext Run, ToolExecutionResult Result);

    /// <summary>有结论了，而且它已经绕过策略（管线失败）。</summary>
    /// <param name="Run">这次执行的运行上下文。</param>
    /// <param name="Result">终局结论。</param>
    public sealed record FinalResult(ToolRunContext Run, ToolExecutionResult Result);
}

/// <summary>把 <see cref="ToolRuntime"/> 的四个 staged 门面译成 <see cref="IToolSchedulerSeam"/>。</summary>
/// <param name="Runtime">拥有那四个门面的运行时。</param>
/// <remarks>
/// <b>它是 <c>internal</c> 的，因为"谁能拿到这扇门"由注册决定，不由构造函数决定。</b>
/// 运行时在 <c>tools:scheduler</c> 这一格注册它（上游同一个意图：那扇门是 symbol 键，
/// 不写在公开的 <c>ctx.tools</c> 上）。
/// </remarks>
internal sealed class ToolSchedulerSeam(ToolRuntime Runtime) : IToolSchedulerSeam
{
    /// <inheritdoc />
    public ToolExecutionMode ExecutionMode(ToolExecutionInput input) => Runtime.ExecutionMode(input);

    /// <inheritdoc />
    public async ValueTask<ToolSchedulerStep> PrepareAsync(ToolExecutionInput input) =>
        Translate(await Runtime.PrepareStagedAsync(input).ConfigureAwait(false));

    /// <inheritdoc />
    public async ValueTask<ToolSchedulerStep> DispatchAsync(ToolRunContext run) =>
        Translate(await Runtime.DispatchStagedAsync(run).ConfigureAwait(false));

    /// <inheritdoc />
    public ToolExecutionResult Finish(ToolRunContext run, ToolExecutionResult result) =>
        Runtime.FinishStaged(run, result);

    /// <inheritdoc />
    public ValueTask<ToolExecutionResult> FinalizeAsync(ToolRunContext run, ToolExecutionResult result) =>
        new(Runtime.FinalizeStagedAsync(run, result));

    /// <summary>把程序集内的步骤译成公开联合。</summary>
    /// <param name="step">staged 那一步。</param>
    /// <returns>公开联合的对应事例。</returns>
    private static ToolSchedulerStep Translate(StagedStep step) => step.Stage switch
    {
        ToolStage.Dispatch => new ToolSchedulerStep.Dispatch(step.Run),
        ToolStage.PostResult => new ToolSchedulerStep.PostResult(step.Run, step.Result ?? throw MissingResult()),
        ToolStage.FinalResult => new ToolSchedulerStep.FinalResult(step.Run, step.Result ?? throw MissingResult()),
        _ => throw MissingResult(),
    };

    /// <summary>"有结论的那两支却没有结论"——不变量被改坏了。</summary>
    /// <returns>永不返回。</returns>
    private static InvalidOperationException MissingResult() =>
        new("tool scheduler seam: a settled stage carries no result");
}
