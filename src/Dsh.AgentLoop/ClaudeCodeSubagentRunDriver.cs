namespace Dsh.AgentLoop;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Client;
using Dsh.Session;

/// <summary>
/// Claude Code 外部子代理的真子进程执行体（上游 <c>subagent-claude-code/src/run.ts</c> 的
/// <c>startClaudeCodeRun</c> 与 <c>process.ts</c> 的 <c>ManagedClaudeCodeProcess</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这条链已经贯通。</b> 从 <see cref="ClaudeCodeSubagentProvider.StartAsync"/> 拿到
/// <see cref="ClaudeRunSpec"/> 起：spawn 真 Claude Code CLI → 单次 <c>stream-json</c> 用户任务 →
/// <c>system/init</c> 握手 → 消费 <c>system/permission_denied</c> 与 <c>result</c> 帧 →
/// 严格 <c>successfulResult</c> 映射 → 有界 stdin EOF→SIGTERM→SIGKILL 拆卸。
/// </para>
/// <para>
/// <b>安全文案只由结构化事实合成。</b> 原始异常、stderr、工具名与决策理由都只经
/// <see cref="ClaudeRunSpec.OnError"/> 回传宿主，模型可见诊断一律来自
/// <see cref="ClaudeCodeSubagentOutcome"/>；<c>settleRunResult</c>「永不 reject」契约由
/// <see cref="SettleAsync"/> 兑现。
/// </para>
/// </remarks>
public static class ClaudeCodeSubagentRunDriver
{
    private const string AbortBeforeStart = "subagent-claude-code: request was aborted before SDK startup";
    private const long StartupTimeoutMs = 30_000;

    /// <summary>把一次启动规格解析成确定的 Claude Code CLI 启动参数（真部署入口）。</summary>
    public static SdkRuntimeLaunch ResolveLaunch(ClaudeRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Env) env[key] = value;

        var args = new List<string>(spec.Args)
        {
            "-p",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--verbose",
            "--permission-mode", ClaudeCodeSubagentOutcome.ModeText(spec.PermissionMode),
            "--disallowedTools", spec.PermissionMode == ClaudeCodeSubagentPermissionMode.Plan
                ? "AskUserQuestion,ExitPlanMode"
                : "AskUserQuestion",
        };
        if (spec.Model is not null)
        {
            args.Add("--model");
            args.Add(spec.Model);
        }
        return new SdkRuntimeLaunch(
            Command: spec.Command,
            Args: args,
            WorkingDirectory: spec.Cwd,
            Environment: () => env,
            Description: $"Claude Code CLI \"{spec.Command}\"",
            InitializeTimeoutMs: StartupTimeoutMs,
            RequestTimeoutMs: null,
            ShutdownTimeoutMs: null,
            DisposeEofGraceMs: (long)spec.DisposeEofGraceMs,
            DisposeGraceMs: (long)spec.DisposeGraceMs);
    }

    /// <summary>生产进程工厂：真 <see cref="System.Diagnostics.Process"/> + 真 stdio。</summary>
    public static ISdkRuntimeProcessFactory CreateProductionFactory() => new SystemSdkRuntimeProcessFactory();

    /// <summary>单参数入口：直接作为 <see cref="ClaudeCodeSubagentProvider"/> 的默认启动接缝。</summary>
    public static Task<SubagentRun> StartAsync(ClaudeRunSpec spec) => StartAsync(spec, null);

    /// <summary>
    /// 启动并发布一个 Claude Code 子进程运行；握手成功之后才返回句柄，失败时先收干净进程再抛安全事实。
    /// </summary>
    public static async Task<SubagentRun> StartAsync(
        ClaudeRunSpec spec,
        ISdkRuntimeProcessFactory? processFactory = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var prompt = ClaudeCodeSubagentOutcome.TextTask(spec.Request?.Prompt ?? []);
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
            throw ClaudeCodeSubagentOutcome.StartupFailure(error);
        }
        if (process.SpawnError is not null)
        {
            Report(spec, process.SpawnError);
            throw ClaudeCodeSubagentOutcome.StartupFailure(process.SpawnError);
        }

        var platform = OperatingSystem.IsWindows() ? SdkDisposePlatform.Windows : SdkDisposePlatform.Posix;
        var initSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resultSeen = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var processFailure = new TaskCompletionSource<ClaudeCodeRunFailure>(TaskCreationOptions.RunContinuationsAsynchronously);
        ClaudeCodeFailureFacts? processFailureFacts = null;
        string? permissionDiagnostic = null;
        var decoder = Encoding.UTF8.GetDecoder();
        var buffer = string.Empty;
        var outputEnded = false;
        var resultCount = 0;

        async Task WaitExitBriefAsync()
        {
            (var exitCode, var signal) = ClaudeCodeSubagentOutcome.FactsOf(process);
            if (exitCode is not null || signal is not null) return;
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = process.ObserveExit(() => exited.TrySetResult());
            await Task.WhenAny(exited.Task, Task.Delay((int)spec.DisposeGraceMs)).ConfigureAwait(false);
        }

        void FailProcess(Exception? error = null)
        {
            // 上游 settleRunResult 的 catch：先让进程退出事实发布，再按「有非零退出/信号 ⇒ process」
            // 与「正常退出但缺 result ⇒ query-run/invalid-result」分类。
            var (exitCode, signal) = ClaudeCodeSubagentOutcome.FactsOf(process);
            var abnormal = (exitCode is not null && exitCode != 0) || signal is not null;
            var facts = abnormal
                ? new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.Process, ClaudeCodeFailureCategory.Process, exitCode, signal)
                : error is null
                    ? new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.QueryRun, ClaudeCodeFailureCategory.InvalidResult, exitCode, signal)
                    : ClaudeCodeSubagentOutcome.ProcessFacts(exitCode, signal);
            processFailureFacts ??= facts;
            var failure = new ClaudeCodeRunFailure(facts, error);
            processFailure.TrySetResult(failure);
            initSeen.TrySetException(new ClaudeCodeRunFailure(
                new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.QueryStart, ClaudeCodeFailureCategory.Unknown, exitCode, signal),
                error));
            resultSeen.TrySetException(failure);
        }

        void HandleFrame(string line)
        {
            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(line);
            }
            catch (System.Text.Json.JsonException)
            {
                return;
            }
            if (parsed is not JsonObject frame) return;
            var type = ClaudeCodeSubagentOutcome.Text(frame["type"]);
            var subtype = ClaudeCodeSubagentOutcome.Text(frame["subtype"]);
            if (type == "system" && subtype == "init")
            {
                initSeen.TrySetResult();
                return;
            }
            if (type == "system" && subtype == "permission_denied")
            {
                // 上游 canUseTool 固定安全事实：绝不把工具名、决策理由或原始消息送进模型可见文本。
                permissionDiagnostic = ClaudeCodeSubagentOutcome.UnattendedDiagnostic(
                    spec.PermissionMode,
                    "tool permission",
                    "denied",
                    "Claude Code denied the request before an interactive prompt");
                return;
            }
            if (type != "result") return;
            resultCount += 1;
            if (resultCount > 1)
            {
                // 上游「result 之后迭代仍拒绝」的 fail-closed 语义：不许用后续帧覆盖已定稿结果。
                var failure = new ClaudeCodeRunFailure(
                    new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.QueryRun, ClaudeCodeFailureCategory.InvalidResult));
                resultSeen.TrySetException(failure);
                return;
            }
            resultSeen.TrySetResult(frame);
        }

        void OnData(ReadOnlyMemory<byte> chunk)
        {
            var chars = new char[Encoding.UTF8.GetMaxCharCount(chunk.Length) + 1];
            var count = decoder.GetChars(chunk.Span, chars, flush: false);
            buffer += new string(chars, 0, count);
            for (;;)
            {
                var newline = buffer.IndexOf('\n');
                if (newline < 0) return;
                var line = buffer[..newline].Trim();
                buffer = buffer[(newline + 1)..];
                if (line.Length > 0) HandleFrame(line);
            }
        }

        void OnOutputEnd()
        {
            outputEnded = true;
            var chars = new char[Encoding.UTF8.GetMaxCharCount(0) + 1];
            var count = decoder.GetChars(ReadOnlySpan<byte>.Empty, chars, flush: true);
            buffer += new string(chars, 0, count);
            if (buffer.Trim().Length > 0) HandleFrame(buffer.Trim());
            buffer = string.Empty;
            // stdout EOF 通常早于 OS 退出回报：等一小段收 exit code，再定稿失败类别。
            _ = Task.Run(async () =>
            {
                await WaitExitBriefAsync().ConfigureAwait(false);
                FailProcess();
            });
        }

        process.Output.Data += OnData;
        process.Output.Error += error => FailProcess(error);
        process.Output.End += OnOutputEnd;
        var exitSub = process.ObserveExit(() => FailProcess());
        var errorSub = process.ObserveError(error => FailProcess(error));
        process.BeginOutput();

        var cancelSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = false;
        void MarkCancelled()
        {
            cancelled = true;
            cancelSource.TrySetResult();
        }
        var registration = cancellation.CanBeCanceled
            ? cancellation.Register(MarkCancelled)
            : default;

        Task? processDisposal = null;
        int? lastExitCode = null;
        string? lastSignal = null;
        Task DisposeProcessAsync() => processDisposal ??= DisposeProcessCoreAsync();

        async Task DisposeProcessCoreAsync()
        {
            try
            {
                await SdkDisposeLadder.DisposeRuntimeProcessAsync(
                    process,
                    new SdkDisposeGraces((int)spec.DisposeEofGraceMs, (int)spec.DisposeGraceMs),
                    platform).ConfigureAwait(false);
            }
            finally
            {
                (lastExitCode, lastSignal) = ClaudeCodeSubagentOutcome.FactsOf(process);
                process.Output.Data -= OnData;
                process.Output.Error -= FailProcess;
                process.Output.End -= OnOutputEnd;
                exitSub.Dispose();
                errorSub.Dispose();
            }
        }

        async Task<(int? ExitCode, string? Signal)> ObserveProcessOutcomeAsync()
        {
            (var exitCode, var signal) = ClaudeCodeSubagentOutcome.FactsOf(process);
            if (exitCode is not null || signal is not null) return (exitCode, signal);
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = process.ObserveExit(() => exited.TrySetResult());
            await Task.WhenAny(exited.Task, Task.Delay((int)spec.DisposeGraceMs)).ConfigureAwait(false);
            return ClaudeCodeSubagentOutcome.FactsOf(process);
        }

        // 握手与私有进程启动期间失败或取消，必须先收干净再抛安全事实。
        try
        {
            var promptFrame = new JsonObject
            {
                ["type"] = "user",
                ["message"] = new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = prompt,
                },
            };
            try
            {
                process.Input.Write(promptFrame.ToJsonString() + "\n");
                // 上游 -p --input-format stream-json 的一次性任务以 stdin EOF 收束输入：
                // 不关 stdin 时真 Claude Code CLI 会一直等后续 user 帧而不产出终局 result。
                process.EndStdin();
            }
            catch (Exception error)
            {
                throw ClaudeCodeSubagentOutcome.StartupFailure(error);
            }

            var startup = Task.WhenAny(initSeen.Task, processFailure.Task, Task.Delay((int)StartupTimeoutMs));
            var winner = await WaitOrCancelAsync(startup, cancelSource.Task).ConfigureAwait(false);
            if (!winner)
            {
                throw new InvalidOperationException(AbortBeforeStart);
            }
            if (await startup.ConfigureAwait(false) == processFailure.Task)
            {
                await processFailure.Task.ConfigureAwait(false);
            }
            await initSeen.Task.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            registration.Dispose();
            var cancelledBeforeCleanup = cancelled;
            var (exitCode, signal) = !cancelledBeforeCleanup && error is not ClaudeCodeRunFailure
                ? await ObserveProcessOutcomeAsync().ConfigureAwait(false)
                : (null, null);
            var startupFailure = cancelledBeforeCleanup
                ? null
                : error is ClaudeCodeRunFailure codex
                    ? codex
                    : ClaudeCodeSubagentOutcome.StartupFailure(error);
            if (startupFailure is not null)
            {
                Report(spec, error is ClaudeCodeRunFailure ? error.InnerException ?? error : error);
            }

            // 上游 startupFailure 合并退出码/信号后上报。
            if (startupFailure is not null && (exitCode is not null || signal is not null)
                && startupFailure.Facts.ExitCode is null && startupFailure.Facts.Signal is null)
            {
                startupFailure = new ClaudeCodeRunFailure(
                    startupFailure.Facts with { ExitCode = exitCode, Signal = signal },
                    startupFailure.InnerException);
            }

            Exception? cleanupError = null;
            try { await DisposeProcessAsync().ConfigureAwait(false); }
            catch (Exception failure) { cleanupError = failure; }
            if (cleanupError is not null)
            {
                Report(spec, cleanupError);
                var teardown = new ClaudeCodeRunFailure(
                    new ClaudeCodeFailureFacts(
                        ClaudeCodeFailureStage.Teardown,
                        ClaudeCodeFailureCategory.Unknown,
                        lastExitCode, lastSignal),
                    cleanupError);
                throw cancelledBeforeCleanup
                    ? new AggregateException(teardown)
                    : new AggregateException(startupFailure!, teardown);
            }
            if (cancelledBeforeCleanup) throw new InvalidOperationException(AbortBeforeStart);
            throw startupFailure!;
        }

        var runId = new SessionId(Guid.NewGuid().ToString());

        // 上游 teardown 只做 query.close() + 进程拆卸，不触发 request.signal 取消。
        return new SubagentRun(runId, SettleAsync(), async () =>
        {
            try
            {
                await DisposeProcessAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Report(spec, error);
                throw new ClaudeCodeRunFailure(
                    new ClaudeCodeFailureFacts(
                        ClaudeCodeFailureStage.Teardown,
                        ClaudeCodeFailureCategory.Unknown,
                        lastExitCode, lastSignal),
                    error);
            }
            finally
            {
                registration.Dispose();
            }
        });

        async Task<SubagentResult> SettleAsync()
        {
            try
            {
                var winner = await Task.WhenAny(resultSeen.Task, processFailure.Task, cancelSource.Task)
                    .ConfigureAwait(false);
                if (winner == cancelSource.Task)
                {
                    Observe(resultSeen.Task);
                    return new SubagentResult([], SubagentStopReason.Aborted);
                }
                if (winner == processFailure.Task)
                {
                    Observe(resultSeen.Task);
                    await processFailure.Task.ConfigureAwait(false);
                }
                var resultFrame = await resultSeen.Task.ConfigureAwait(false);
                var answer = ClaudeCodeSubagentOutcome.SuccessfulResult(resultFrame);
                return new SubagentResult([new TextBlock(answer)], SubagentStopReason.Completed);
            }
            catch (Exception error)
            {
                string? diagnostic;
                if (cancelled)
                {
                    return new SubagentResult([], SubagentStopReason.Aborted);
                }
                if (error is ClaudeCodeRunFailure known)
                {
                    var facts = known.Facts;
                    if (facts.Stage == ClaudeCodeFailureStage.QueryRun
                        && outputEnded
                        && processFailureFacts is not null)
                    {
                        facts = processFailureFacts;
                    }
                    diagnostic = ClaudeCodeSubagentOutcome.DiagnosticText(facts, permissionDiagnostic);
                    Report(spec, error.InnerException ?? error);
                }
                else
                {
                    var (exitCode, signal) = await ObserveProcessOutcomeAsync().ConfigureAwait(false);
                    var facts = ClaudeCodeSubagentOutcome.ProcessFacts(exitCode, signal);
                    diagnostic = ClaudeCodeSubagentOutcome.DiagnosticText(facts, permissionDiagnostic);
                    Report(spec, error);
                }
                return new SubagentResult([], SubagentStopReason.Error, null, diagnostic);
            }
        }
    }

    private static void Report(ClaudeRunSpec spec, Exception error)
    {
        try { spec.OnError?.Invoke(error, SubagentStopReason.Error); }
        catch { /* 宿主诊断槽不能替代子代理失败 */ }
    }

    private static async Task<bool> WaitOrCancelAsync(Task work, Task cancel)
    {
        if (work.IsCompleted)
        {
            await work.ConfigureAwait(false);
            return true;
        }
        if (cancel.IsCompleted) return false;

        var winner = await Task.WhenAny(work, cancel).ConfigureAwait(false);
        if (winner == work)
        {
            await work.ConfigureAwait(false);
            return true;
        }
        Observe(work);
        return false;
    }

    private static void Observe(Task task) =>
        _ = task.ContinueWith(static finished => _ = finished.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
}
