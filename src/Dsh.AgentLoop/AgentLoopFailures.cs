namespace Dsh.AgentLoop;

using System.Runtime.ExceptionServices;

/// <summary>
/// 一批收尾失败的出口（上游 <c>throwCollectedFailures</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>一条就抛它自己，多条才聚合。</b> 上游原文是 <c>if (failures.length === 1) throw
/// failures[0]</c>——这不是省事：单条失败时调用方拿到的必须是**那个**实例
/// （判据在 `resource-lifecycle.spec.ts` 里比的是 <c>rejects.toBe(failure)</c>），
/// 聚合成 <see cref="AggregateException"/> 会让"是不是同一个错误"变成"消息像不像"。
/// </para>
/// <para>
/// <b>重抛走 <see cref="ExceptionDispatchInfo"/>。</b> C# 的 <c>throw value</c> 会重置栈，
/// 于是"哪儿出的错"变成"哪儿抛的错"。上游 <c>throw value</c> 保留原栈，
/// 所以这里也不能直接 <c>throw failures[0]</c>。
/// </para>
/// <para>
/// <b>空集合不抛。</b> 上游函数在那条路径上返回 <c>undefined</c>，"什么都没坏"不是一个结局。
/// </para>
/// </remarks>
internal static class CollectedFailures
{
    /// <summary>按条数决定抛单个还是聚合。</summary>
    /// <param name="failures">按发生顺序收集到的失败。</param>
    /// <param name="message">多条时那句聚合消息。</param>
    public static void Throw(IReadOnlyList<Exception> failures, string message)
    {
        ArgumentNullException.ThrowIfNull(failures);

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        if (failures.Count > 1)
        {
            throw new AgentLoopAggregateException(message, failures);
        }
    }
}

/// <summary>一条"聚合了多个收尾失败"的异常，<b>消息就是给定的那一句</b>。</summary>
/// <remarks>
/// 理由与 <c>ActivationAggregateException</c> 逐字相同：<see cref="AggregateException"/>
/// 的带消息构造会把每个内层消息追加进自己的 <see cref="Exception.Message"/>，
/// 而 C# 侧上游的 <c>AggregateError</c> 保留传入的那句。差别在判据上很实：
/// 一条比 <c>'agent loop disposal failed'</c> 的断言会因为多出来的括号而红，
/// 而那句消息是用户看得见的那一段诊断。
/// </remarks>
public sealed class AgentLoopAggregateException : AggregateException
{
    private readonly string _message;

    /// <summary>聚合并钉住消息。</summary>
    /// <param name="message">上游传给 <c>AggregateError</c> 的那一句。</param>
    /// <param name="failures">按发生顺序的失败。</param>
    public AgentLoopAggregateException(string message, IEnumerable<Exception> failures)
        : base(message, failures) => _message = message;

    /// <inheritdoc />
    public override string Message => _message;
}
