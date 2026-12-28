namespace Dsh.Tools;

using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Session;

/// <summary>持久内核控制帧状态机的静态输入与宿主接缝（上游 <c>persistent.ts</c> 的 <c>Kernel</c> 闭包）。</summary>
/// <param name="Config">已校验的节点配置与预算。</param>
/// <param name="Send">把一帧 JSON 写入受管控制通道（发送失败折成 protocol 失败）。</param>
/// <param name="StopAsync">终止保留进程并排空输出；返回是否干净收口。</param>
/// <param name="YieldFrames">终端控制帧与进程退出通知之间的让路接缝（上游 <c>setImmediate</c>）。</param>
/// <param name="Delay">wall timer 接缝（上游 <c>setTimeout</c>）。</param>
/// <param name="DeadlineDelay">可观察求值结算取消的 wall timer 接缝；缺省退回带令牌的 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>。</param>
/// <param name="OnSettled">一次求值定稿后的通知。</param>
/// <param name="Warn">空闲失败与停机失败告警接缝（上游 <c>ctx.logger.warn</c>）。</param>
public sealed record PtcPersistentKernelControlOptions(
    PtcNodeConfig Config,
    Func<PtcJsonValue, Task> Send,
    Func<PtcRunFailure?, Task<bool>> StopAsync,
    Func<Task>? YieldFrames = null,
    Func<TimeSpan, Task>? Delay = null,
    Func<TimeSpan, CancellationToken, Task>? DeadlineDelay = null,
    Action<PtcRunResult>? OnSettled = null,
    Action<string>? Warn = null);

/// <summary>
/// 持久内存 REPL 的宿主侧控制帧状态机（上游 <c>ptc-runtime-node/src/persistent.ts</c> 的
/// <c>Kernel.receive</c>／<c>dispatch</c>／<c>evaluate</c>／<c>finish</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>与 per-call 的两处形状差：</b> ① <c>ready</c> 握手在整个进程生命周期里只做一次，
/// 之后每次求值由宿主发 <c>{type:'run', id, cwd, data}</c>，子程序以
/// <c>{id, payload}</c> 信封回帧；② 绑定调用 id 跨求值单调递增，终止/丢弃/无归属者才停机，
/// 普通完成保留进程与变量。
/// </para>
/// <para>
/// <b>全部程序帧都由宿主验证。</b> 信封 id、payload 形态、无损 wire、单调调用 id、
/// 在途调用数与帧字节预算任一不符即判 protocol 失败并调用 <see cref="PtcPersistentKernelControlOptions.StopAsync"/>。
/// </para>
/// <para>
/// <b>形状差：不内嵌 TypeScript 剥离器，也不持有真 OS 进程。</b> 进程启动、stdout/stderr
/// 解码与退出观察由宿主注入本控制状态机；本类只钉住持久控制帧协议与求值结算语义。
/// </para>
/// </remarks>
public sealed class PtcPersistentKernelControl(PtcPersistentKernelControlOptions options)
{
    private sealed class Evaluation(
        PtcRunSpec spec,
        string code,
        int id,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> bindings,
        IReadOnlyDictionary<string, PtcBindingErrorClass> errorClasses,
        OutputLedger ledger)
    {
        public PtcRunSpec Spec { get; } = spec;

        public string Code { get; } = code;

        public int Id { get; } = id;

        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> Bindings { get; } = bindings;

        public IReadOnlyDictionary<string, PtcBindingErrorClass> ErrorClasses { get; } = errorClasses;

        public OutputLedger Ledger { get; } = ledger;

        public List<string> Logs { get; } = [];

        public bool OutputOverflow { get; set; }

        public int Pending { get; set; }

        public int PendingBytes { get; set; }

        public TaskCompletionSource<PtcRunResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenRegistration AbortRegistration { get; set; }

        public CancellationTokenSource DeadlineCts { get; } = new();
    }

    private readonly PtcPersistentKernelControlOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly List<PtcJsonValue> _sent = [];
    private int _nextEvaluation = 1;
    private long _nextCall = 1;
    private string _stderr = string.Empty;
    private Evaluation? _active;
    private Task<bool>? _stopTask;
    private bool _closed;

    public bool Ready { get; private set; }

    public bool Settled => _active is null;

    public IReadOnlyList<PtcJsonValue> Sent => _sent;

    public long NextCall => _nextCall;

    public string Stderr => _stderr;

    /// <summary>开始一次求值，回报其最终结论；readiness 之前到达的求值会在握手后派发。</summary>
    public async Task<PtcRunResult> BeginAsync(
        PtcRunSpec spec,
        string code,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> bindings,
        IReadOnlyDictionary<string, PtcBindingErrorClass>? errorClasses = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(bindings);
        if (_active is not null)
        {
            throw new InvalidOperationException("persistent PTC does not accept concurrent runs for one state owner");
        }

        // 上游 evaluate() 每次求值开始时清空 stderr 尾窗；空闲期字节只更新尾窗不进账本。
        _stderr = string.Empty;
        var maxOutputBytes = checked((int)_options.Config.MaxOutputBytes);
        var evaluation = new Evaluation(
            spec,
            code,
            _nextEvaluation++,
            bindings,
            errorClasses ?? new Dictionary<string, PtcBindingErrorClass>(StringComparer.Ordinal),
            new OutputLedger(maxOutputBytes, $"retained variables were cleared; outer output exceeded {maxOutputBytes} bytes"));
        _active = evaluation;

        if (spec.Request.Signal is { } signal)
        {
            evaluation.AbortRegistration = signal.Token.Register(() =>
                Finish(evaluation, new PtcRunFailure(PtcFailureKind.Abort,
                    "execution canceled; retained variables were cleared"), null, discard: true));
        }

        if (spec.Request.Signal?.IsAborted == true)
        {
            Finish(evaluation, new PtcRunFailure(PtcFailureKind.Abort,
                "execution canceled; retained variables were cleared"), null, discard: true);
            return await evaluation.Completion.Task.ConfigureAwait(false);
        }

        if (spec.TimeoutMs is { } deadlineMs)
        {
            var span = TimeSpan.FromMilliseconds(deadlineMs);
            var timer = _options.DeadlineDelay is not null
                ? _options.DeadlineDelay(span, evaluation.DeadlineCts.Token)
                : _options.Delay is not null
                    ? _options.Delay(span)
                    : Task.Delay(span, evaluation.DeadlineCts.Token);
            _ = timer.ContinueWith(
                task =>
                {
                    if (task.IsCanceled || !ReferenceEquals(_active, evaluation)) return;
                    Finish(evaluation, new PtcRunFailure(PtcFailureKind.Timeout,
                        $"execution deadline reached ({deadlineMs}ms); retained variables were cleared"), null, discard: true);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        if (Ready) Dispatch(evaluation);
        return await evaluation.Completion.Task.ConfigureAwait(false);
    }

    /// <summary>处理控制通道收到的一帧 JSON；字节数用于绑定调用帧预算。</summary>
    public void HandleFrame(PtcJsonValue raw, int bytes)
    {
        if (!Ready)
        {
            if (raw is PtcJsonObject { Entries: { } entries } &&
                entries.TryGetValue("type", out var kind) &&
                kind is PtcJsonString { Value: "ready" })
            {
                Ready = true;
                if (_active is { } waiting) Dispatch(waiting);
                return;
            }

            ProtocolFailure("expected persistent PTC readiness");
            return;
        }

        var evaluation = _active;
        if (evaluation is null)
        {
            ProtocolFailure("frame arrived without an active PTC evaluation");
            return;
        }

        if (raw is not PtcJsonObject obj ||
            !obj.Entries.TryGetValue("id", out var idValue) ||
            idValue is not PtcJsonNumber { Value: var evaluationId } ||
            !PtcHostControl.IsSafeInteger(evaluationId) ||
            evaluationId != evaluation.Id ||
            !obj.Entries.TryGetValue("payload", out var payloadValue) ||
            payloadValue is not PtcJsonObject payload)
        {
            ProtocolFailure("frame does not belong to the active PTC evaluation");
            return;
        }

        if (!payload.Entries.TryGetValue("type", out var typeValue) ||
            typeValue is not PtcJsonString type)
        {
            ProtocolFailure("unknown persistent PTC message");
            return;
        }

        switch (type.Value)
        {
            case "log":
                if (!payload.Entries.TryGetValue("text", out var textValue) ||
                    textValue is not PtcJsonString text)
                {
                    ProtocolFailure("invalid persistent PTC log");
                    return;
                }

                Admit(evaluation, text.Value);
                return;

            case "output-limit":
                Finish(evaluation, new PtcRunFailure(PtcFailureKind.OutputLimit,
                    "output limit exceeded; retained variables were cleared"), null, discard: true);
                return;

            case "done":
                HandleDone(evaluation, payload);
                return;

            case "call":
                HandleCall(evaluation, payload, bytes);
                return;

            default:
                ProtocolFailure("unknown persistent PTC message");
                return;
        }
    }

    /// <summary>把一条原生 stdout/stderr 文本纳入在飞求值的输出账本；空闲期字节忽略。</summary>
    public void Admit(string text, bool trackStderr = false)
    {
        if (trackStderr)
        {
            _stderr = (_stderr + text).LenSliceEnd(checked((int)_options.Config.MaxOutputBytes));
        }

        if (_active is { } evaluation) Admit(evaluation, text);
    }

    /// <summary>控制通道失败回调：<c>protocol</c> 永远失败，<c>io</c> 在握手后折成进程退出。</summary>
    public void ChannelFailure(Exception error, JsonChannelFailureKind kind)
    {
        if (kind == JsonChannelFailureKind.Protocol)
        {
            ProtocolFailure("invalid persistent PTC frame");
        }
        else if (Ready && _active is not null)
        {
            Fail(new PtcRunFailure(PtcFailureKind.WorkerExit,
                $"Node process exited; retained variables were cleared"), "Node process exited");
        }
    }

    /// <summary>进程退出观察：结算在飞求值并清理状态。</summary>
    public void Exit(int? exitCode, string? signal = null)
    {
        var code = exitCode is { } value ? value.ToString() : "null";
        var tail = _stderr.Length > 0 ? $": {_stderr}" : string.Empty;
        var message = $"Node process exited ({code}, signal {signal ?? "null"}){tail}";
        Fail(new PtcRunFailure(PtcFailureKind.WorkerExit,
            $"{message}; retained variables were cleared"), message);
    }

    /// <summary>启动、原生流或 runner 失败：按上游 <c>fail(kind, message)</c> 语义补清理声明并收口。</summary>
    public void WorkerFailure(PtcFailureKind kind, string message) =>
        Fail(new PtcRunFailure(kind, $"{message}; retained variables were cleared"), message);

    /// <summary>卸载时中止在飞求值（上游 <c>dispose()</c> 的 <c>active?.finish(abort)</c>）。</summary>
    public void DisposeActive()
    {
        if (_active is { } evaluation)
        {
            Finish(evaluation, new PtcRunFailure(PtcFailureKind.Abort,
                "PTC environment disposed; retained variables were cleared"), null, discard: true);
        }
    }

    private void Dispatch(Evaluation evaluation)
    {
        // 上游 persistent.ts:109：每次 run 帧都随命名空间声明带上 errorClass 描述符，
        // 子程序据此在 REPL 上下文里安装当前拒绝类（保存的绑定引用按当前求值解析到它）。
        var namespaces = evaluation.Bindings.Select(binding =>
        {
            var descriptor = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["global"] = new PtcJsonString(binding.Key),
                ["names"] = new PtcJsonArray(binding.Value.Keys.Select(name => (PtcJsonValue)new PtcJsonString(name)).ToArray()),
            };
            if (evaluation.ErrorClasses.TryGetValue(binding.Key, out var errorClass))
            {
                descriptor["errorClass"] = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
                {
                    ["name"] = new PtcJsonString(errorClass.Name),
                    ["memberNameProperty"] = new PtcJsonString(errorClass.MemberNameProperty),
                });
            }

            return new PtcJsonObject(descriptor);
        }).ToArray();
        var data = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
        {
            ["code"] = new PtcJsonString(evaluation.Code),
            ["namespaces"] = new PtcJsonArray(namespaces),
            ["maxOutputBytes"] = new PtcJsonNumber(_options.Config.MaxOutputBytes),
        });
        var frame = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
        {
            ["type"] = new PtcJsonString("run"),
            ["id"] = new PtcJsonNumber(evaluation.Id),
            ["cwd"] = new PtcJsonString(evaluation.Spec.Cwd),
            ["data"] = data,
        });
        _ = SendAsync(frame, evaluation);
    }

    private void HandleDone(Evaluation evaluation, PtcJsonObject payload)
    {
        if (payload.Entries.TryGetValue("error", out var errorValue))
        {
            if (errorValue is not PtcJsonObject errorObj ||
                !errorObj.Entries.TryGetValue("kind", out var kindValue) ||
                kindValue is not PtcJsonString { Value: "exception" or "invalid-output" or "output-limit" } kind ||
                !errorObj.Entries.TryGetValue("message", out var messageValue) ||
                messageValue is not PtcJsonString message)
            {
                ProtocolFailure("invalid persistent PTC failure");
                return;
            }

            var failureKind = kind.Value switch
            {
                "exception" => PtcFailureKind.Exception,
                "invalid-output" => PtcFailureKind.InvalidOutput,
                _ => PtcFailureKind.OutputLimit,
            };
            YieldThen(() => Finish(evaluation, new PtcRunFailure(failureKind, message.Value), null,
                discard: failureKind == PtcFailureKind.OutputLimit));
            return;
        }

        if (!payload.Entries.TryGetValue("value", out var wire))
        {
            YieldThen(() => Finish(evaluation, null, null, discard: false));
            return;
        }

        var decoded = wire is PtcJsonArray array ? PtcJsonWireCodec.DecodeTokens(array.Items) : null;
        if (decoded is null)
        {
            YieldThen(() => Finish(evaluation, new PtcRunFailure(PtcFailureKind.InvalidOutput,
                "program completion must be lossless JSON; retained variables were cleared"), null, discard: false));
            return;
        }

        YieldThen(() => Finish(evaluation, null, decoded, discard: false));
    }

    private void HandleCall(Evaluation evaluation, PtcJsonObject payload, int bytes)
    {
        if (!payload.Entries.TryGetValue("id", out var idValue) ||
            idValue is not PtcJsonNumber { Value: var idNumber } ||
            !PtcHostControl.IsSafeInteger(idNumber) ||
            idNumber != _nextCall ||
            !payload.Entries.TryGetValue("global", out var globalValue) ||
            globalValue is not PtcJsonString global ||
            !payload.Entries.TryGetValue("name", out var nameValue) ||
            nameValue is not PtcJsonString name)
        {
            ProtocolFailure("invalid persistent PTC binding identity");
            return;
        }

        _nextCall += 1;
        var args = payload.Entries.TryGetValue("args", out var argsValue) && argsValue is PtcJsonArray argsArray
            ? PtcJsonWireCodec.DecodeTokens(argsArray.Items)
            : null;
        if (args is null)
        {
            ProtocolFailure("binding arguments must be lossless JSON");
            return;
        }

        if (++evaluation.Pending > _options.Config.MaxPendingCalls ||
            (evaluation.PendingBytes += bytes) > _options.Config.MaxMessageBytes)
        {
            evaluation.Pending -= 1;
            evaluation.PendingBytes -= bytes;
            ProtocolFailure("pending binding calls exceed configured limits");
            return;
        }

        var fn = evaluation.Bindings.TryGetValue(global.Value, out var members) &&
                 members.TryGetValue(name.Value, out var found)
            ? found
            : null;
        var id = (long)idNumber;
        _ = DispatchBindingAsync(evaluation, id, fn, args, bytes);
    }

    private async Task DispatchBindingAsync(
        Evaluation evaluation,
        long id,
        Func<PtcJsonValue, Task<PtcJsonValue?>>? fn,
        PtcJsonValue args,
        int bytes)
    {
        PtcJsonObject reply;
        try
        {
            reply = await PtcHostControl.ReplyToBindingAsync(id, fn, args).ConfigureAwait(false);
        }
        finally
        {
            evaluation.Pending -= 1;
            evaluation.PendingBytes -= bytes;
        }

        if (ReferenceEquals(_active, evaluation))
        {
            await SendAsync(PtcHostExecution.EncodeWireFrame(reply), evaluation).ConfigureAwait(false);
        }
    }

    private void Admit(Evaluation evaluation, string text)
    {
        if (evaluation.OutputOverflow) return;
        if (!evaluation.Ledger.Admit(text, evaluation.Logs))
        {
            evaluation.Logs.Add(text);
            evaluation.OutputOverflow = true;
            Finish(evaluation, new PtcRunFailure(PtcFailureKind.OutputLimit,
                "output limit exceeded; retained variables were cleared"), null, discard: true);
        }
    }

    private void ProtocolFailure(string message) =>
        Fail(new PtcRunFailure(PtcFailureKind.Protocol, $"{message}; retained variables were cleared"), message);

    private void Fail(PtcRunFailure failure, string? rawMessage = null)
    {
        if (_active is { } evaluation)
        {
            Finish(evaluation, failure, null, discard: true);
        }
        else
        {
            // 上游 fail()：空闲期告警原始诊断（不带清理声明），再停机收口并告警停机失败。
            if (!_closed) _options.Warn?.Invoke(rawMessage ?? failure.Message);
            _ = StopAsync(failure).ContinueWith(
                task =>
                {
                    if (task.IsFaulted)
                    {
                        _options.Warn?.Invoke(PtcHostExecution.MessageOf(task.Exception!.GetBaseException()));
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>上游 <c>stop()</c> 的幂等停机缓存：重复停机请求共用同一次收口。</summary>
    private async Task<bool> StopAsync(PtcRunFailure? failure)
    {
        if (_stopTask is { } cached) return await cached.ConfigureAwait(false);
        _closed = true;
        var task = _options.StopAsync(failure);
        _stopTask = task;
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch
        {
            // 上游 stop() 在失败时清掉 stopped 槽以允许重试。
            if (ReferenceEquals(_stopTask, task)) _stopTask = null;
            throw;
        }
    }

    private void Finish(
        Evaluation evaluation,
        PtcRunFailure? failure,
        PtcJsonValue? value,
        bool discard)
    {
        if (!ReferenceEquals(_active, evaluation)) return;
        _active = null;
        // 上游 persistent.ts:130 的 clearTimeout(timer)：结算即取消本次求值的死线计时器。
        evaluation.DeadlineCts.Cancel();
        evaluation.AbortRegistration.Dispose();

        var outcome = evaluation.OutputOverflow || failure?.Kind == PtcFailureKind.OutputLimit
            ? evaluation.Ledger.Limit(evaluation.OutputOverflow
                ? [.. evaluation.Logs, evaluation.Logs[^1]]
                : evaluation.Logs)
            : failure is not null
                ? evaluation.Ledger.Failure(evaluation.Logs, failure)
                : evaluation.Ledger.Success(
                    evaluation.Logs,
                    value is not null ? JsonNode.Parse(PtcJsonValueBytes.Serialize(value)) : null);
        var keepValue = outcome.Error is null && outcome.HasValue && value is not null;
        var result = new PtcRunResult(
            outcome.Logs,
            keepValue ? JsonNode.Parse(PtcJsonValueBytes.Serialize(value!)) : null,
            Error: outcome.Error,
            ValuePresent: keepValue ? true : null);

        var shouldStop = discard || outcome.Error?.Kind == PtcFailureKind.OutputLimit ||
            evaluation.Spec.Request.StateOwner is null;
        _ = SettleAsync(evaluation, result, shouldStop ? StopAsync(outcome.Error) : Task.FromResult(true));
    }

    private async Task SettleAsync(Evaluation evaluation, PtcRunResult outcome, Task<bool> cleanup)
    {
        try
        {
            var drained = await cleanup.ConfigureAwait(false);
            if (!drained)
            {
                outcome = evaluation.Ledger.Failure(evaluation.Logs,
                    new PtcRunFailure(PtcFailureKind.WorkerExit,
                        "managed process exited but its output did not drain cleanly"));
            }
        }
        catch (Exception error)
        {
            outcome = evaluation.Ledger.Failure(evaluation.Logs,
                new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"managed process cleanup failed: {PtcHostExecution.MessageOf(error)}"));
        }

        evaluation.Completion.TrySetResult(outcome);
        evaluation.DeadlineCts.Dispose();
        _options.OnSettled?.Invoke(outcome);
    }

    private void YieldThen(Action action)
    {
        var yield = _options.YieldFrames;
        if (yield is null)
        {
            action();
            return;
        }

        _ = yield().ContinueWith(
            _ => action(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task SendAsync(PtcJsonValue frame, Evaluation evaluation)
    {
        try
        {
            await _options.Send(frame).ConfigureAwait(false);
            _sent.Add(frame);
        }
        catch (Exception error)
        {
            Finish(evaluation, new PtcRunFailure(PtcFailureKind.Protocol,
                $"control output exceeds limit or failed: {error.Message}; retained variables were cleared"),
                null, discard: true);
        }
    }
}

internal static class PersistentTextExtensions
{
    public static string LenSliceEnd(this string text, int maxLength) =>
        text.Length <= maxLength ? text : text[(text.Length - maxLength)..];
}
