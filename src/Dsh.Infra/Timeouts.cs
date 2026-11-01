namespace Dsh.Infra;

/// <summary>一条截止时间的句柄：融合出来的信号 ＋ 清计时器／摘注册的动作。</summary>
/// <remarks>
/// <para>
/// <b>上游是一个带 <c>[Symbol.dispose]</c> 的对象字面量，本仓是一个类。</b> 差别只在"谁来放"：
/// C# 有 <c>using</c>，一句就够（<c>using var d = Timeouts.Deadline(...)</c>），作用域退出即清。
/// 不把它做成 <c>readonly struct</c>（像 <see cref="AbortSignalLink"/> 那样），是因为它同时持有
/// 一个 <see cref="ITimer"/> 与一个链接句柄，两样都要"用完一次"，而 struct 的复制会让人
/// 顺手把它塞进字段里长期持有——那恰好是这里要避免的事。
/// </para>
/// <para>
/// <b><see cref="Dispose"/> 的顺序是"先清计时器，再摘注册"。</b> 反过来的话，摘注册之后计时器还会响，
/// 那一次 <c>Abort</c> 会落在一个已经没人看的合成控制器上——不致命，但它让"处置之后什么都没发生"
/// 变成一句需要论证的话，而不是一个直接成立的事实。
/// </para>
/// </remarks>
public sealed class Deadline : IDisposable
{
    private readonly ITimer? _timer;
    private readonly AbortSignalLink _link;

    internal Deadline(AbortSignal signal, ITimer? timer = null, AbortSignalLink link = default)
    {
        Signal = signal;
        _timer = timer;
        _link = link;
    }

    /// <summary>截止时间的信号：上游取消或预算耗尽时中止（后者带 <see cref="TimeoutReason"/>）。</summary>
    public AbortSignal Signal { get; }

    /// <summary>清掉计时器并摘掉挂在两个源上的注册；可重复调用。</summary>
    public void Dispose()
    {
        _timer?.Dispose();
        _link.Dispose();
    }
}

/// <summary>共享的超时算术：一个上界、一次夹取、一条死线、一次原因回收。</summary>
/// <remarks>
/// <para>
/// <b>为什么这四件事必须在同一处。</b> 它们是同一条契约的四个断面：上界决定"什么样的预算是合法的"，
/// 夹取把它落成一个实数，死线把它变成一个能等的东西，回收把它变成一个<b>可分类的</b>事实。
/// 分开放在各自的调用点上，第一件事就会各自写一遍（本仓已经有两处独立的
/// <c>MaxTimerDelayMs</c> 常量，见下面 <see cref="MaxTimerDelayMs"/> 的备注）。
/// </para>
/// <para>
/// <b>上游是模块级自由函数，本仓是静态类 <c>Timeouts</c>。</b> 不叫 <c>Timeout</c>：同名会把
/// 同命名空间里所有 <c>Timeout.InfiniteTimeSpan</c> 的解析<b>静默</b>改到本类型上
/// （<see cref="IdleWatchdog"/> 里就有一处），症状是一串"类型上没有这个成员"的编译错误，
/// 而原因离现场很远。复数形式既不撞名，也如实表达"这里是一组算术"。
/// </para>
/// <para>
/// <b>时间源是参数，不是静态。</b> 上游靠 <c>vi.useFakeTimers()</c> 替换全局 <c>setTimeout</c>；
/// 本仓的等价接缝是 <see cref="TimeProvider"/>——判据要给"还没到点"这件事一个**确定的落地点**，
/// 只能靠一个能手动拨的表（教训 12：由 <c>Task.Yield</c> 或 <c>Task.Delay</c> 提供的
/// "还没"是时序运气）。
/// </para>
/// </remarks>
public static class Timeouts
{
    /// <summary>Node 的 <c>setTimeout</c> 在不被夹到 1 毫秒的前提下能接受的最大延迟。</summary>
    /// <remarks>
    /// <para>
    /// 上游是 Node 进程，超过这个值 <c>setTimeout</c> 会**悄悄**变成 1 毫秒——那不是"等很久"，
    /// 那是"立刻超时"，而且没有任何报错。本仓的时间源没有这个缺陷，但上界照抄：它是配置值的
    /// 合法性判据，两个实现应当在同一个地方拒绝同一个输入。
    /// </para>
    /// <para>
    /// <b>类型是 <see cref="long"/>，这条是判据不是口味。</b> 这个常量恰好等于 <see cref="int.MaxValue"/>
    /// （2,147,483,647），所以如果超时参数也用 <see cref="int"/>，"超过上界"这个状态<b>不存在</b>：
    /// 那个分支永远是死代码，删掉它<b>一条判据都不会红</b>。上游是 JS 的 <c>number</c>，它天然能表示
    /// 2147483648 与 <c>Infinity</c>，两条拒绝判据都跑得起来。用 <see cref="long"/> 之后
    /// <c>MaxTimerDelayMs + 1</c> 可表示，上界守卫重新变成一条能被判住的规则。
    /// </para>
    /// <para>
    /// ⚠️ 本仓另有 <c>Dsh.Ai.RetryPolicy.MaxTimerDelayMs</c> 与
    /// <see cref="IdleWatchdog.MaxTimerDelayMs"/> 两处同名常量：后者这里改成引用本常量（编译期常量
    /// 可以互相赋值，仍只有一个来源），前者<b>只能是副本</b>——<c>Dsh.Ai</c> 的契约是零依赖，
    /// 引 <c>Dsh.Infra</c> 会破掉它。这处副本是"同一概念两处存放"的合法例外，代价是改上界要改两处。
    /// </para>
    /// </remarks>
    public const long MaxTimerDelayMs = 2_147_483_647;

    /// <summary>把调用方给的可选预算落成实数：缺省用后端默认，最后夹到上界。</summary>
    /// <param name="requested">调用方的可选提示；给了就必须是正数。</param>
    /// <param name="fallback"><paramref name="requested"/> 缺席时用的后端默认。</param>
    /// <param name="max">结果被夹到的上界。</param>
    /// <param name="name">出错文案里的字段名（让调用方看得出是哪个输入坏了）。</param>
    /// <returns><c>min(requested ?? fallback, max)</c>。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="requested"/> 不是正数。</exception>
    /// <remarks>
    /// <para>
    /// <b>上界对"默认值"也生效。</b> 这是上游那句 <c>Math.min(requested ?? def, max)</c> 的关键一半：
    /// 一个配错了的后端默认值（900000）配上一个 600000 的上界，结果必须是 600000，而不是
    /// "因为调用方没给提示就放行"。写成 <c>requested is null ? def : Math.Min(requested, max)</c>
    /// 会让这条静默失效，而两种写法在"提示给了且在范围内"的输入上<b>结果完全相同</b>。
    /// </para>
    /// <para>
    /// ⚠️ 上游还拒 <c>NaN</c> 与 <c>Infinity</c>（`!Number.isFinite(x)`），这两格在本仓的
    /// <see cref="long"/> 上<b>不可表达</b>（同 `C288` 对 <c>defineTool</c> 的 `timeoutMs` 的处置）。
    /// 本仓能表达、也确实拒绝的是 <c>&lt;= 0</c>；上界判定在 <see cref="Deadline"/> 那一侧
    /// （不在这里），因为夹取本身已经有 <paramref name="max"/> 兜着，再判一次就是双闸门。
    /// </para>
    /// </remarks>
    public static long ClampTimeout(long? requested, long fallback, long max, string name = "timeoutMs")
    {
        ArgumentNullException.ThrowIfNull(name);
        if (requested is { } hint && hint <= 0)
        {
            throw new ArgumentOutOfRangeException(name, hint, $"{name} must be a positive finite number");
        }

        return Math.Min(requested ?? fallback, max);
    }

    /// <summary>造一条截止时间：预算耗尽或上游取消，先到的那一个中止它。</summary>
    /// <param name="upstream">调用方的取消；为 <see langword="null"/> 表示没有上游。</param>
    /// <param name="timeoutMs">预算（毫秒）；<c>&lt;= 0</c> 表示"不设超时"（不武装计时器）。</param>
    /// <param name="code">盖在超时原因上的能力自有码。</param>
    /// <param name="time">时间源；省略用 <see cref="TimeProvider.System"/>。</param>
    /// <returns>截止时间句柄；用完必须 <see cref="Deadline.Dispose"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> 为空。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeoutMs"/> 超过 <see cref="MaxTimerDelayMs"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b><c>&lt;= 0</c> 是"不设超时"的哨兵，而且它<b>不</b>造合成信号。</b> 没有计时器就没有要融合的
    /// 第二方：有上游就把上游原样交回去（<b>同一个实例</b>，不是包一层），没有上游就给一条永不中止的信号。
    /// 包一层在行为上几乎一样，但它会让"这条路径上没有计时器"变成不可观测——而这句话正是这一格的全部内容。
    /// </para>
    /// <para>
    /// <b>融合必须保留链接句柄。</b> 上游的 <c>AbortSignal.any</c> 对源是弱引用，本仓的
    /// <see cref="CancellationToken.Register(Action)"/> 是强引用（`C285`）。丢了句柄，每造一条死线
    /// 就在上游信号上留一个永不摘下的回调——一次会话里几千次工具调用就是几千个回调。
    /// </para>
    /// <para>
    /// <b>"先到的那个赢"由 <see cref="AbortController.Abort"/> 保证，不靠这里判。</b> 第二次
    /// <c>Abort</c> 在已有原因时什么都不做，于是"取消先到、计时器后响"留下的原因是取消，
    /// "计时器先到、取消后响"留下的是超时——这正好是 <see cref="TimeoutOf"/> 能分类的前提。
    /// </para>
    /// </remarks>
    public static Deadline Deadline(AbortSignal? upstream, long timeoutMs, string code, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(code);

        if (timeoutMs <= 0)
        {
            // 后台工作：只有上游，没有本方计时器。上游原样交回（同一个实例）。
            return new Deadline(upstream ?? new AbortController().Signal);
        }

        if (timeoutMs > MaxTimerDelayMs)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeoutMs),
                timeoutMs,
                $"deadline timeoutMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }

        var timer = new AbortController();
        var reason = new TimeoutReason(code, timeoutMs);
        var handle = (time ?? TimeProvider.System).CreateTimer(
            static state =>
            {
                var (controller, stamp) = ((AbortController, TimeoutReason))state!;
                _ = controller.Abort(stamp);
            },
            (timer, reason),
            TimeSpan.FromMilliseconds(timeoutMs),
            Timeout.InfiniteTimeSpan);

        if (upstream is null)
        {
            return new Deadline(timer.Signal, handle);
        }

        var link = AbortSignal.Any(upstream, timer.Signal);
        return new Deadline(link.Signal, handle, link);
    }

    /// <summary>从一条信号上回收超时原因；给了 <paramref name="code"/> 就只认精确匹配的那一个。</summary>
    /// <param name="signal">要读的信号；为 <see langword="null"/> 时恒为 <see langword="null"/>。</param>
    /// <param name="code">给了就只匹配这个码；不匹配时按"普通取消"处理。</param>
    /// <returns>匹配到的超时原因，否则 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>不匹配时报 <see langword="null"/> 而不是"最近的超时"。</b> 嵌套死线的判据正是靠这一格：
    /// 外层那条 <c>OUTER_TIMEOUT</c> 传到内层时，内层按自己的码去问必须问不到东西
    /// （于是走普通取消路径），不加码去问才拿得到它。
    /// </remarks>
    public static TimeoutReason? TimeoutOf(AbortSignal? signal, string? code = null) =>
        TimeoutOfReason(signal?.Reason, code);

    /// <summary>从一个"带原因的值"上回收超时原因（上游 <c>timeoutOf({ reason })</c> 那一半）。</summary>
    /// <param name="reason">中止原因本身（可以是任意值）。</param>
    /// <param name="code">给了就只匹配这个码。</param>
    /// <returns>匹配到的超时原因，否则 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>为什么要两个入口。</b> 上游一个函数同时收 <c>AbortSignal</c> 与任何 <c>{ reason }</c>
    /// 载体——鸭子类型让"信号"和"被 catch 到的异常"走同一条路。C# 没有鸭子类型，于是拆成
    /// 两个名字：读信号走 <see cref="TimeoutOf"/>，读一个已经被捕获的原因走这里。语义只有一份
    /// （本方法），前者只是 <c>signal.Reason</c> 的一层薄壳。
    /// </remarks>
    public static TimeoutReason? TimeoutOfReason(object? reason, string? code = null) =>
        reason is TimeoutReason timeout && (code is null || string.Equals(timeout.Code, code, StringComparison.Ordinal))
            ? timeout
            : null;
}
