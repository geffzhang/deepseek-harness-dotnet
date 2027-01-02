namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Sdk.Client;
using Dsh.Session;

/// <summary>
/// Codex app-server 外部子代理的真子进程执行体（上游 <c>subagent-codex/src/run.ts</c> 的
/// <c>startCodexRun</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这条链已经贯通。</b> 从 <see cref="CodexSubagentProvider.StartAsync"/> 拿到
/// <see cref="CodexRunSpec"/> 起：spawn 真 app-server 子进程 → <c>initialize</c> /
/// <c>initialized</c> 握手 → 瞬时 <c>thread/start</c> → <c>turn/start</c> → 等待
/// <c>turn/completed</c>（期间无人值守应答五类审批与收集 <c>item/completed</c> 文本）→
/// 终局分类与固定安全诊断 → <c>turn/interrupt</c> 远端取消＋stdin EOF→信号→强杀拆卸。
/// </para>
/// <para>
/// <b>安全文案只由结构化事实合成。</b> 原始异常、stderr 与子进程路径只经
/// <see cref="CodexRunSpec.OnError"/> 传给宿主，模型可见诊断一律由
/// <see cref="CodexSubagentOutcome"/> 合成；<c>settleRunResult</c>「永不 reject」契约由
/// <see cref="SettleAsync"/> 兑现。
/// </para>
/// </remarks>
public static class CodexSubagentRunDriver
{
    private const string AbortBeforeStart = "subagent request was aborted before the Codex app-server started";
    private const string AbortBeforePublication = "subagent-codex: request was aborted before run publication";
    private const long StartupTimeoutMs = 30_000;

    /// <summary>把一次启动规格解析成确定的子进程启动参数（真部署入口）。</summary>
    public static SdkRuntimeLaunch ResolveLaunch(CodexRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Env) env[key] = value;
        return new SdkRuntimeLaunch(
            Command: spec.Command,
            Args: spec.Args,
            WorkingDirectory: spec.Cwd,
            Environment: () => env,
            Description: $"Codex app-server \"{spec.Command}\"",
            InitializeTimeoutMs: StartupTimeoutMs,
            RequestTimeoutMs: null,
            ShutdownTimeoutMs: null,
            DisposeEofGraceMs: (long)spec.DisposeEofGraceMs,
            DisposeGraceMs: (long)spec.DisposeGraceMs);
    }

    /// <summary>生产进程工厂：真 <see cref="System.Diagnostics.Process"/> + 真 stdio。</summary>
    public static ISdkRuntimeProcessFactory CreateProductionFactory() => new SystemSdkRuntimeProcessFactory();

    /// <summary>单参数入口：直接作为 <see cref="CodexSubagentProvider"/> 的默认启动接缝。</summary>
    public static Task<SubagentRun> StartAsync(CodexRunSpec spec) => StartAsync(spec, null);

    /// <summary>
    /// 启动并发布一个 Codex app-server 子进程运行；握手与瞬时线程创建成功之后才返回句柄，
    /// 失败时先收干净进程再抛安全事实。
    /// </summary>
    public static async Task<SubagentRun> StartAsync(
        CodexRunSpec spec,
        ISdkRuntimeProcessFactory? processFactory = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var texts = TextTask(spec.Request?.Prompt ?? []);
        var cancellation = spec.Request?.CancellationToken ?? CancellationToken.None;
        if (cancellation.IsCancellationRequested)
        {
            throw new InvalidOperationException(AbortBeforeStart);
        }

        ISdkRuntimeProcess process;
        try
        {
            process = (processFactory ?? CreateProductionFactory()).Spawn(ResolveLaunch(spec));
        }
        catch (Exception error)
        {
            Report(spec, error);
            throw new CodexRunFailure(CodexFailureStage.Initialize, CodexFailureCategory.Unknown, cause: error);
        }
        if (process.SpawnError is not null)
        {
            Report(spec, process.SpawnError);
            throw new CodexRunFailure(
                CodexFailureStage.Initialize, CodexFailureCategory.Unknown, cause: process.SpawnError);
        }

        var wire = new CodexAppServerWire(process.Output, process.Input, spec.PermissionMode, spec.Model);
        var platform = OperatingSystem.IsWindows() ? SdkDisposePlatform.Windows : SdkDisposePlatform.Posix;

        CodexFailureFacts? processFailureFacts = null;
        var processFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitSub = process.ObserveExit(() =>
        {
            var (exitCode, signal) = CodexSubagentOutcome.FactsOf(process);
            processFailureFacts = new CodexFailureFacts(CodexFailureStage.Process, CodexFailureCategory.ProcessExit, exitCode, signal);
            wire.Close();
            processFailure.TrySetException(new CodexRunFailure(
                CodexFailureStage.Process, CodexFailureCategory.ProcessExit, exitCode: exitCode, signal: signal));
        });
        var errorSub = process.ObserveError(error =>
        {
            processFailureFacts = new CodexFailureFacts(CodexFailureStage.Process, CodexFailureCategory.Unknown, null, null);
            wire.Close();
            processFailure.TrySetException(new CodexRunFailure(
                CodexFailureStage.Process, CodexFailureCategory.Unknown, cause: error));
        });

        wire.Start();
        process.BeginOutput();

        var cancelSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = false;
        void MarkCancelled()
        {
            cancelled = true;
            cancelSource.TrySetResult();
        }
        void RequestCancel()
        {
            if (cancelled) return;
            MarkCancelled();
            wire.Interrupt();
        }
        var registration = cancellation.CanBeCanceled
            ? cancellation.Register(RequestCancel)
            : default;

        Task? processDisposal = null;
        int? lastExitCode = null;
        string? lastSignal = null;
        Task DisposeProcessAsync() => processDisposal ??= DisposeProcessCoreAsync();

        async Task DisposeProcessCoreAsync()
        {
            wire.Close();
            try
            {
                await SdkDisposeLadder.DisposeRuntimeProcessAsync(
                    process,
                    new SdkDisposeGraces((int)spec.DisposeEofGraceMs, (int)spec.DisposeGraceMs),
                    platform).ConfigureAwait(false);
            }
            finally
            {
                (lastExitCode, lastSignal) = CodexSubagentOutcome.FactsOf(process);
                exitSub.Dispose();
                errorSub.Dispose();
                wire.Close();
            }
        }

        async Task<(int? ExitCode, string? Signal)> ObserveProcessOutcomeAsync()
        {
            (var exitCode, var signal) = CodexSubagentOutcome.FactsOf(process);
            if (exitCode is not null || signal is not null) return (exitCode, signal);
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = process.ObserveExit(() => exited.TrySetResult());
            await Task.WhenAny(exited.Task, Task.Delay((int)spec.DisposeGraceMs)).ConfigureAwait(false);
            return CodexSubagentOutcome.FactsOf(process);
        }

        var startupStage = CodexFailureStage.Initialize;
        async Task StartupAsync()
        {
            await wire.InitializeAsync(cancellation).ConfigureAwait(false);
            startupStage = CodexFailureStage.ThreadStart;
            await wire.StartThreadAsync(spec.Cwd, cancellation).ConfigureAwait(false);
        }

        // 握手与瞬时线程创建期间进程仍归本函数私有：任何失败、取消都必须先收干净再抛。
        try
        {
            var startup = StartupAsync();
            if (!await SubagentRunSettlement.WaitOrCancel(startup, cancelSource.Task).ConfigureAwait(false))
            {
                throw new InvalidOperationException(AbortBeforePublication);
            }
            await startup.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            registration.Dispose();
            var cancelledBeforeCleanup = cancelled;
            var (exitCode, signal) = !cancelledBeforeCleanup && error is not CodexRunFailure
                ? await ObserveProcessOutcomeAsync().ConfigureAwait(false)
                : (null, null);
            var startupFailure = cancelledBeforeCleanup
                ? null
                : error is CodexRunFailure codex
                    ? codex
                    : CodexSubagentOutcome.StartupFailure(startupStage, exitCode, signal, error);
            if (startupFailure is not null)
            {
                Report(spec, error is CodexRunFailure ? error.InnerException ?? error : error);
            }

            Exception? cleanupError = null;
            try { await DisposeProcessAsync().ConfigureAwait(false); }
            catch (Exception failure) { cleanupError = failure; }
            if (cleanupError is not null)
            {
                Report(spec, cleanupError);
                var teardown = new CodexRunFailure(
                    CodexFailureStage.Teardown,
                    lastExitCode is null && lastSignal is null
                        ? CodexFailureCategory.Unknown : CodexFailureCategory.ProcessExit,
                    exitCode: lastExitCode, signal: lastSignal, cause: cleanupError);
                throw cancelledBeforeCleanup
                    ? new AggregateException(teardown)
                    : new AggregateException(startupFailure!, teardown);
            }
            if (cancelledBeforeCleanup) throw new InvalidOperationException(AbortBeforeStart);
            throw startupFailure!;
        }

        var runId = new SessionId(Guid.NewGuid().ToString());
        string? diagnostic = null;

        // 上游 subprocessRunHandle：dispose 先移除 abort 监听，再 requestCancel 结算本地取消
        // （MarkCancelled＋远端 turn/interrupt——不假设孩子配合），最后走拆卸阶梯。stdin EOF
        // 宽限窗内孩子仍可 flush（进程层照旧）；仍在飞的结算由共享 fold 按「取消已本地结算」
        // 折叠为 aborted，而不是等 wire 断开后的错误分类。
        return SubagentRunSettlement.RunHandle(runId, SettleAsync(), () => registration.Dispose(), RequestCancel, async () =>
        {
            try
            {
                await DisposeProcessAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Report(spec, error);
                throw new CodexRunFailure(
                    CodexFailureStage.Teardown,
                    lastExitCode is null && lastSignal is null
                        ? CodexFailureCategory.Unknown : CodexFailureCategory.ProcessExit,
                    exitCode: lastExitCode, signal: lastSignal, cause: error);
            }
        });

        async Task<SubagentResult> SettleAsync() =>
            await SubagentRunSettlement.SettleAsync(
                SettleAttemptAsync,
                () => wire.CollectOutput(),
                () => diagnostic,
                () => cancelled,
                spec.OnError,
                () => registration.Dispose()).ConfigureAwait(false);

        // 上游 codex attempt 闭包：与进程失败、本地取消三方赛跑；非 completed 终局就地补
        // 诊断，传输/进程失败分类后抛给共享 fold 折叠。
        async Task<SubagentResult> SettleAttemptAsync()
        {
            try
            {
                var turn = wire.RunTurnAsync(texts, cancellation);
                var winner = await Task.WhenAny(turn, processFailure.Task, cancelSource.Task).ConfigureAwait(false);
                if (winner == cancelSource.Task)
                {
                    SubagentRunSettlement.Observe(turn);
                    throw new InvalidOperationException("subagent-codex: run cancelled locally while the turn was running");
                }
                if (winner == processFailure.Task)
                {
                    SubagentRunSettlement.Observe(turn);
                    await processFailure.Task.ConfigureAwait(false);
                }
                var terminal = await turn.ConfigureAwait(false);
                if (terminal.StopReason == SubagentStopReason.Completed) return terminal;
                var facts = WithProcessOutcome(wire.CollectFailure());
                return new SubagentResult(
                    terminal.Output,
                    terminal.StopReason,
                    null,
                    CodexSubagentOutcome.DiagnosticText(
                        facts.Stage, facts.Category, facts.HttpStatus,
                        lastExitCode ?? facts.ExitCode, lastSignal ?? facts.Signal,
                        wire.CollectDiagnostic()));
            }
            catch (Exception)
            {
                if (wire.EndedBeforeTerminal()
                    && processFailureFacts is null
                    && !cancelled)
                {
                    try
                    {
                        var exited = await ObserveProcessOutcomeAsync().ConfigureAwait(false);
                        if (exited.ExitCode is not null || exited.Signal is not null)
                        {
                            processFailureFacts = new CodexFailureFacts(
                                CodexFailureStage.Process, CodexFailureCategory.ProcessExit,
                                exited.ExitCode, exited.Signal);
                        }
                    }
                    catch
                    {
                        // wire 失败仍是权威。
                    }
                }
                var facts = processFailureFacts is not null
                    ? new CodexWireFailureFacts(
                        processFailureFacts.Stage, processFailureFacts.Category,
                        ExitCode: processFailureFacts.ExitCode, Signal: processFailureFacts.Signal)
                    : WithProcessOutcome(wire.CollectFailure());
                diagnostic = CodexSubagentOutcome.DiagnosticText(
                    facts.Stage, facts.Category, facts.HttpStatus,
                    facts.ExitCode ?? lastExitCode, facts.Signal ?? lastSignal,
                    wire.CollectDiagnostic());
                throw;
            }
        }

        CodexWireFailureFacts WithProcessOutcome(CodexWireFailureFacts facts)
        {
            if (processFailureFacts is null) return facts;
            return facts with
            {
                Stage = CodexFailureStage.Process,
                Category = CodexFailureCategory.ProcessExit,
                HttpStatus = facts.HttpStatus,
                SandboxFailure = facts.SandboxFailure,
                MaxTokens = facts.MaxTokens,
                ExitCode = facts.ExitCode ?? processFailureFacts.ExitCode,
                Signal = facts.Signal ?? processFailureFacts.Signal,
            };
        }
    }

    /// <summary>校验纯文本任务，返回原始文本序列（上游 <c>textTask</c>）。</summary>
    public static IReadOnlyList<string> TextTask(IReadOnlyList<ContentBlock> prompt)
    {
        if (prompt.Count == 0)
        {
            throw new ArgumentException("subagent-codex: the one-shot task must contain only text blocks", nameof(prompt));
        }
        var texts = new List<string>(prompt.Count);
        foreach (var block in prompt)
        {
            if (block is not TextBlock text)
            {
                throw new ArgumentException("subagent-codex: the one-shot task must contain only text blocks", nameof(prompt));
            }
            texts.Add(text.Text);
        }
        if (texts.All(text => text.Trim().Length == 0))
        {
            throw new ArgumentException("subagent-codex: the one-shot task must not be empty", nameof(prompt));
        }
        return texts;
    }

    private static void Report(CodexRunSpec spec, Exception error)
    {
        try { spec.OnError?.Invoke(error, SubagentStopReason.Error); }
        catch { /* 宿主诊断槽不能替代子代理失败 */ }
    }

    private sealed record CodexFailureFacts(
        CodexFailureStage Stage,
        CodexFailureCategory Category,
        int? ExitCode,
        string? Signal);
}
