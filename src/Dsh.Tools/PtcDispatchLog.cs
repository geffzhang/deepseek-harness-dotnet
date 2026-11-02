namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>
/// 一条已落定的 `run_code` 子派发正要写日志时的样子（上游 <c>PtcDispatchLog</c>）：
/// 外层调用、子调用身份、以及监听器可以改写的那份落盘内容。
/// </summary>
/// <param name="Exec">外层那次 <c>run_code</c> 的执行身份（会话归属者、外层调用 id）。</param>
/// <param name="SubCallId">子调用 id（新调用形如 <c>&lt;parent&gt;:ptc:&lt;n&gt;</c>）。</param>
/// <param name="Name">被派发的工具名。</param>
/// <param name="IsError">这次子调用是不是以错误落定的。</param>
/// <param name="Content">子调用完整的面向上模型的内容——也就是落盘事件的**默认载荷**。</param>
/// <param name="Agent">外层调用的主体（作用域路由键、溢出归属者）；外层没有主体时缺席。</param>
/// <remarks>
/// <para>
/// <b><paramref name="Content"/> 是**渲染之后**的投影，不是程序拿到的那个值。</b> 上游注释：
/// "`content` is the RENDERED result projection (what a native `tool/result` would carry) —
/// the program itself received the structured `value`". 于是监听器改它，改的是"日志里那份"，
/// 改不动程序看到的返回值，也改不动模型看到的 `run_code` 外层结论。
/// </para>
/// <para>
/// <b>构造参数顺序与上游字段顺序不同：<paramref name="Agent"/> 排最后。</b> 上游把它写在第二位，
/// 但它是唯一可选的一格；记录的位置参数就是调用点读到的顺序，把必填格埋在可选参数中间会让每个
/// 构造点都要写全四个名字（同 <see cref="PtcRunResult"/> 的取舍）。
/// </para>
/// <para>
/// <b><paramref name="Agent"/> 是 <see cref="object"/>。</b> 与 <see cref="ToolExecution.Agent"/>
/// 同一格、同一个理由（`C309`）：工具层不认识代理类型，写死它就成了一条反向边。
/// </para>
/// </remarks>
public sealed record PtcDispatchLog(
    ToolExecution Exec,
    ToolCallId SubCallId,
    string Name,
    bool IsError,
    IReadOnlyList<ContentBlock> Content,
    object? Agent = null);
