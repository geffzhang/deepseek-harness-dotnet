namespace Dsh.Infra;

/// <summary>一次超时的完整事实：能力自有的码，加上耗尽的那个截止时间。</summary>
/// <remarks>
/// <para>
/// <b>一个类型、两个使用者。</b> 上游 `dsh-timeout` 的 <c>deadline</c>（整条调用的死线）与
/// <c>idleWatchdog</c>（一次流读取的空闲间隔）盖的是<b>同一个</b> <c>TimeoutReason</c>——
/// 这不是省事，是 <c>timeoutOf(x, code)</c> 能工作的前提：那个函数要判"这条中止原因是不是
/// 一个超时"，如果两个使用者各有一种原因类型，它就得列两个分支，而"嵌套死线"的判据
/// （外层先到、内层必须把它读成普通取消）会在两处各写一遍。
/// </para>
/// <para>
/// <b>为什么不是 <see cref="TimeoutException"/>。</b> 这里发生的超时不是"某个操作慢了"，
/// 而是"某一层自己声明的预算耗尽"。用 BCL 的类型会让调用方在 <c>catch</c> 里分不清
/// 该归成 <c>TIMEOUT</c> 还是 <c>ABORTED</c>，也让"这是我这一层的超时，还是嵌套在里面的
/// 某一层更早声明的"变成不可判定——<see cref="Code"/> 就是为这件事存在的。
/// </para>
/// <para>
/// <b><see cref="Code"/> 必须由能力自己给，而且只有它自己认得。</b> 上游 <c>timeoutOf(x, code)</c>
/// 要求码**精确匹配**才认；不匹配时如实当"上游取消"处理。少这一格，`timeout-policy` 那种
/// "外层 `tools/execute` 包装的计时器先响"的场景就会被误读成自己的超时，模型看到的是
/// 一条伪造的 `TOOL_TIMEOUT`。
/// </para>
/// <para>
/// <b>名字不带 <c>Exception</c> 后缀是照抄上游。</b> 本仓原来叫 <c>IdleTimeoutException</c>
/// （§? 落地 <see cref="IdleWatchdog"/> 时只有空闲看门狗一个用户），改用上游的名字，
/// 是因为现在有第二个用户了：两个名字并存会让 <c>TimeoutOf</c> 出现两个返回类型。
/// </para>
/// </remarks>
public sealed class TimeoutReason : Exception
{
    /// <summary>构造一次超时。</summary>
    /// <param name="code">声明这个截止时间的那个能力自有的码（例如 <c>TOOL_TIMEOUT</c>）。</param>
    /// <param name="timeoutMs">耗尽的预算（毫秒）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> 为空。</exception>
    /// <remarks>
    /// <b>文案逐字照抄：<c>${code} after ${timeoutMs}ms</c>。</b> 它不是给人看的摘要，是
    /// 判据读的那个字符串——上游 <c>expect(reason.message).toBe('BASH_TIMEOUT after 100ms')</c>
    /// 判的是整句。改一个空格就是一次红。
    /// </remarks>
    public TimeoutReason(string code, long timeoutMs)
        : base($"{code} after {timeoutMs}ms")
    {
        ArgumentNullException.ThrowIfNull(code);
        Code = code;
        TimeoutMs = timeoutMs;
    }

    /// <summary>声明这个截止时间的那个能力自有的码。</summary>
    public string Code { get; }

    /// <summary>耗尽的预算（毫秒）。</summary>
    /// <remarks>
    /// <b>是 <see cref="long"/> 而不是 <see cref="int"/>。</b> 与 <see cref="Timeouts"/> 的
    /// 参数同一个理由：上游是 JS 的 <c>number</c>，而本仓的上界常量恰好是 <see cref="int.MaxValue"/>，
    /// 用 <see cref="int"/> 会让"超过上界"这个状态根本不存在。
    /// </remarks>
    public long TimeoutMs { get; }
}
