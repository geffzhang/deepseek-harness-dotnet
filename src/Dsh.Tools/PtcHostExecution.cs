namespace Dsh.Tools;

using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>宿主侧拿到的一次真实受管子进程的接口（上游 <c>SubprocessHandle</c> 的编排面）。</summary>
/// <remarks>
/// <b>形状差：不持有真 OS 进程。</b> 上游由 <c>dsh-subprocess</c> 提供 <c>control</c> /
/// <c>stdout</c> / <c>stderr</c> 三条 pipe 与 <c>done</c> / <c>waitForExit</c>；本仓把它们收成
/// <see cref="IManagedProcessHandle"/> ＋ 控制传输 ＋ 两条原始字节事件，由宿主注入真实实现，
/// 判据用可脚本化的替身驱动同一套编排。
/// </remarks>
public interface IPtcHostProcess : IManagedProcessHandle
{
    /// <summary>控制帧传输；可缺席，由宿主执行门负责拒绝并清理进程（上游 <c>SubprocessHandle.control</c>）。</summary>
    IJsonChannelTransport? Control { get; }

    /// <summary>进程直接退出时的退出码；缺席时退出诊断不带 <c>(code)</c> 后缀。</summary>
    int? ExitCode => null;

    event Action<byte[]>? StdoutData;

    event Action<byte[]>? StderrData;
}

/// <summary>带沙箱 runner spawn 拒绝证据的执行期异常（上游 <c>Object.assign(new Error(...), {code, syscall, path})</c>）。</summary>
public sealed class PtcRunnerSpawnException(string message, RunnerSpawnError evidence) : Exception(message)
{
    public RunnerSpawnError Evidence { get; } = evidence;
}

/// <summary>一次宿主侧 PTC 程序执行的静态输入（上游 <c>NodePtcRuntime.execute</c> 的闭包输入）。</summary>
/// <param name="Config">已校验的节点配置（含输出、消息、在途调用与 grace 预算）。</param>
/// <param name="BootData">引导给子程序的 <c>{code, namespaces, maxOutputBytes}</c>。</param>
/// <param name="Bindings">已声明的宿主函数表，全局名 → 成员名 → 函数。</param>
/// <param name="Policy">已解析的文件策略；决定 <see cref="PtcRunSandbox.Mode"/> 与拒绝归因。</param>
/// <param name="Cwd">执行世界里的工作目录。</param>
/// <param name="TimeoutMs">已封顶的死线；<see langword="null"/> 表示无死线。</param>
/// <param name="Signal">调用方取消信号。</param>
/// <param name="DenialSignatures">受管启动器报告的拒绝签名（上游 <c>confined.denialSignatures</c>）。</param>
public sealed record PtcHostExecutionOptions(
    PtcNodeConfig Config,
    PtcJsonObject BootData,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> Bindings,
    SandboxExecutionPolicy Policy,
    string Cwd,
    double? TimeoutMs,
    AbortSignal? Signal,
    IReadOnlyList<string>? DenialSignatures = null,
    IReadOnlyList<RunnerFailureRule>? RunnerFailureRules = null,
    string? ConfinementRunner = null,
    SandboxEnforcement? Enforcement = null);

/// <summary>
/// 宿主侧一次 PTC 程序运行的完整编排（上游 <c>ptc-runtime-node/src/index.ts</c> 的
/// <c>NodePtcRuntime.execute</c>，把 §1122–§1128 六块组件接成一条真执行链）。
/// </summary>
/// <remarks>
/// <para>
/// <b>四层组件的分工：</b> <see cref="JsonChannel"/> 负责 4 字节长度前缀帧与写回执，
/// <see cref="PtcHostControl"/> 负责 ready→boot→log/done/call 状态机与外层输出账本，
/// <see cref="PtcProcessTermination"/> 负责终止与有界输出排空，
/// <see cref="PtcJsonWireCodec"/> 由 <see cref="PtcHostControl"/> 在解码宿主绑定参数时使用。
/// 启动参数与预算由 <see cref="PtcNodeConfig"/> 与 <see cref="PtcLaunch"/> 在上游给出，
/// 本方法只消费已经解析好的 <see cref="PtcHostExecutionOptions"/>。
/// </para>
/// <para>
/// <b>幂等收口与三条结算优先级：</b> <c>Finish</c> 先占住 settled 再停进程；进程清理失败或
/// 输出没干净排空都降级为 <c>worker-exit</c>，但程序自己报的失败优先保留；外层输出溢出
/// 由 <see cref="PtcHostControl"/> 的账本裁定并压过一切。超时与取消分别落 <c>timeout</c> /
/// <c>abort</c>，共用同一条 <see cref="AbortSignal"/> 通道。
/// </para>
/// <para>
/// <b>形状差：</b> 本仓不内嵌 TypeScript 剥离器（<c>stripTypeScriptTypes</c> 由调用方预处理进
/// <see cref="PtcHostExecutionOptions.BootData"/>）；也不持有真实 <c>run_code</c> 的
/// <c>ConfinedArgv</c> 拒绝规则表与退出码分类，拒绝签名通过
/// <see cref="PtcHostExecutionOptions.DenialSignatures"/> 注入。stdout/stderr 与 <c>log</c>
/// 帧共用同一份 <see cref="OutputLedger"/>，但溢出时不含触发溢出的那条日志的截断前缀
/// （上游 <c>overflowResult = output.limit([...logs, text])</c>）。
/// </para>
/// </remarks>
public static class PtcHostExecution
{
    /// <summary>驱动一次运行并返回结论；程序失败与底座失败都在 <see cref="PtcRunResult.Error"/> 里。</summary>
    /// <param name="options">静态输入。</param>
    /// <param name="spawn">启动受管子进程；其取消令牌随本次运行的中止信号联动。</param>
    /// <param name="delay">wall timer 计时接缝；缺省带可取消令牌的 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>。</param>
    /// <param name="afterExitFrames">进程退出通知与控制帧续体之间的让路接缝（上游 <c>setImmediate</c>）。</param>
    /// <param name="deadlineDelay">可观察结算取消的 wall timer 接缝；缺省退回 <paramref name="delay"/> 或 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>。</param>
    public static async Task<PtcRunResult> RunAsync(
        PtcHostExecutionOptions options,
        Func<PtcHostExecutionOptions, CancellationToken, Task<IPtcHostProcess>> spawn,
        Func<TimeSpan, Task>? delay = null,
        Func<Task>? afterExitFrames = null,
        Func<TimeSpan, CancellationToken, Task>? deadlineDelay = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(spawn);

        using var deadlineCts = new CancellationTokenSource();
        var controller = new AbortController();
        using var linked = options.Signal is null
            ? default
            : AbortSignal.Any(controller.Signal, options.Signal);
        var signal = options.Signal is null ? controller.Signal : linked.Signal;

        // 上游 AsyncLocalStorage 语义：控制帧可能由外部控制流在别的上下文送达，
        // 绑定函数仍须看到发起本次运行时的调用方上下文（host-failures.spec.ts:539）。
        var caller = ExecutionContext.Capture();
        var completion = new TaskCompletionSource<PtcRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sandbox = new PtcRunSandbox(options.Policy.Mode, false, options.Enforcement);
        var clock = delay ?? (span => Task.Delay(span));
        var yieldFrames = afterExitFrames ?? (() => Task.Run(() => { }));
        var maxMessageBytes = checked((int)options.Config.MaxMessageBytes);
        var maxOutputBytes = checked((int)options.Config.MaxOutputBytes);

        var timedOut = false;
        var settled = false;
        IPtcHostProcess? handle = null;
        JsonChannel? channel = null;
        PtcHostControl? control = null;
        PtcNativeOutput? nativeOutput = null;
        string StderrTail() => nativeOutput?.Stderr ?? string.Empty;
        Task<bool>? stopping = null;

        PtcHostControl CreateControl(Func<PtcJsonValue, Task> send)
        {
            var created = new PtcHostControl(
                new PtcHostControlOptions(
                    options.BootData,
                    options.Bindings,
                    checked((int)options.Config.MaxPendingCalls),
                    maxMessageBytes,
                    maxOutputBytes,
                    () => Finish(control?.Result?.Failure)),
                message => send(EncodeWireFrame(message)));
            control = created;
            return created;
        }

        void ProtocolFailure(string message) =>
            Finish(new PtcRunFailure(PtcFailureKind.Protocol, message));

        void FailFromProcessError(Exception error)
        {
            object spawnError = error is PtcRunnerSpawnException bridge ? bridge.Evidence : error;
            var runnerFailure = options.ConfinementRunner is { Length: > 0 } runner &&
                SandboxDiagnostics.IsRunnerSpawnFailure(spawnError, runner, options.Cwd);
            Finish(new PtcRunFailure(
                error is SandboxUnavailableError || runnerFailure
                    ? PtcFailureKind.SandboxUnavailable
                    : PtcFailureKind.WorkerExit,
                MessageOf(error)));
        }

        void ProcessFinished(int? exitCode = null)
        {
            if (settled) return;
            var tail = StderrTail();
            if (options.RunnerFailureRules is { Count: > 0 } rules &&
                SandboxDiagnostics.ClassifyRunnerFailure(exitCode, tail, rules) is { } fatal)
            {
                Finish(new PtcRunFailure(PtcFailureKind.SandboxUnavailable, fatal.Detail));
                return;
            }

            var code = exitCode is { } value ? $" ({value})" : string.Empty;
            var suffix = tail.Length > 0 ? $": {tail}" : string.Empty;
            Finish(new PtcRunFailure(PtcFailureKind.WorkerExit,
                $"Node process exited before completing{code}{suffix}"));
        }

        Task<bool> StopAsync()
        {
            if (stopping is not null) return stopping;
            var cleanup = handle is null
                ? Task.FromResult(true)
                : PtcProcessTermination.TerminateProcessAsync(handle,
                    TimeSpan.FromMilliseconds(options.Config.GraceMs), clock);
            stopping = SettleStopAsync(cleanup);
            return stopping;
        }

        async Task<bool> SettleStopAsync(Task<bool> cleanup)
        {
            try
            {
                return await cleanup.ConfigureAwait(false);
            }
            catch
            {
                stopping = null;
                throw;
            }
        }

        void Finish(PtcRunFailure? failure = null)
        {
            if (settled) return;
            settled = true;
            // 上游 index.ts:165 的 clearTimeout(wallTimer)：结算即取消死线计时器，不再挂起计时任务。
            deadlineCts.Cancel();
            // 原始 stdout/stderr 监听保留到终止排空收口后再摘除：排空期间到达的字节仍进入输出账本，
            // 由 CompleteAsync 的 RecalculateResult 纳入最终结果（上游 finish 先 await stop() 再定稿）。
            channel?.Close();
            _ = CompleteAsync(failure);
        }

        async Task CompleteAsync(PtcRunFailure? failure)
        {
            try
            {
                var drained = await StopAsync().ConfigureAwait(false);
                if (!drained && failure is null)
                {
                    failure = new PtcRunFailure(PtcFailureKind.WorkerExit,
                        "Node process output did not close cleanly");
                }
            }
            catch (Exception error)
            {
                failure = new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"managed process cleanup failed: {MessageOf(error)}");
            }

            control?.RecalculateResult(failure);
            var report = control?.Result;
            var reported = report?.OutputOverflow == true ? report.Failure : failure ?? report?.Failure;
            // 与上游 index.ts:276-280 及持久侧 Kernel.run 一致：沙箱不可用是底座结论，
            // 不是程序被文件策略拒绝，不能由 denialSignatures 反推 Denied=true。
            // 上游 index.ts:294-297 在 done.error 到达时即按程序失败消息写定 sandbox.denied；
            // outputOverflow 只改写最终结果，因此优先按程序终帧的原始失败归因，避免溢出折叠丢失 Denied。
            var attribution = control?.TerminalFailure ?? reported;
            if (reported?.Kind != PtcFailureKind.SandboxUnavailable &&
                attribution?.Kind != PtcFailureKind.SandboxUnavailable &&
                options.DenialSignatures is { Count: > 0 } signatures &&
                attribution?.Message is { Length: > 0 } text &&
                signatures.Any(signature => text.Contains(signature, StringComparison.OrdinalIgnoreCase)))
            {
                sandbox = sandbox with { Denied = true };
            }

            PtcRunResult outcome;
            if (report?.OutputOverflow == true)
            {
                outcome = new PtcRunResult(report.Logs, Error: report.Failure);
            }
            else if (failure is not null)
            {
                outcome = new PtcRunResult(report?.Logs ?? [], Error: failure);
            }
            else if (report is not null)
            {
                outcome = new PtcRunResult(report.Logs, ReportValue(report), null, report.Failure, report.ValuePresent);
            }
            else
            {
                outcome = new PtcRunResult([], Error: null);
            }

            nativeOutput?.Dispose();
            nativeOutput = null;
            completion.TrySetResult(outcome with { Sandbox = sandbox });
        }

        void OnAbort()
        {
            Finish(timedOut
                ? new PtcRunFailure(PtcFailureKind.Timeout,
                    $"execution deadline reached ({options.TimeoutMs}ms)")
                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason)));
        }

        if (options.TimeoutMs is { } deadlineMs)
        {
            var span = TimeSpan.FromMilliseconds(deadlineMs);
            var wallTimer = deadlineDelay is not null
                ? deadlineDelay(span, deadlineCts.Token)
                : delay is null
                    ? Task.Delay(span, deadlineCts.Token)
                    : clock(span);
            _ = WatchDeadlineAsync(wallTimer);
        }

        using var abortRegistration = signal.Token.Register(OnAbort);

        async Task WatchDeadlineAsync(Task timer)
        {
            try
            {
                await timer.ConfigureAwait(false);
                if (settled) return;
                timedOut = true;
                controller.Abort("execution deadline reached");
            }
            catch
            {
                // 计时器取消不改写信号或已结算的结果。
            }
        }

        try
        {
            if (settled) return await completion.Task.ConfigureAwait(false);

            var launched = await spawn(options, signal.Token).ConfigureAwait(false);
            handle = launched;
            if (settled) return await completion.Task.ConfigureAwait(false);

            // 上游 index.ts:233：provider 必须交付所请求的控制与输出管道；
            // 缺失时仍须走 Finish 清理已分配的进程（terminate + waitForExit）。
            var controlTransport = launched.Control;
            if (controlTransport is null || launched.Stdout is null || launched.Stderr is null)
            {
                Finish(new PtcRunFailure(PtcFailureKind.WorkerExit,
                    "subprocess provider did not supply the requested control and output pipes"));
                return await completion.Task.ConfigureAwait(false);
            }

            var controllerForChannel = CreateControl(message => channel!.SendAsync(message));
            channel = new JsonChannel(
                controlTransport,
                maxMessageBytes,
                (raw, bytes) =>
                {
                    var frame = DecodeWireFrame(raw);
                    if (caller is null)
                    {
                        controllerForChannel.HandleFrame(frame, bytes);
                        return;
                    }

                    // 在发起运行时的调用方上下文里派发，绑定回调继承调用方 AsyncLocal。
                    ExecutionContext.Run(caller, _ => controllerForChannel.HandleFrame(frame, bytes), null);
                },
                (error, kind) =>
                {
                    // 先让状态机定稿并保留已接纳日志（上游 finish() 独立持有 logs）。
                    controllerForChannel.ChannelFailure(error, kind);
                    if (kind == JsonChannelFailureKind.Protocol)
                    {
                        ProtocolFailure(error.Message);
                    }
                    else if (controllerForChannel.Ready)
                    {
                        Finish(new PtcRunFailure(PtcFailureKind.WorkerExit, error.Message));
                    }
                    else
                    {
                        _ = ObserveEarlyFailureAsync(launched.Done);
                    }

                    async Task ObserveEarlyFailureAsync(Task done)
                    {
                        try
                        {
                            await done.ConfigureAwait(false);
                            ProcessFinished(launched.ExitCode);
                        }
                        catch (Exception error)
                        {
                            Finish(new PtcRunFailure(PtcFailureKind.WorkerExit, MessageOf(error)));
                        }
                    }
                });
            controlTransport.Attach(channel);

            nativeOutput = new PtcNativeOutput(launched, new PtcNativeOutputOptions(
                maxOutputBytes,
                controllerForChannel.Admit,
                error => Finish(new PtcRunFailure(PtcFailureKind.WorkerExit, MessageOf(error)))));

            _ = ObserveExitAsync(launched);
            async Task ObserveExitAsync(IPtcHostProcess process)
            {
                try
                {
                    await process.Done.ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    FailFromProcessError(error);
                    return;
                }

                try
                {
                    await yieldFrames().ConfigureAwait(false);
                }
                catch
                {
                    // 让路失败不改变退出分类。
                }

                ProcessFinished(process.ExitCode);
            }
        }
        catch (Exception error)
        {
            FailFromProcessError(error);
        }

        return await completion.Task.ConfigureAwait(false);
    }

    /// <summary>把程序侧扁平前序 wire 的 <c>done.value</c> / <c>call.args</c> 解码为宿主侧无损 JSON。</summary>
    internal static PtcJsonValue DecodeWireFrame(PtcJsonValue raw)
    {
        if (raw is not PtcJsonObject obj ||
            !obj.Entries.TryGetValue("type", out var kind) ||
            kind is not PtcJsonString type)
        {
            return raw;
        }

        var key = type.Value switch
        {
            "done" => "value",
            "call" => "args",
            _ => null,
        };
        if (key is null || !obj.Entries.TryGetValue(key, out var wire)) return raw;

        var tokens = wire is PtcJsonArray array ? array.Items : null;
        var decoded = tokens is null ? null : PtcJsonWireCodec.DecodeTokens(tokens);
        var entries = new Dictionary<string, PtcJsonValue>(obj.Entries, StringComparer.Ordinal)
        {
            // 非法 wire 落成 PtcJsonUndefined：由 PtcHostControl 判 invalid-output / protocol 失败。
            [key] = decoded ?? new PtcJsonUndefined(),
        };
        return new PtcJsonObject(entries);
    }

    /// <summary>宿主回复里的绑定值按 wire 协议编成扁平前序 token 数组。</summary>
    internal static PtcJsonValue EncodeWireFrame(PtcJsonValue message)
    {
        if (message is not PtcJsonObject obj ||
            !obj.Entries.TryGetValue("type", out var kind) ||
            kind is not PtcJsonString { Value: "reply" } ||
            !obj.Entries.TryGetValue("value", out var value))
        {
            return message;
        }

        var entries = new Dictionary<string, PtcJsonValue>(obj.Entries, StringComparer.Ordinal)
        {
            ["value"] = new PtcJsonArray(PtcJsonWireCodec.Encode(value).ToArray()),
        };
        return new PtcJsonObject(entries);
    }

    private static JsonNode? ReportValue(PtcHostControlResult report) =>
        report.Value is { } value ? JsonNode.Parse(PtcJsonValueBytes.Serialize(value)) : null;

    internal static string MessageOf(object? error) => error switch
    {
        null => "unknown error",
        Exception exception => exception.Message,
        _ => error.ToString() ?? "unknown error",
    };
}
