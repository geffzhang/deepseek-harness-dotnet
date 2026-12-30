namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Client;
using Dsh.Sdk.Protocol;
using Dsh.Session;

/// <summary>
/// ACP 外部子代理的真子进程执行体（上游 <c>subagent-acp/src/run.ts</c> 的 <c>startAcpRun</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这条链已经贯通。</b> 从 <see cref="AcpSubagentProvider.StartAsync"/> 拿到
/// <see cref="AcpRunSpec"/> 起：spawn 真子进程 → <c>initialize</c> 握手 → <c>session/new</c>
/// → <c>session/prompt</c>（期间接收 <c>session/update</c> 通知并自动应答
/// <c>session/request_permission</c>）→ 终局原因映射 → 取消通知＋stdin EOF→信号→强杀拆卸。
/// 帧层复用 <see cref="JsonRpcLineTransport"/>，真进程与拆卸阶梯复用
/// <see cref="ISdkRuntimeProcessFactory"/> 与 <see cref="SdkDisposeLadder"/>。
/// </para>
/// <para>
/// <b>安全文案只由结构化事实合成。</b> 原始异常、stderr、工具标题、选项文案与子进程路径都只经
/// <see cref="AcpRunSpec.OnError"/> 传给宿主，模型可见诊断一律来自
/// <see cref="AcpSubagentOutcome"/>；上游 <c>settleRunResult</c> 「永不 reject」契约由
/// <see cref="SettleAsync"/> 兑现。
/// </para>
/// </remarks>
public static class AcpSubagentRunDriver
{
    private const string AbortBeforeStart = "subagent request was aborted before the ACP child started";
    private const string AbortBeforeSession = "subagent cancelled before the ACP session started";
    private const string NoPermissionRequest = "unknown ACP client request";
    private const long StartupTimeoutMs = 30_000;

    /// <summary>把一次启动规格解析成确定的子进程启动参数（真部署入口）。</summary>
    public static SdkRuntimeLaunch ResolveLaunch(AcpRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Env) env[key] = value;
        return new SdkRuntimeLaunch(
            Command: spec.Command,
            Args: spec.Args,
            WorkingDirectory: spec.Cwd,
            Environment: () => env,
            Description: $"ACP child \"{spec.Command}\"",
            InitializeTimeoutMs: StartupTimeoutMs,
            RequestTimeoutMs: null,
            ShutdownTimeoutMs: null,
            DisposeEofGraceMs: (long)spec.DisposeEofGraceMs,
            DisposeGraceMs: (long)spec.DisposeGraceMs);
    }

    /// <summary>生产进程工厂：真 <see cref="System.Diagnostics.Process"/> + 真 stdio。</summary>
    public static ISdkRuntimeProcessFactory CreateProductionFactory() => new SystemSdkRuntimeProcessFactory();

    /// <summary>单参数入口：直接作为 <see cref="AcpSubagentProvider"/> 的默认启动接缝。</summary>
    public static Task<SubagentRun> StartAsync(AcpRunSpec spec) => StartAsync(spec, null);

    /// <summary>
    /// 启动并发布一个 ACP 子进程运行；握手与会话创建成功之后才返回句柄，失败时先收干净进程再抛安全事实。
    /// </summary>
    /// <param name="spec">由 <see cref="AcpSubagentProvider"/> 解析出的完整启动规格。</param>
    /// <param name="processFactory">子进程工厂接缝；缺省用真 <see cref="CreateProductionFactory"/>。</param>
    public static async Task<SubagentRun> StartAsync(
        AcpRunSpec spec,
        ISdkRuntimeProcessFactory? processFactory = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var cancellation = spec.Request?.CancellationToken ?? CancellationToken.None;
        if (cancellation.IsCancellationRequested)
        {
            throw new InvalidOperationException(AbortBeforeStart);
        }

        var launch = ResolveLaunch(spec);
        ISdkRuntimeProcess process;
        try
        {
            process = (processFactory ?? CreateProductionFactory()).Spawn(launch);
        }
        catch (Exception error)
        {
            Report(spec, error);
            throw new AcpRunFailure(AcpFailureStage.Process, AcpFailureCategory.ProcessStart, cause: error);
        }
        if (process.SpawnError is not null)
        {
            Report(spec, process.SpawnError);
            throw new AcpRunFailure(
                AcpFailureStage.Process, AcpFailureCategory.ProcessStart, cause: process.SpawnError);
        }

        var fold = new AssistantOutputFold();
        AcpPermissionDecision? latestPermission = null;
        var platform = OperatingSystem.IsWindows() ? SdkDisposePlatform.Windows : SdkDisposePlatform.Posix;
        var transport = new JsonRpcLineTransport(process.Output, process.Input);

        transport.OnRequest((method, parameters) =>
            Task.FromResult<JsonNode?>(HandleClientRequest(spec, method, parameters, decision => latestPermission = decision)));
        transport.OnNotification((method, parameters) =>
        {
            if (method != "session/update") return;
            if (parameters["update"] is not JsonObject update
                || update["sessionUpdate"] is not JsonValue kind || !kind.TryGetValue<string>(out var kindText)
                || kindText != "agent_message_chunk"
                || update["content"] is not JsonObject content
                || content["type"] is not JsonValue type || !type.TryGetValue<string>(out var typeText)
                || typeText != "text"
                || content["text"] is not JsonValue text || !text.TryGetValue<string>(out var textValue))
            {
                return;
            }
            fold.PushText(textValue);
        });

        var exitSub = process.ObserveExit(() => transport.Close());
        var errorSub = process.ObserveError(_ => transport.Close());
        transport.Start();
        process.BeginOutput();

        var cancelSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // ⚠️ 注册必须活到 run 拆卸，不能是 using var：握手结束之后调用方的
        // CancellationToken 仍会取消在飞 prompt（上游 request.signal 的 abort 监听）。
        var cancelled = false;
        string? remoteSessionId = null;
        void MarkCancelled()
        {
            cancelled = true;
            cancelSource.TrySetResult();
        }
        void RequestCancel()
        {
            if (cancelled) return;
            MarkCancelled();
            if (remoteSessionId is not null)
            {
                try
                {
                    transport.Notify("session/cancel", new JsonObject { ["sessionId"] = remoteSessionId });
                }
                catch
                {
                    // 孩子已经消失或还没建会话；进程拆卸始终是权威。
                }
            }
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
            await SdkDisposeLadder.DisposeRuntimeProcessAsync(
                process,
                new SdkDisposeGraces((int)spec.DisposeEofGraceMs, (int)spec.DisposeGraceMs),
                platform).ConfigureAwait(false);
            (lastExitCode, lastSignal) = AcpSubagentOutcome.FactsOf(process);
            exitSub.Dispose();
            errorSub.Dispose();
            transport.Close();
        }

        async Task<(int? ExitCode, string? Signal)> ObserveProcessOutcomeAsync()
        {
            (var exitCode, var signal) = AcpSubagentOutcome.FactsOf(process);
            if (exitCode is not null || signal is not null) return (exitCode, signal);
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = process.ObserveExit(() => exited.TrySetResult());
            await Task.WhenAny(exited.Task, Task.Delay((int)spec.DisposeGraceMs)).ConfigureAwait(false);
            return AcpSubagentOutcome.FactsOf(process);
        }

        var startupStage = AcpFailureStage.Initialize;
        async Task StartupAsync()
        {
            await BoundRequestAsync(
                transport, "initialize",
                new JsonObject
                {
                    ["protocolVersion"] = AcpSubagentRunDriver.ProtocolVersion,
                    ["clientCapabilities"] = new JsonObject(),
                },
                StartupTimeoutMs).ConfigureAwait(false);
            startupStage = AcpFailureStage.NewSession;
            var created = await BoundRequestAsync(
                transport, "session/new",
                new JsonObject { ["cwd"] = spec.Cwd, ["mcpServers"] = new JsonArray() },
                StartupTimeoutMs).ConfigureAwait(false);
            if (created is not JsonObject envelope
                || envelope["sessionId"] is not JsonValue id || !id.TryGetValue<string>(out var sessionId))
            {
                throw new AcpRunFailure(
                    AcpFailureStage.NewSession, AcpFailureCategory.Protocol,
                    cause: new InvalidOperationException("ACP child published without a session id"));
            }
            remoteSessionId = sessionId;
            if (cancelled) throw new InvalidOperationException(AbortBeforeSession);
        }

        // 握手与建会话期间进程仍归本函数私有：任何失败、取消都必须先收干净再抛。
        try
        {
            var startup = StartupAsync();
            // ⚠️ 取消不能在 race 里静默胜出：上游 cancelSettled 分支会 throw，
            // 否则未完成握手的私有进程会被当成已发布 run 返回。
            if (!await WaitOrCancelAsync(startup, cancelSource.Task).ConfigureAwait(false))
            {
                throw new InvalidOperationException(AbortBeforeSession);
            }
            await startup.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            registration.Dispose();
            var cancelledBeforeCleanup = cancelled;
            var (exitCode, signal) = !cancelledBeforeCleanup && error is not AcpRunFailure
                ? await ObserveProcessOutcomeAsync().ConfigureAwait(false)
                : (null, null);
            var startupFailure = cancelledBeforeCleanup
                ? null
                : error is AcpRunFailure acp
                    ? acp
                    : AcpSubagentOutcome.ProcessFailure(startupStage, exitCode, signal, error);
            if (startupFailure is not null)
            {
                Report(spec, error is AcpRunFailure ? error.InnerException ?? error : error);
            }

            Exception? cleanupError = null;
            try { await DisposeProcessAsync().ConfigureAwait(false); }
            catch (Exception failure) { cleanupError = failure; }
            if (cleanupError is not null)
            {
                Report(spec, cleanupError);
                var teardown = new AcpRunFailure(
                    AcpFailureStage.Teardown,
                    lastExitCode is null && lastSignal is null
                        ? AcpFailureCategory.Unknown : AcpFailureCategory.ProcessExit,
                    exitCode: lastExitCode, signal: lastSignal, cause: cleanupError);
                throw cancelledBeforeCleanup
                    ? new AggregateException(teardown)
                    : new AggregateException(startupFailure!, teardown);
            }
            if (cancelledBeforeCleanup) throw new InvalidOperationException(AbortBeforeStart);
            throw startupFailure!;
        }

        var sessionIdForRun = remoteSessionId!;
        var runId = new SessionId(Guid.NewGuid().ToString());

        return new SubagentRun(runId, SettleAsync(), async () =>
        {
            MarkCancelled();
            try
            {
                await DisposeProcessAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Report(spec, error);
                throw new AcpRunFailure(
                    AcpFailureStage.Teardown,
                    lastExitCode is null && lastSignal is null
                        ? AcpFailureCategory.Unknown : AcpFailureCategory.ProcessExit,
                    exitCode: lastExitCode, signal: lastSignal, cause: error);
            }
            finally
            {
                registration.Dispose();
            }
        });

        async Task<SubagentResult> SettleAsync()
        {
            string? diagnostic = null;
            try
            {
                JsonNode? response = null;
                try
                {
                    var prompt = transport.RequestAsync("session/prompt", new JsonObject
                    {
                        ["sessionId"] = sessionIdForRun,
                        ["prompt"] = ToAcpPrompt(spec.Request?.Prompt ?? []),
                    });
                    if (await WaitOrCancelAsync(prompt, cancelSource.Task).ConfigureAwait(false))
                    {
                        response = await prompt.ConfigureAwait(false);
                    }
                    else
                    {
                        Observe(prompt);
                    }
                }
                catch (Exception error)
                {
                    if (!cancelled)
                    {
                        var (exitCode, signal) = await ObserveProcessOutcomeAsync().ConfigureAwait(false);
                        diagnostic = AcpSubagentOutcome.DiagnosticText(
                            exitCode is null && signal is null
                                ? AcpFailureStage.Prompt : AcpFailureStage.Process,
                            exitCode is null && signal is null
                                ? AcpFailureCategory.Transport : AcpFailureCategory.ProcessExit,
                            exitCode: exitCode, signal: signal, permission: latestPermission);
                        Report(spec, error);
                    }
                    return new SubagentResult(CollectOutput(), SubagentStopReason.Error, null, diagnostic);
                }

                if (cancelled)
                {
                    return new SubagentResult(CollectOutput(), SubagentStopReason.Aborted);
                }

                var reason = response is JsonObject envelope
                    && envelope["stopReason"] is JsonValue value
                    && value.TryGetValue<string>(out var text)
                        ? text
                        : null;
                diagnostic = AcpSubagentOutcome.TerminalFailure(reason, latestPermission);
                return new SubagentResult(CollectOutput(), AcpSubagentOutcome.StopReason(reason), null, diagnostic);
            }
            catch (Exception error)
            {
                diagnostic = AcpSubagentOutcome.DiagnosticText(
                    AcpFailureStage.Prompt, AcpFailureCategory.Unknown, permission: latestPermission);
                Report(spec, error);
                return new SubagentResult(CollectOutput(), SubagentStopReason.Error, null, diagnostic);
            }
        }

        IReadOnlyList<ContentBlock> CollectOutput() => fold.Collect() ?? [];
    }

    /// <summary>ACP 客户端宣告的协议版本（上游 <c>@agentclientprotocol/sdk</c> 的 <c>PROTOCOL_VERSION</c>）。</summary>
    public const int ProtocolVersion = 1;

    private static JsonNode HandleClientRequest(
        AcpRunSpec spec,
        string method,
        JsonObject parameters,
        Action<AcpPermissionDecision> recordPermission)
    {
        if (method != "session/request_permission")
        {
            throw new NotSupportedException(NoPermissionRequest + ": " + method);
        }

        var toolKind = AcpSubagentOutcome.PermissionRequestKind(
            (parameters["toolCall"] as JsonObject)?["kind"] is JsonValue kind
            && kind.TryGetValue<string>(out var raw) ? raw : null);

        if (spec.Permission == AcpSubagentPermissionPolicy.Allow
            && parameters["options"] is JsonArray options)
        {
            foreach (var option in options)
            {
                if (option is not JsonObject item
                    || item["optionId"] is not JsonValue id || !id.TryGetValue<string>(out var optionId)
                    || item["kind"] is not JsonValue kindValue || !kindValue.TryGetValue<string>(out var optionKind)
                    || (optionKind != "allow_once" && optionKind != "allow_always"))
                {
                    continue;
                }
                recordPermission(new AcpPermissionDecision(AcpSubagentPermissionPolicy.Allow, toolKind, "allowed"));
                return new JsonObject
                {
                    ["outcome"] = new JsonObject { ["outcome"] = "selected", ["optionId"] = optionId },
                };
            }
        }

        recordPermission(new AcpPermissionDecision(spec.Permission, toolKind, "denied"));
        return new JsonObject
        {
            ["outcome"] = new JsonObject { ["outcome"] = "cancelled" },
        };
    }

    /// <summary>把本仓内容块投影成 ACP prompt 块；只保留 text 块（同上游 <c>toAcpPrompt</c>）。</summary>
    internal static JsonArray ToAcpPrompt(IReadOnlyList<ContentBlock> prompt)
    {
        var array = new JsonArray();
        foreach (var block in prompt)
        {
            if (block is TextBlock text)
            {
                JsonNode textBlock = new JsonObject { ["type"] = "text", ["text"] = text.Text };
                array.Add(textBlock);
            }
        }
        return array;
    }

    private static async Task<JsonNode?> BoundRequestAsync(
        JsonRpcLineTransport transport, string method, JsonObject parameters, long timeoutMs)
    {
        var abandon = new JsonRpcAbortSignal();
        using var timer = new Timer(
            _ => abandon.Abort(new SdkRequestTimeoutException($"{method} timed out after {timeoutMs}ms")),
            null, timeoutMs, Timeout.Infinite);
        return await transport.RequestAsync(method, parameters, abandon).ConfigureAwait(false);
    }

    private static void Report(AcpRunSpec spec, Exception error)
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
