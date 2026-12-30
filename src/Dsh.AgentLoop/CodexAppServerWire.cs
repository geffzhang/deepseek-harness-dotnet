namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Protocol;

/// <summary>
/// Codex app-server 0.153.4 协议适配器（上游 <c>subagent-codex/src/wire.ts</c> 的
/// <c>CodexAppServerWire</c>）。
/// </summary>
/// <remarks>
/// 帧层复用 <see cref="JsonRpcLineTransport"/>；本类只拥有产品方法、当前线程/回合关联、
/// 无人值守审批应答与终局答案选择，不暴露通用请求面（同上游的封闭契约）。
/// </remarks>
public sealed class CodexAppServerWire
{
    private const string ClientClosed = "subagent-codex: app-server protocol stream closed";

    private readonly IJsonRpcInput _input;
    private readonly JsonRpcLineTransport _transport;
    private readonly CodexSubagentPermissionMode _permissionMode;
    private readonly string? _model;
    private readonly TaskCompletionSource<Exception> _fatal =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private readonly List<EarlyNotification> _earlyTurnNotifications = [];

    private string? _threadId;
    private string? _turnId;
    private string? _pendingTurnId;
    private TaskCompletionSource<Completion>? _turnCompleted;
    private string? _lastFinalAnswer;
    private string? _lastPartialAnswer;
    private string? _lastUnphasedAnswer;
    private string? _diagnostic;
    private CodexWireFailureFacts? _failure;
    private int _diagnosticOrder;
    private int _observationOrder;
    private PendingDiagnostic? _pendingDiagnostic;
    private bool _inputEnded;
    private bool _terminalObserved;
    private bool _closed;

    public CodexAppServerWire(
        IJsonRpcInput input,
        IJsonRpcOutput output,
        CodexSubagentPermissionMode permissionMode,
        string? model = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        _input = input;
        _permissionMode = permissionMode;
        _model = model;
        _transport = new JsonRpcLineTransport(input, output);
        _ = _fatal.Task.ContinueWith(static finished => _ = finished.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

        _transport.OnRequest((method, parameters) =>
        {
            try
            {
                return HandleServerRequestAsync(method, parameters);
            }
            catch (Exception error)
            {
                Fail(error);
                return Task.FromException<JsonNode?>(error);
            }
        });
        _transport.OnNotification((method, parameters) =>
        {
            try
            {
                HandleNotification(method, parameters);
            }
            catch (Exception error)
            {
                Fail(error);
            }
        });
        _input.Error += OnInputError;
        _input.End += OnInputEnd;
    }

    /// <summary>开始读取 app-server 帧。</summary>
    public void Start() => _transport.Start();

    /// <summary>协议输出是否在终局回合通知之前结束（上游 <c>endedBeforeTerminal</c>）。</summary>
    public bool EndedBeforeTerminal()
    {
        lock (_gate) return _inputEnded && !_terminalObserved;
    }

    /// <summary>做 <c>initialize</c> / <c>initialized</c> 握手。</summary>
    public async Task InitializeAsync(CancellationToken cancellation)
    {
        var response = await RequestGuardedAsync(
            signal => _transport.RequestAsync("initialize", new JsonObject
            {
                ["clientInfo"] = new JsonObject
                {
                    ["name"] = "deepseek-harness",
                    ["title"] = "DeepSeek Harness",
                    ["version"] = "0.0.1",
                },
                ["capabilities"] = new JsonObject
                {
                    ["experimentalApi"] = false,
                    ["requestAttestation"] = false,
                },
            }, signal), cancellation).ConfigureAwait(false);
        RequireObject(response, "initialize response");
        _transport.Notify("initialized");
        var flush = _transport.FlushAsync();
        var flushWinner = await Task.WhenAny(_fatal.Task, flush).ConfigureAwait(false);
        if (flushWinner == _fatal.Task) throw await _fatal.Task.ConfigureAwait(false);
        await flush.ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
    }

    /// <summary>创建本次运行私有的瞬时线程并记下身份（上游 <c>startThread</c>）。</summary>
    public async Task StartThreadAsync(string cwd, CancellationToken cancellation)
    {
        var parameters = new JsonObject
        {
            ["cwd"] = cwd,
            ["ephemeral"] = true,
        };
        if (_model is not null) parameters["model"] = _model;
        foreach (var (key, value) in CodexSubagentOutcome.ThreadPermissionParams(_permissionMode))
        {
            parameters[key] = value?.DeepClone();
        }
        var response = RequireObject(
            await RequestGuardedAsync(
                signal => _transport.RequestAsync("thread/start", parameters, signal), cancellation).ConfigureAwait(false),
            "thread/start response");
        var thread = RequireObject(response["thread"], "thread/start thread");
        var id = RequireText(thread["id"], "thread/start thread id");
        if (thread["ephemeral"] is not JsonValue ephemeral || !ephemeral.TryGetValue<bool>(out var isEphemeral)
            || !isEphemeral)
        {
            throw new InvalidOperationException("subagent-codex: app-server did not create an ephemeral thread");
        }
        lock (_gate) _threadId = id;
    }

    /// <summary>提交纯文本任务并等待本线程/回合的权威终局通知（上游 <c>runTurn</c>）。</summary>
    public async Task<SubagentResult> RunTurnAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellation)
    {
        var completion = new TaskCompletionSource<Completion>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _turnCompleted = completion;

        string threadId;
        lock (_gate) threadId = _threadId ?? throw new InvalidOperationException("subagent-codex: thread was not started");

        var input = new JsonArray();
        foreach (var text in texts)
        {
            JsonNode textBlock = new JsonObject
            {
                ["type"] = "text",
                ["text"] = text,
                ["text_elements"] = new JsonArray(),
            };
            input.Add(textBlock);
        }

        JsonNode? response;
        try
        {
            response = await RequestGuardedAsync(
                signal => _transport.RequestAsync("turn/start", new JsonObject
                {
                    ["threadId"] = threadId,
                    ["input"] = input,
                }, signal), cancellation).ConfigureAwait(false);
        }
        catch (Exception)
        {
            RecordFailure(new CodexWireFailureFacts(CodexFailureStage.TurnStart, CodexFailureCategory.Unknown));
            throw;
        }
        var turn = RequireObject(RequireObject(response, "turn/start response")["turn"], "turn/start turn");
        CommitTurnId(RequireText(turn["id"], "turn/start turn id"));

        Completion completed;
        try
        {
            completed = await GuardedAsync(completion.Task, cancellation).ConfigureAwait(false);
        }
        catch (Exception)
        {
            RecordFailure(new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown));
            throw;
        }
        var terminal = RequireObject(completed.Params["turn"], "turn/completed turn");
        var status = CodexSubagentOutcome.Text(terminal["status"]);
        if (status != "completed")
        {
            var parsed = CodexSubagentOutcome.FailureInfo(terminal);
            RecordFailure(parsed with { Stage = CodexFailureStage.Turn });
            if (parsed.SandboxFailure)
            {
                RecordDiagnostic(
                    "sandbox execution", "failed", "Codex reported a sandbox failure", completed.Order);
            }
            if (parsed.MaxTokens)
            {
                return new SubagentResult(CollectOutput(), SubagentStopReason.MaxTokens);
            }
            var detail = status == "failed" ? ": " + CodexSubagentOutcome.CategoryText(parsed.Category) : "";
            throw new InvalidOperationException($"subagent-codex: Codex turn ended with status {status}{detail}");
        }
        var output = CollectOutput();
        if (output.Count == 0)
        {
            RecordFailure(new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.InvalidResult));
            throw new InvalidOperationException("subagent-codex: Codex completed without an answer");
        }
        return new SubagentResult(output, SubagentStopReason.Completed);
    }

    /// <summary>尽力远端取消；本地结算与进程拆卸始终是权威（上游 <c>interrupt</c>）。</summary>
    public void Interrupt()
    {
        string threadId;
        string turnId;
        lock (_gate)
        {
            if (_threadId is null || _turnId is null || _closed) return;
            (threadId, turnId) = (_threadId, _turnId);
        }
        _ = _transport.RequestAsync("turn/interrupt", new JsonObject
        {
            ["threadId"] = threadId,
            ["turnId"] = turnId,
        }).ContinueWith(static finished => _ = finished.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>选出目前最好的非评论答案；保留原始字节（上游 <c>collectOutput</c>）。</summary>
    public IReadOnlyList<ContentBlock> CollectOutput()
    {
        string? selected;
        lock (_gate) selected = _lastFinalAnswer ?? _lastPartialAnswer ?? _lastUnphasedAnswer;
        return selected is not null && selected.Trim().Length > 0
            ? [new TextBlock(selected)]
            : [];
    }

    /// <summary>最近一次无人值守权限事实（上游 <c>collectDiagnostic</c>）。</summary>
    public string? CollectDiagnostic()
    {
        lock (_gate) return _diagnostic;
    }

    /// <summary>已发布回合的结构化失败事实（上游 <c>collectFailure</c>）。</summary>
    public CodexWireFailureFacts CollectFailure()
    {
        lock (_gate) return _failure ?? new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown);
    }

    /// <summary>摘掉输入监听并拒绝在途请求；幂等（上游 <c>close</c>）。</summary>
    public void Close()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
        }
        _input.End -= OnInputEnd;
        _transport.Close();
    }

    private async Task<T> RequestGuardedAsync<T>(
        Func<JsonRpcAbortSignal, Task<T>> request, CancellationToken cancellation)
    {
        var signal = new JsonRpcAbortSignal();
        using var registration = cancellation.CanBeCanceled
            ? cancellation.Register(() => signal.Abort(new OperationCanceledException(cancellation)))
            : default;
        return await GuardedAsync(request(signal), cancellation).ConfigureAwait(false);
    }

    private async Task<T> GuardedAsync<T>(Task<T> pending, CancellationToken cancellation)
    {
        var winner = await Task.WhenAny(_fatal.Task, pending).ConfigureAwait(false);
        if (winner == _fatal.Task) throw await _fatal.Task.ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return await pending.ConfigureAwait(false);
    }

    private void Fail(Exception error) => _fatal.TrySetException(error);

    private void OnInputError(Exception error) => Fail(error);

    private void OnInputEnd()
    {
        lock (_gate) _inputEnded = true;
        Fail(new InvalidOperationException(ClientClosed));
    }

    private void ObservePendingTurnId(string id)
    {
        if (_turnCompleted is null)
        {
            throw new InvalidOperationException("subagent-codex: app-server referenced a turn before turn/start");
        }
        if (_pendingTurnId is not null && _pendingTurnId != id)
        {
            throw new InvalidOperationException("subagent-codex: app-server referenced conflicting turns");
        }
        _pendingTurnId = id;
    }

    private void CommitTurnId(string id)
    {
        lock (_gate)
        {
            if (_pendingTurnId is not null && _pendingTurnId != id)
            {
                throw new InvalidOperationException("subagent-codex: turn/start response did not match the active turn");
            }
            _turnId = id;
            var pending = _pendingDiagnostic;
            _pendingDiagnostic = null;
            if (pending is not null)
            {
                RecordDiagnostic(pending.Request, pending.Decision, pending.Reason, pending.Order);
            }
            var notifications = _earlyTurnNotifications.ToArray();
            _earlyTurnNotifications.Clear();
            foreach (var notification in notifications)
            {
                HandleNotification(notification.Method, notification.Params, notification.Order);
            }
        }
    }

    /// <summary>校验本回合的 thread/turn 关联；返回是否处于尚未提交的临时回合。</summary>
    private bool ValidateRunIds(JsonObject parameters, bool nullableTurn = false)
    {
        if (CodexSubagentOutcome.Text(parameters["threadId"]) != _threadId)
        {
            throw new InvalidOperationException("subagent-codex: app-server request referenced another thread");
        }
        if (nullableTurn && parameters["turnId"] is null) return false;
        var id = RequireText(parameters["turnId"], "server request turn id");
        if (_turnId is null)
        {
            ObservePendingTurnId(id);
            return true;
        }
        if (id != _turnId)
        {
            throw new InvalidOperationException("subagent-codex: app-server request referenced another turn");
        }
        return false;
    }

    private void RecordRequestDiagnostic(
        bool provisional, string request, string decision, string reason)
    {
        var order = NextObservationOrder();
        if (provisional)
        {
            _pendingDiagnostic = new PendingDiagnostic(order, request, decision, reason);
            return;
        }
        RecordDiagnostic(request, decision, reason, order);
    }

    private void RecordDiagnostic(string request, string decision, string reason, int? order = null)
    {
        var actualOrder = order ?? NextObservationOrder();
        if (actualOrder < _diagnosticOrder) return;
        _diagnosticOrder = actualOrder;
        _diagnostic = CodexSubagentOutcome.UnattendedDiagnostic(
            _permissionMode, request, decision, reason);
    }

    private void RecordFailure(CodexWireFailureFacts facts) => _failure = facts;

    private int NextObservationOrder()
    {
        _observationOrder += 1;
        return _observationOrder;
    }

    private bool RecordDeclinedItem(JsonObject item, int? order = null)
    {
        if (CodexSubagentOutcome.Text(item["type"]) == "commandExecution"
            && CodexSubagentOutcome.Text(item["status"]) == "declined")
        {
            RecordDiagnostic(
                "command execution", "declined",
                "Codex declined the command under the selected permission mode", order);
            return true;
        }
        if (CodexSubagentOutcome.Text(item["type"]) == "fileChange"
            && CodexSubagentOutcome.Text(item["status"]) == "declined")
        {
            RecordDiagnostic(
                "file change", "declined",
                "Codex declined the file change under the selected permission mode", order);
            return true;
        }
        return false;
    }

    private Task<JsonNode?> HandleServerRequestAsync(string method, JsonObject parameters)
    {
        lock (_gate)
        {
            JsonNode? response;
            switch (method)
            {
                case "item/commandExecution/requestApproval":
                {
                    var provisional = ValidateRunIds(parameters);
                    var decision = CodexSubagentOutcome.UnattendedDecision(parameters);
                    RecordRequestDiagnostic(
                        provisional, "command approval", decision == "cancel" ? "cancelled" : "declined",
                        "the provider does not grant interactive approval");
                    response = new JsonObject { ["decision"] = decision };
                    break;
                }
                case "item/fileChange/requestApproval":
                {
                    var provisional = ValidateRunIds(parameters);
                    var decision = CodexSubagentOutcome.UnattendedDecision(parameters);
                    RecordRequestDiagnostic(
                        provisional, "file approval", decision == "cancel" ? "cancelled" : "declined",
                        "the provider does not grant interactive approval");
                    response = new JsonObject { ["decision"] = decision };
                    break;
                }
                case "item/permissions/requestApproval":
                    RecordRequestDiagnostic(
                        ValidateRunIds(parameters), "permission grant", "denied",
                        "the provider grants no additional turn permissions");
                    response = new JsonObject { ["permissions"] = new JsonObject(), ["scope"] = "turn" };
                    break;
                case "item/tool/requestUserInput":
                    RecordRequestDiagnostic(
                        ValidateRunIds(parameters), "user input", "empty response",
                        "the provider does not collect interactive answers");
                    response = new JsonObject { ["answers"] = new JsonObject() };
                    break;
                case "mcpServer/elicitation/request":
                    RecordRequestDiagnostic(
                        ValidateRunIds(parameters, true), "MCP elicitation", "declined",
                        "the provider does not collect interactive MCP input");
                    response = new JsonObject { ["action"] = "decline", ["content"] = null, ["_meta"] = null };
                    break;
                default:
                    throw new NotSupportedException(
                        "subagent-codex: unsupported app-server request " + method);
            }
            return Task.FromResult<JsonNode?>(response);
        }
    }

    private void HandleNotification(string method, JsonObject parameters, int? order = null)
    {
        lock (_gate)
        {
            if (method == "turn/started")
            {
                var threadId = RequireText(parameters["threadId"], "turn/started thread id");
                if (threadId != _threadId) return;
                var turn = RequireObject(parameters["turn"], "turn/started turn");
                if (_turnCompleted is not null && _turnId is null)
                {
                    ObservePendingTurnId(RequireText(turn["id"], "turn/started turn id"));
                }
                return;
            }
            if (method == "item/completed")
            {
                var threadId = RequireText(parameters["threadId"], "item/completed thread id");
                if (threadId != _threadId) return;
                var id = RequireText(parameters["turnId"], "item/completed turn id");
                if (_turnId is null)
                {
                    if (_turnCompleted is not null)
                    {
                        ObservePendingTurnId(id);
                        _earlyTurnNotifications.Add(new EarlyNotification(
                            method, parameters, NextObservationOrder()));
                    }
                    return;
                }
                if (id != _turnId) return;
                var item = RequireObject(parameters["item"], "item/completed item");
                if (RecordDeclinedItem(item, order)) return;
                if (CodexSubagentOutcome.Text(item["type"]) != "agentMessage") return;
                if (item["text"] is not JsonValue textValue || !textValue.TryGetValue<string>(out var text))
                {
                    throw new InvalidOperationException("subagent-codex: app-server returned an invalid agent message");
                }
                var phase = CodexSubagentOutcome.Text(item["phase"]);
                if (phase is null)
                {
                    if (item["phase"] is JsonValue phaseValue && phaseValue.TryGetValue<string>(out var phaseText))
                    {
                        // 空字符串阶段不是合法相位，交给下面的未知相位拒绝。
                        throw new InvalidOperationException(
                            "subagent-codex: app-server returned an unknown agent message phase " + phaseText);
                    }
                    if (item["phase"] is not null)
                    {
                        throw new InvalidOperationException(
                            "subagent-codex: app-server returned an unknown agent message phase");
                    }
                    _lastUnphasedAnswer = text;
                }
                else if (phase == "final_answer") _lastFinalAnswer = text;
                else if (phase == "partial_answer") _lastPartialAnswer = text;
                else if (phase != "commentary")
                {
                    throw new InvalidOperationException(
                        "subagent-codex: app-server returned an unknown agent message phase " + phase);
                }
                return;
            }
            if (method != "turn/completed") return;
            var completedThreadId = RequireText(parameters["threadId"], "turn/completed thread id");
            if (completedThreadId != _threadId) return;
            var terminal = RequireObject(parameters["turn"], "turn/completed turn");
            var turnId = RequireText(terminal["id"], "turn/completed turn id");
            var waiters = _turnCompleted;
            if (waiters is null) return;
            if (_turnId is null)
            {
                ObservePendingTurnId(turnId);
                _earlyTurnNotifications.Add(new EarlyNotification(
                    method, parameters, NextObservationOrder()));
                return;
            }
            if (turnId != _turnId) return;
            _terminalObserved = true;
            var status = CodexSubagentOutcome.Text(terminal["status"]);
            if (status is not ("completed" or "interrupted" or "failed"))
            {
                throw new InvalidOperationException(
                    "subagent-codex: app-server returned invalid terminal turn status " + (status ?? "null"));
            }
            waiters.TrySetResult(new Completion(parameters, order ?? NextObservationOrder()));
        }
    }

    private static JsonObject RequireObject(JsonNode? node, string label) =>
        node is JsonObject value
            ? value
            : throw new InvalidOperationException("subagent-codex: app-server returned invalid " + label);

    private static string RequireText(JsonNode? node, string label) =>
        CodexSubagentOutcome.Text(node)
            ?? throw new InvalidOperationException("subagent-codex: app-server returned invalid " + label);

    private static void Observe(Task task) =>
        _ = task.ContinueWith(static finished => _ = finished.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

    private sealed record Completion(JsonObject Params, int Order);

    private sealed record EarlyNotification(string Method, JsonObject Params, int Order);

    private sealed record PendingDiagnostic(int Order, string Request, string Decision, string Reason);
}
