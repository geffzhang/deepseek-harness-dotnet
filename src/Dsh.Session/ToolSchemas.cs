namespace Dsh.Session;

using Dsh.Ai;
using Dsh.Cosmokit;

/// <summary>两个工具 schema 是否"同一个"：同一路径装配出来的产物，按内容比较。</summary>
/// <remarks>
/// <para>
/// 上游有两处提到这件事，用的是同一句判据：<c>request-header.ts</c> 的
/// <c>sameSchema</c> 与 <c>tool-history.ts</c> 里的 <c>redeclared</c> 判定，
/// 都是 <c>JSON.stringify(a) === JSON.stringify(b)</c>。
/// </para>
/// <para>
/// <b>本仓只有一份实现（`C108`）。</b> 上游那两处之所以能各写一遍，是因为
/// <c>JSON.stringify</c> 就在语言里；本仓的替代品（顺序无关深比较）必须共享，
/// 否则某一天其中一处改了判据、另一处没改，症状是"头相等了但工具历史判成重新声明"
/// 或者反过来——两种都不会报错。上游那句注释自己写着 "assembled through the same
/// path"，同路径装配在本仓是构造保证，所以这条放宽在实践中不可达。
/// </para>
/// <para>
/// <b>放宽的只是单个 schema 内部的键顺序。</b> 工具数组的顺序仍然是契约
/// （<see cref="SessionRequestHeader.HeaderEquals"/> 保序逐项比）。
/// </para>
/// </remarks>
internal static class ToolSchemas
{
    /// <summary>两个 schema 是否按内容相同。</summary>
    /// <param name="left">一个 schema。</param>
    /// <param name="right">另一个 schema。</param>
    /// <returns>是否相同。</returns>
    internal static bool Same(ToolSchema left, ToolSchema right) =>
        left.DeferLoading == right.DeferLoading
        && string.Equals(left.Name, right.Name, StringComparison.Ordinal)
        && string.Equals(left.Description, right.Description, StringComparison.Ordinal)
        && CosmoValues.DeepEqual(left.Parameters, right.Parameters);
}
