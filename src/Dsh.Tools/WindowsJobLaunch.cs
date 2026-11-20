using System.Globalization;

namespace Dsh.Tools;

/// <summary>
/// 经 runner 启动一个目标进程并把它接管起来（上游
/// <c>subprocess-local/src/windows-job.ts</c> 的 <c>launchWindowsJob</c> 的<strong>编排</strong>半边）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落<strong>事件编排</strong>，不落「怎么起进程」。</b> 上游这函数还负责
/// <c>spawn(command, [...prefix, '--', ...spec.argv], options)</c> 与 fd 4–7 的
/// <c>stdio</c> 数组——那些要真 <c>spawn</c>，属装配层的事，本仓由调用方给一个
/// <see cref="IWindowsJobProcess"/>。这里落的是**拿到那个进程之后的全部状态机**。
/// </para>
/// <para>
/// <b>⚠️ 三态结算是最容易写错的地方，逐条钉住：</b>
/// </para>
/// <list type="number">
/// <item><description>
/// <b>正常退出（<c>exit 0</c> 且无信号）＋ 已有直接结果</b> ⇒ 托管范围结算成功。
/// </description></item>
/// <item><description>
/// <b>正常退出但还没有直接结果</b> ⇒ <strong>先不结算</strong>，等 IPC。上游注释写明：
/// 私有 IPC 的直接结果可能**晚于**进程退出通知到达。
/// </description></item>
/// <item><description>
/// <b>正常退出、没直接结果、但 IPC 已断</b> ⇒ 失败——通道关了还没结果，说明 runner 没来得及报。
/// </description></item>
/// <item><description>
/// <b>非零退出 / 有信号 / 连退出码都没有</b> ⇒ 失败，且错误消息要把三种情形**分别写清**
/// （<c>signal SIGKILL</c>／<c>exit code 127</c>／<c>without an exit status</c>）。
/// </description></item>
/// </list>
/// <para>
/// <b>⚠️ <c>spawn</c> 之前收到的 <c>error</c> 与之后的不同。</b> 之前：那是「根本没起来」，
/// 所以 <c>direct</c> 直接拒、<c>rangeExit</c> 直接结算（没有范围要等）。之后：那是运行期故障，
/// 两条都拒。
/// </para>
/// </remarks>
public static class WindowsJobLaunch
{
    /// <summary>启动一条 Windows Job runner 并装配它的生命周期。</summary>
    /// <param name="process">runner 进程的事件面。</param>
    /// <param name="spec">目标启动请求（只读 <c>Cwd</c>／<c>StdioControl</c>／<c>StdinIsIgnore</c>）。</param>
    /// <param name="targetEnvironment">校验过的完整目标环境。</param>
    /// <returns>装配好的启动结果。</returns>
    /// <exception cref="ArgumentNullException">任一引用参数为 <see langword="null"/>。</exception>
    public static WindowsJobLaunchResult Launch(
        IWindowsJobProcess process,
        WindowsJobLaunchSpec spec,
        IReadOnlyDictionary<string, string> targetEnvironment)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(targetEnvironment);

        var direct = new TaskCompletionSource<SubprocessOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rangeExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        WindowsDirectResultKind? directResultType = null;
        var runnerSpawned = false;
        (int? ExitCode, string? Signal)? runnerExit = null;
        var ipcDisconnected = false;

        void FailInfrastructure(Exception error)
        {
            _ = direct.TrySetException(error);
            _ = rangeExit.TrySetException(error);
        }

        void SettleRange()
        {
            if (!runnerSpawned || runnerExit is not { } exit)
            {
                return;
            }

            if (exit.ExitCode == 0 && exit.Signal is null)
            {
                if (directResultType is not null)
                {
                    _ = rangeExit.TrySetResult();
                    return;
                }

                // 私有 IPC 结果可能晚于进程退出通知到达。
                if (!ipcDisconnected)
                {
                    return;
                }
            }

            var status = exit.Signal is not null
                ? "signal " + exit.Signal
                : exit.ExitCode is null
                    ? "without an exit status"
                    : "exit code " + exit.ExitCode.Value.ToString(CultureInfo.InvariantCulture);

            FailInfrastructure(new IOException(
                "subprocess-local: Windows Job runner exited with " + status
                + " before proving its managed range empty"));
        }

        var owner = new WindowsJobOwner(
            process,
            rangeExit.Task,
            () => directResultType,
            FailInfrastructure);

        process.OnMessage(value =>
        {
            if (directResultType is not null)
            {
                FailInfrastructure(new IOException(
                    "subprocess-local: Windows runner emitted more than one direct result"));
                owner.TerminateForHostExit();
                return;
            }

            WindowsRunnerResult result;
            try
            {
                result = RunnerProtocol.ParseWindowsRunnerResult(value as System.Text.Json.Nodes.JsonNode);
            }
            catch (Exception error)
            {
                FailInfrastructure(error);
                owner.TerminateForHostExit();
                return;
            }

            directResultType = result is WindowsRunnerResult.TargetExit
                ? WindowsDirectResultKind.TargetExit
                : WindowsDirectResultKind.Error;

            if (result is WindowsRunnerResult.TargetExit exit)
            {
                _ = direct.TrySetResult(new SubprocessOutcome(exit.ExitCode, null));
            }
            else if (result is WindowsRunnerResult.Failure failure)
            {
                _ = direct.TrySetException(
                    owner.MapStartFailure(
                        RunnerProtocol.DeserializeRunnerError(failure.Error),
                        failure.Error) as Exception
                    ?? new IOException("subprocess-local: the runner reported a start failure"));
            }

            SettleRange();
        });

        process.OnSpawn(() =>
        {
            runnerSpawned = true;
            try
            {
                var start = new WindowsStartRequest(spec.Cwd, targetEnvironment, spec.StdioControl ? "pipe" : null);

                process.Send(start, error =>
                {
                    if (error is null)
                    {
                        return;
                    }

                    FailInfrastructure(error);
                    owner.TerminateForHostExit();
                });
            }
            catch (Exception error)
            {
                FailInfrastructure(error);
                owner.TerminateForHostExit();
            }
        });

        process.OnError(error =>
        {
            if (!runnerSpawned)
            {
                // 根本没起来：没有范围要等。
                _ = direct.TrySetException(error);
                _ = rangeExit.TrySetResult();
                return;
            }

            FailInfrastructure(error);
        });

        process.OnExit((exitCode, signal) =>
        {
            runnerExit = (exitCode, signal);
            SettleRange();
        });

        process.OnDisconnect(() =>
        {
            ipcDisconnected = true;
            SettleRange();
        });

        return new WindowsJobLaunchResult(
            Stdin: spec.StdinIsIgnore ? null : process.GetStdio(4),
            Stdout: process.GetStdio(5),
            Stderr: process.GetStdio(6),
            Direct: direct.Task,
            Owner: owner);
    }
}

/// <summary>一次 Windows Job 启动里编排会读的那几个字段（上游 <c>SubprocessSpawnSpec</c> 的子集）。</summary>
/// <param name="Cwd">目标工作目录。</param>
/// <param name="StdinIsIgnore">目标的 stdin 是不是 <c>ignore</c>。</param>
/// <param name="StdioControl">是否请求了控制通道。</param>
public sealed record WindowsJobLaunchSpec(
    string Cwd,
    bool StdinIsIgnore,
    bool StdioControl = false);

/// <summary>一次 Windows Job 启动的产物（上游那个 <c>ManagedProcessLaunch</c>）。</summary>
/// <param name="Stdin">目标的 stdin 句柄；<c>ignore</c> 时是 <see langword="null"/>。</param>
/// <param name="Stdout">目标 stdout 的句柄。</param>
/// <param name="Stderr">目标 stderr 的句柄。</param>
/// <param name="Direct">直接结果：目标退出码，或一次启动失败。</param>
/// <param name="Owner">托管范围的持有者。</param>
public sealed record WindowsJobLaunchResult(
    object? Stdin,
    object? Stdout,
    object? Stderr,
    Task<SubprocessOutcome> Direct,
    WindowsJobOwner Owner);

/// <summary>一次目标退出的结果（上游 <c>SubprocessOutcome</c> 的最小形状）。</summary>
/// <param name="ExitCode">退出码。</param>
/// <param name="Signal">终止信号；正常退出时是 <see langword="null"/>。</param>
public readonly record struct SubprocessOutcome(long ExitCode, string? Signal);
