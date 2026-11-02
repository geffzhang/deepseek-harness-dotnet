namespace Dsh.Tools;

/// <summary>
/// `run_code` 桥要驱动的那台调度状态机的**一步**（上游 <c>TOOL_RUNTIME_SCHEDULER</c> 的判别式）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是状态机的一步，不是一个"封闭的一组各有内容的事例"。</b> 三支共用同一份"执行 ＋ 可选结论"，
/// 所以是枚举不是 C# 15 的联合——与 <c>StepKind</c> 的分野同一条理由（`ScheduledToolPreparation`
/// 的四支）。差别只有一处：<c>StepKind</c> 的 <c>Ready</c> 是**内部中间态**（"闸门还没过完"），
/// 而这里是**交给桥的三个出口**，<c>Ready</c> 永远不会出现在这一层。
/// </para>
/// <para>
/// <b>为什么要有这一层，而不是把 <c>PrepareExecutionAsync</c> 直接开放。</b> 上游用
/// <c>registry[TOOL_RUNTIME_SCHEDULER]</c>（一个 <c>unique symbol</c>）把四个私有方法只交给同包的
/// `ptc.ts`；本仓的 <c>private</c> 是 per-class、不是 per-assembly，同一个程序集里也拿不到
/// （§208 量出来的第一条前置）。于是这条边只能显式开：`internal` 四个门面，签名与语义跟上游那四个
/// 一一对应，**能力面不多不少**——桥需要的是"跑哪一段、结论在哪儿、要不要进 post-execute"，
/// 不是"重写整条管线"。
/// </para>
/// </remarks>
internal enum ToolStage
{
    /// <summary>闸门全过了，可以让环绕派发与工具体跑起来。</summary>
    Dispatch,

    /// <summary>结论已定，但策略（<c>post-execute</c>）仍有权改它。</summary>
    PostResult,

    /// <summary>结论已定且是终局：管线失败，策略看不见这次调用。</summary>
    FinalResult,
}

/// <summary>staged 接口的一步：走到哪一段、哪次执行、已定的结论（若有）。</summary>
/// <param name="Stage">接下来要走的那一段。</param>
/// <param name="Run">这次执行的运行上下文（带信号、延迟上下文、收尾回调）。</param>
/// <param name="Result"><see cref="ToolStage.Dispatch"/> 时为 <see langword="null"/>——结论还没产生。</param>
/// <remarks>
/// <b><paramref name="Result"/> 在 <see cref="ToolStage.Dispatch"/> 上必须是空的，在这里写成可空
/// 而不是两个类型</b>：三支的载荷是同一种"执行 ＋ 可能已定的结论"，拆成两个类型只会让调用点
/// 多一次判空（同 <c>ScheduledStep</c> 的取舍）。
/// </remarks>
internal readonly record struct StagedStep(ToolStage Stage, ToolRunContext Run, ToolExecutionResult? Result = null);
