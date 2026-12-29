using System.Text.Json.Nodes;

using Dsh.Ptc.Runtime;

namespace Dsh.Tools;

/// <summary>控制帧状态机定稿后的结果（不含进程清理与沙箱拒绝归因）。</summary>
public sealed record PtcHostControlResult(
    PtcRunFailure? Failure,
    PtcJsonValue? Value,
    bool ValuePresent,
    IReadOnlyList<string> Logs,
    bool OutputOverflow);

/// <summary>宿主侧控制帧状态机的配置与声明（上游 <c>NodePtcRuntime.execute</c> 的闭包输入）。</summary>
public sealed record PtcHostControlOptions(
    PtcJsonObject BootData,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> Bindings,
    int MaxPendingCalls,
    int MaxMessageBytes,
    int MaxOutputBytes,
    Action? OnSettled = null)
{
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> EmptyBindings { get; } =
        new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal);
}

/// <summary>
/// 宿主侧 PTC 控制帧协议状态机（上游 <c>ptc-runtime-node/src/index.ts</c> 的
/// <c>execute</c> 接收回调与 <c>bindings.ts</c> 的 <c>replyToBinding</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>先 <c>ready</c>、后 <c>boot</c>，任何越序帧都判 protocol 失败。</b>
/// readiness 之前到达的程序帧不会触发宿主绑定；boot 帧通过 <c>send</c> 接缝发出，
/// 其写失败同样折成 protocol 失败。
/// </para>
/// <para>
/// <b>绑定调用按程序侧单调 id 与双重预算收口。</b> id 必须等于 <c>nextId</c> 的安全整数、
/// 成员必须在已声明表里（<c>Object.hasOwn</c> 语义，不查原型）、参数必须是无损 JSON；
/// 在途调用数与在途帧字节共用上限，超限直接判 protocol 失败且不调用绑定函数。
/// 绑定解析非无损（<c>undefined</c>／非有限数）折成程序可见的 <c>ok:false</c> 回复，
/// 不污染输出；程序定稿后迟到的回复一律不发布。
/// </para>
/// <para>
/// <b>形状差：进程生命周期与输出流不在本状态机内。</b> 上游 <c>execute</c> 还编排
/// <c>SubprocessHandle</c> 的 stdout/stderr 解码、三级拆卸、沙箱拒绝归因与超时计时；
/// 本类只钉住控制帧协议语义， solicit 的发送由 <see cref="PtcHostControlOptions.BootData"/>
/// 与 <c>send</c> 接缝承接，I/O 失败在 readiness 之前交给进程结果仲裁。
/// </para>
/// </remarks>
public sealed class PtcHostControl
{
    private readonly PtcHostControlOptions _options;
    private readonly Func<PtcJsonValue, Task> _send;
    private readonly OutputLedger _ledger;
    private readonly List<string> _logs = [];
    private readonly Lock _gate = new();
    private readonly List<PtcJsonValue> _sent = [];
    private long _nextId = 1;
    private int _pending;
    private int _pendingBytes;
    private bool _outputOverflow;
    private PtcRunFailure? _terminalFailure;
    private PtcJsonValue? _terminalValue;
    private bool _terminalValuePresent;
    private string? _overflowText;

    public PtcHostControl(PtcHostControlOptions options, Func<PtcJsonValue, Task> send)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(send);
        _options = options;
        _send = send;
        _ledger = new OutputLedger(options.MaxOutputBytes);
    }

    public bool Ready { get; private set; }

    public bool Settled { get; private set; }

    public PtcHostControlResult? Result { get; private set; }

    /// <summary>程序终帧携带的原始失败；外层输出溢出只改写 <see cref="Result"/>，不改写这里的归因文本。</summary>
    public PtcRunFailure? TerminalFailure
    {
        get { lock (_gate) return _terminalFailure; }
    }

    public IReadOnlyList<string> Logs => _logs;

    public IReadOnlyList<PtcJsonValue> Sent => _sent;

    /// <summary>处理一帧来自程序的控制消息；<paramref name="bytes"/> 是该帧的 JSON body 字节数。</summary>
    public void HandleFrame(PtcJsonValue raw, int bytes)
    {
        if (Settled) return;
        if (!Ready)
        {
            if (raw is PtcJsonObject { Entries: { } entries } &&
                entries.TryGetValue("type", out var kind) &&
                kind is PtcJsonString { Value: "ready" })
            {
                Ready = true;
                _ = SendAsync(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
                {
                    ["type"] = new PtcJsonString("boot"),
                    ["data"] = _options.BootData,
                }));
                return;
            }

            ProtocolFailure("program frame arrived before bootstrap readiness");
            return;
        }

        if (raw is not PtcJsonObject obj ||
            !obj.Entries.TryGetValue("type", out var typeValue) ||
            typeValue is not PtcJsonString type)
        {
            ProtocolFailure("invalid control frame");
            return;
        }

        switch (type.Value)
        {
            case "log":
                if (!obj.Entries.TryGetValue("text", out var textValue) || textValue is not PtcJsonString text)
                {
                    ProtocolFailure("invalid log frame");
                    return;
                }
                Admit(text.Value);
                return;

            case "output-limit":
                _outputOverflow = true;
                Finish(new PtcRunFailure(PtcFailureKind.OutputLimit,
                    $"outer output exceeded {_options.MaxOutputBytes} bytes"), null, false);
                return;

            case "done":
                HandleDone(obj);
                return;

            case "call":
                HandleCall(obj, bytes);
                return;

            default:
                ProtocolFailure("unknown control message");
                return;
        }
    }

    /// <summary>控制通道失败回调：<c>protocol</c> 永远失败，<c>io</c> 在 readiness 之后才定稿为进程退出。</summary>
    public void ChannelFailure(Exception error, JsonChannelFailureKind kind)
    {
        if (Settled) return;
        if (kind == JsonChannelFailureKind.Protocol) ProtocolFailure(error.Message);
        else if (Ready) Finish(new PtcRunFailure(PtcFailureKind.WorkerExit, error.Message), null, false);
    }

    /// <summary>解析一次宿主绑定调用，输出上游 <c>reply</c> 帧（上游 <c>replyToBinding</c>）。</summary>
    public static async Task<PtcJsonObject> ReplyToBindingAsync(
        long id,
        Func<PtcJsonValue, Task<PtcJsonValue?>>? binding,
        PtcJsonValue args)
    {
        try
        {
            if (binding is null)
            {
                throw new InvalidOperationException("binding is unavailable in this evaluation; reacquire the current tool");
            }

            var value = await binding(args).ConfigureAwait(false);
            if (!IsLossless(value))
            {
                throw new InvalidOperationException("binding resolution must be lossless JSON");
            }

            return Object(
                ("type", new PtcJsonString("reply")),
                ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(true)),
                ("value", value!));
        }
        catch (Exception error)
        {
            return Object(
                ("type", new PtcJsonString("reply")),
                ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(false)),
                ("message", new PtcJsonString(error.Message)));
        }
    }

    /// <summary>值与全部嵌套成员是否为无损 JSON（上游 <c>snapshotJsonValue</c> 的可观察面）。</summary>
    public static bool IsLossless(PtcJsonValue? value) => value switch
    {
        null or PtcJsonUndefined => false,
        PtcJsonNumber number => double.IsFinite(number.Value),
        PtcJsonArray array => array.Items.All(IsLossless),
        PtcJsonObject obj => obj.Entries.Values.All(IsLossless),
        PtcJsonBool or PtcJsonString or PtcJsonNull => true,
        _ => false,
    };

    private void HandleDone(PtcJsonObject obj)
    {
        if (obj.Entries.TryGetValue("error", out var errorValue))
        {
            if (errorValue is not PtcJsonObject errorObj ||
                !errorObj.Entries.TryGetValue("kind", out var kindValue) ||
                kindValue is not PtcJsonString { Value: "exception" or "invalid-output" or "output-limit" } kind ||
                !errorObj.Entries.TryGetValue("message", out var messageValue) ||
                messageValue is not PtcJsonString message)
            {
                ProtocolFailure("invalid terminal error");
                return;
            }

            var failureKind = kind.Value switch
            {
                "exception" => PtcFailureKind.Exception,
                "invalid-output" => PtcFailureKind.InvalidOutput,
                _ => PtcFailureKind.OutputLimit,
            };
            if (failureKind == PtcFailureKind.OutputLimit) _outputOverflow = true;
            Finish(new PtcRunFailure(failureKind, message.Value), null, false);
            return;
        }

        if (!obj.Entries.TryGetValue("value", out var value))
        {
            Finish(null, null, false);
            return;
        }

        if (!IsLossless(value))
        {
            Finish(new PtcRunFailure(PtcFailureKind.InvalidOutput, "program completion must be lossless JSON"), null, false);
            return;
        }

        Finish(null, value, true);
    }

    private void HandleCall(PtcJsonObject obj, int bytes)
    {
        if (!obj.Entries.TryGetValue("id", out var idValue) ||
            idValue is not PtcJsonNumber { Value: var idNumber } ||
            !IsSafeInteger(idNumber) || idNumber != _nextId ||
            !obj.Entries.TryGetValue("global", out var globalValue) ||
            globalValue is not PtcJsonString global ||
            !obj.Entries.TryGetValue("name", out var nameValue) ||
            nameValue is not PtcJsonString name)
        {
            ProtocolFailure("invalid binding call identity");
            return;
        }

        _nextId += 1;
        var fn = _options.Bindings.TryGetValue(global.Value, out var members) &&
                 members.TryGetValue(name.Value, out var found)
            ? found
            : null;
        if (fn is null)
        {
            ProtocolFailure("program requested an undeclared binding");
            return;
        }

        if (!obj.Entries.TryGetValue("args", out var args) || !IsLossless(args))
        {
            ProtocolFailure("binding arguments must be lossless JSON");
            return;
        }

        if (++_pending > _options.MaxPendingCalls || (_pendingBytes += bytes) > _options.MaxMessageBytes)
        {
            _pending -= 1;
            _pendingBytes -= bytes;
            ProtocolFailure("pending binding calls exceed configured limits");
            return;
        }

        var id = (long)idNumber;
        _ = DispatchAsync(id, fn, args, bytes);
    }

    private async Task DispatchAsync(long id, Func<PtcJsonValue, Task<PtcJsonValue?>> fn, PtcJsonValue args, int bytes)
    {
        PtcJsonObject reply;
        try
        {
            reply = await ReplyToBindingAsync(id, fn, args).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            ProtocolFailure(error.Message);
            return;
        }
        finally
        {
            _pending -= 1;
            _pendingBytes -= bytes;
        }

        if (!Settled) await SendAsync(reply).ConfigureAwait(false);
    }

    private async Task SendAsync(PtcJsonValue message)
    {
        try
        {
            await _send(message).ConfigureAwait(false);
            _sent.Add(message);
        }
        catch (Exception error)
        {
            ProtocolFailure(error.Message);
        }
    }

    /// <summary>把一条文本纳入与 <c>log</c> 控制帧同一份外层输出账本（stdout/stderr 解码后走这里）。</summary>
    public void Admit(string text)
    {
        // 原始 stdout/stderr 各自在独立泵线程上到达，log 帧在控制读线程上到达；
        // 上游 JS 单线程事件循环天然串行，本仓必须用锁串行化同一份账本与日志表。
        lock (_gate)
        {
            if (_outputOverflow) return;
            if (!_ledger.Admit(text, _logs))
            {
                _outputOverflow = true;
                Finish(new PtcRunFailure(PtcFailureKind.OutputLimit,
                    $"outer output exceeded {_options.MaxOutputBytes} bytes"), null, false, overflowText: text);
            }
        }
    }

    private void ProtocolFailure(string message) =>
        Finish(new PtcRunFailure(PtcFailureKind.Protocol, message), null, false);

    /// <summary>
    /// 排空完成后的重定稿（上游 <c>index.ts:171-181</c>：<c>finish</c> 先 <c>await stop()</c> 再按最终
    /// <c>logs</c> 与 <c>outputOverflow</c> 构造结论）。原始 stdout/stderr 在终止排空期间到达并进入
    /// 输出账本后，由宿主在排空收口后调用本方法刷新 <see cref="Result"/>，不再次触发 <c>OnSettled</c>。
    /// <paramref name="hostFailure"/> 用于宿主侧超时／取消／清理失败且程序从未发过终帧的情形：
    /// 上游同样以已接纳的 <c>logs</c> 加失败诊断结算，不能因为 <c>Result</c> 尚为空就把先前日志丢掉。
    /// </summary>
    public void RecalculateResult(PtcRunFailure? hostFailure = null)
    {
        lock (_gate)
        {
            if (!Settled)
            {
                if (hostFailure is null) return;
                Settled = true;
                _terminalFailure = hostFailure;
                _terminalValue = null;
                _terminalValuePresent = false;
                _overflowText = null;
            }
            var limitLogs = _overflowText is null ? _logs : [.. _logs, _overflowText];
            var finalized = _outputOverflow
                ? _ledger.Limit(limitLogs)
                : _terminalFailure is not null
                    ? _ledger.Failure(_logs, _terminalFailure)
                    : _ledger.Success(_logs, _terminalValuePresent && _terminalValue is not null ? ToJsonNode(_terminalValue) : null);
            var keepValue = finalized.Error is null && finalized.HasValue && _terminalValue is not null;
            Result = new PtcHostControlResult(
                finalized.Error,
                keepValue ? _terminalValue : null,
                keepValue,
                finalized.Logs,
                _outputOverflow || finalized.Error?.Kind == PtcFailureKind.OutputLimit);
        }
    }

    private void Finish(PtcRunFailure? failure, PtcJsonValue? value, bool valuePresent, string? overflowText = null)
    {
        if (Settled)
        {
            // 排空期间到达的原始输出触发外层溢出：记下触发文本，由 RecalculateResult 重定为 output-limit。
            if (overflowText is not null) _overflowText = overflowText;
            return;
        }

        Settled = true;
        _terminalFailure = failure;
        _terminalValue = value;
        _terminalValuePresent = valuePresent;
        _overflowText = overflowText;

        // 定稿统一走 OutputLedger：完成值塞不进剩余预算时降级成 output-limit，
        // 与上游 output.success / output.failure / output.limit 三支逐字同形。
        // 外层溢出时把触发溢出的那条文本一并送进 Limit，保留尽量多的前缀（上游 [...logs, text]）。
        RecalculateResult();
        _options.OnSettled?.Invoke();
    }

    private static JsonNode? ToJsonNode(PtcJsonValue value) =>
        JsonNode.Parse(PtcJsonValueBytes.Serialize(value));

    private static PtcJsonObject Object(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    internal static bool IsSafeInteger(double value) =>
        double.IsFinite(value) && value == Math.Floor(value) && Math.Abs(value) <= 9_007_199_254_740_991d;
}
