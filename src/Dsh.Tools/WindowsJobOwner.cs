namespace Dsh.Tools;

/// <summary>
/// Windows Job runner 进程的<strong>窄面</strong>：owner 真正会碰到的三个成员
/// （上游 <c>RunnerProcess</c> 的 <c>connected</c>／<c>send</c>／<c>kill</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是这个形状，而不是把整个 <c>ChildProcess</c> 事件面抽象进来。</b>
/// <see cref="WindowsJobOwner"/> 只做三件事：问连没连、发一条终止消息、同步强杀。
/// 它<strong>不</strong>订阅 <c>message</c>／<c>spawn</c>／<c>exit</c>／<c>disconnect</c>——
/// 那些是 <c>launchWindowsJob</c> 的编排职责（留后，见差异 <c>C374</c>）。
/// 把 seam 收到这三个成员，恰好落在真实调用点天然存在的东西上：任何 runner 进程
/// 都有「连没连／发消息／杀进程」这三件事，所以这个抽象<strong>不是为测试后开</strong>，
/// 而是既有类型的自然子集。这也正是 <c>C374</c> 的 decision 为 <c>IChildProcessEvents</c>
/// 设下的前置条件（「先证明那个抽象在真实调用点上也自然」）在这个更窄的面上成立。
/// </para>
/// <para>
/// <b>回调的形状。</b> 上游 <c>send(message, callback)</c> 的 callback 收 <c>Error | null</c>：
/// <see langword="null"/> 是投递成功，非 null 是投递失败。本仓用
/// <see cref="Action{T}"/> 的 <see cref="Exception"/> 参数承载同一个三态：
/// <see langword="null"/> 成功、实例失败。抛异常则是<strong>另一条</strong>路径
/// （<c>send</c> 本身同步抛），由调用点自己的 <c>try/catch</c> 兜。
/// </para>
/// </remarks>
public interface IWindowsJobRunner
{
    /// <summary>IPC 通道还连着吗（上游 <c>runner.connected</c>）。</summary>
    bool Connected { get; }

    /// <summary>投递一条消息（上游 <c>runner.send(message, callback)</c>）。</summary>
    /// <param name="message">消息体（终止时是 <c>{ type: 'terminate' }</c>）。</param>
    /// <param name="callback">投递结果：<see langword="null"/> 成功，否则失败。</param>
    void Send(object message, Action<Exception?> callback);

    /// <summary>同步发一个信号（上游 <c>runner.kill(signal)</c>）。</summary>
    /// <param name="signal">信号名（宿主退出固定 <c>SIGKILL</c>）。</param>
    void Kill(string signal);
}

/// <summary>
/// Windows Job runner 的持有者（上游 <c>WindowsJobOwner</c>）：管取消原因的闩、
/// 终止投递的闩、启动失败的还原，以及宿主退出时的同步强杀。
/// </summary>
/// <remarks>
/// <para>
/// <b>七条语义，一条都不能少。</b> ① <c>signal</c> 的取消原因<strong>只记第一次</strong>
/// （先到先得，后到的 <c>SIGKILL</c> 不能盖掉真正的取消理由）；② 终止<strong>只投递一次</strong>
/// （重复 <c>signal</c> 不会发第二条 <c>terminate</c>）；③ 断连后 <c>signal</c> 早返回，不发也不抛；
/// ④ 投递失败（回调非 null 或 <c>send</c> 同步抛）要 <c>failInfrastructure</c> <strong>再</strong>
/// <c>terminateForHostExit</c>；⑤ <c>terminateForHostExit</c> 同步 <c>SIGKILL</c> 且<strong>吞掉失败</strong>
/// ——宿主退出还要继续处理别的 runner；⑥ 结果<strong>已经拿到</strong>之后，投递回调的失败
/// <strong>不再</strong>算基础设施故障（race 已落地的结果不该被迟到的一封回执推翻）；
/// ⑦ <c>mapStartFailure</c> 把「启动被取消」还原成调用方当初给的原始 reason——
/// 那个 reason 可能是任意对象，也可能是 <see langword="null"/>，所以<strong>必须用单独的 bool
/// 记「记过没有」</strong>，不能拿 reason 是不是 null 来判断。
/// </para>
/// <para>
/// <b>为什么取消 reason 是 <see cref="object"/> 而不是强类型。</b> 上游签名是
/// <c>cancellationReason?: unknown</c>，判据里传的是 <c>new Error('first')</c>／<c>null</c>／
/// 不传三种。强类型会在 <see langword="null"/> 与「没传」之间做选择而丢掉其中一态；
/// <see cref="object"/> ＋ 独立 bool 才能把「没记过／记过 null／记过某对象」三态分开。
/// </para>
/// <para>
/// <b><see cref="WaitForExitAsync"/> 的异常不在这里吞。</b> 上游 <c>waitForExit</c> 就是
/// <c>await this.exited</c>；构造里那句 <c>void this.exited.catch(() =&gt; {})</c> 只是为了
/// 让「没人 await 时的 rejection」不变成未处理拒绝，<strong>不改变</strong> await 的结果。
/// 本仓在构造里挂一个只观察和吞掉的延续，语义相同。
/// </para>
/// </remarks>
public sealed class WindowsJobOwner
{
    private readonly IWindowsJobRunner _runner;
    private readonly Task _exited;
    private readonly Func<WindowsDirectResultKind?> _directResultType;
    private readonly Action<Exception> _failInfrastructure;

    private object? _cancellationReason;
    private bool _cancellationReasonSet;
    private bool _terminationSent;

    /// <summary>
    /// 造一个 owner。
    /// </summary>
    /// <param name="runner">runner 进程的窄面。</param>
    /// <param name="exited">runner 的 <c>exit</c> 通知。</param>
    /// <param name="directResultType">当前拿到的直接结果类型（<see langword="null"/> 表示还没有）。</param>
    /// <param name="failInfrastructure">基础设施故障的上报回调。</param>
    public WindowsJobOwner(
        IWindowsJobRunner runner,
        Task exited,
        Func<WindowsDirectResultKind?> directResultType,
        Action<Exception> failInfrastructure)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(exited);
        ArgumentNullException.ThrowIfNull(directResultType);
        ArgumentNullException.ThrowIfNull(failInfrastructure);

        _runner = runner;
        _exited = exited;
        _directResultType = directResultType;
        _failInfrastructure = failInfrastructure;

        // 上游 void this.exited.catch(() => {})：只压掉「无人 await」的未处理拒绝，
        // 不吞掉真正 await 时抛出的那个。ContinueWith 的 OnlyOnFaulted 延续自己观察异常。
        _ = exited.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>记过取消原因了吗（上游 <c>cancellationReasonSet</c>）。</summary>
    internal bool CancellationReasonSet => _cancellationReasonSet;

    /// <summary>第一次记下的取消原因（上游 <c>cancellationReason</c>）。</summary>
    internal object? CancellationReason => _cancellationReason;

    /// <summary>终止投递过了吗（上游 <c>terminationSent</c>）。</summary>
    internal bool TerminationSent => _terminationSent;

    /// <summary>
    /// 请求终止（上游 <c>signal</c>）。<paramref name="signal"/> 本身不参与分派——
    /// 终止消息固定是 <c>{ type: 'terminate' }</c>，信号名只在宿主退出那一路用。
    /// </summary>
    /// <param name="signal">调用方给的信号名（保留在上游签名里）。</param>
    /// <param name="cancellationReason">取消原因；只有<strong>第一次</strong>调用会记下它。</param>
    public void Signal(string signal, object? cancellationReason = null)
    {
        _ = signal;

        if (!_cancellationReasonSet)
        {
            _cancellationReason = cancellationReason;
            _cancellationReasonSet = true;
        }

        if (_terminationSent || !_runner.Connected)
        {
            return;
        }

        _terminationSent = true;
        try
        {
            _runner.Send(
                WindowsJobMessages.Terminate,
                error =>
                {
                    if (error is null || _directResultType() is not null)
                    {
                        return;
                    }

                    _failInfrastructure(error);
                    TerminateForHostExit();
                });
        }
        catch (Exception error)
        {
            _failInfrastructure(error);
            TerminateForHostExit();
        }
    }

    /// <summary>
    /// 把「启动被取消」还原成调用方当初给的原始 reason（上游 <c>mapStartFailure</c>）。
    /// </summary>
    /// <param name="failure">原本要报的失败。</param>
    /// <param name="serialized">runner 发回来的有界错误字段。</param>
    /// <returns>
    /// 记过取消原因 <strong>且</strong> 这个错误恰好是「启动被取消」时，返回原始 reason
    /// （可能是 <see langword="null"/>）；否则原样返回 <paramref name="failure"/>。
    /// </returns>
    public object? MapStartFailure(object? failure, SerializedRunnerError serialized)
    {
        ArgumentNullException.ThrowIfNull(serialized);

        return _cancellationReasonSet && IsWindowsStartCancellationError(serialized)
            ? _cancellationReason
            : failure;
    }

    /// <summary>等 runner 的 <c>exit</c> 通知（上游 <c>waitForExit</c>）。</summary>
    /// <returns>runner 退出完成时完成；异常照原样冒出去。</returns>
    public Task WaitForExitAsync() => _exited;

    /// <summary>
    /// 宿主退出时的同步强杀（上游 <c>terminateForHostExit</c>）。
    /// </summary>
    /// <remarks>
    /// <b>失败必须吞掉。</b> 宿主正在退出，还有别的 runner 要处理；一个 kill 失败
    /// 不能中断整轮清理。这与 <see cref="Signal"/> 里投递失败要上报恰好相反——
    /// 那是一次操作的失败，这是退出清理的一部分。
    /// </remarks>
    public void TerminateForHostExit()
    {
        try
        {
            _runner.Kill("SIGKILL");
        }
        catch (Exception)
        {
            // Host exit continues with other live runners.
        }
    }

    /// <summary>
    /// 判断一条有界错误是否恰好是「启动被取消」（上游 <c>isWindowsStartCancellationError</c>）。
    /// </summary>
    /// <remarks>
    /// <b>三个可选字段必须全部缺席。</b> 上游逐位比 <c>undefined</c>：只要带了 <c>code</c>
    /// （哪怕值是空串）就不是这一族。这是防止把用户自己的 <c>ENOENT</c> 误还原成取消 reason。
    /// </remarks>
    internal static bool IsWindowsStartCancellationError(SerializedRunnerError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error.Name == "Error"
            && error.Message == "subprocess target start was cancelled"
            && error.Code is null
            && error.Syscall is null
            && error.Path is null;
    }
}

/// <summary>直接结果的两支（上游 <c>WindowsRunnerResult['type']</c>）。</summary>
public enum WindowsDirectResultKind
{
    /// <summary>目标进程退出（<c>target-exit</c>）。</summary>
    TargetExit,

    /// <summary>启动失败（<c>error</c>）。</summary>
    Error,
}

/// <summary>父侧发给 runner 的消息体（上游 <c>WindowsTerminateRequest</c>）。</summary>
internal static class WindowsJobMessages
{
    /// <summary>唯一一条终止消息。</summary>
    internal static readonly object Terminate = new TerminateMessage();

    private sealed record TerminateMessage;
}
