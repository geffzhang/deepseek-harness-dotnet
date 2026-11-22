using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Dsh.Infra;

namespace Dsh.Tools;

/// <summary>终端帧的类型标签（上游 <c>TerminalFrame.type</c>）。</summary>
public enum TerminalFrameType
{
    /// <summary>一次附着的首个完整屏幕快照。</summary>
    Snapshot,

    /// <summary>有序输出。</summary>
    Output,

    /// <summary>宿主侧状态变化。</summary>
    State,

    /// <summary>输入确认（永不复放）。</summary>
    Ack,
}

/// <summary>宿主拥有的终端状态（上游 <c>WebTerminalInfo</c>）。</summary>
/// <param name="Id">终端身份。</param>
/// <param name="Title">标题。</param>
/// <param name="Shell">shell 配置（上游 <c>TerminalShell</c>：path/args/name 三字段对象）。</param>
/// <param name="Cwd">初始工作目录；shell 内部 cd 不更新此字段。</param>
/// <param name="Cols">列数。</param>
/// <param name="Rows">行数。</param>
/// <param name="State">状态：running / exited / failed。</param>
/// <param name="ExitCode">退出码；未退出为 <see langword="null"/>。</param>
/// <param name="Error">失败原因。</param>
public sealed record WebTerminalInfo(
    string Id,
    string Title,
    TerminalShell Shell,
    string Cwd,
    int Cols,
    int Rows,
    string State,
    int? ExitCode = null,
    string? Error = null);

/// <summary>
/// 一帧终端输出（上游 <c>TerminalFrame</c> 的判别联合）。
/// </summary>
/// <remarks>
/// <b>⚠️ 字节计量按 <c>JSON.stringify(frame)</c> 的全量形状算。</b> 所以这里的字段与声明顺序
/// 必须与上游逐字对应——少一个字段或换个顺序，<see cref="TerminalFollower"/> 的容量判据就会漂。
/// </remarks>
/// <param name="Type">帧类型。</param>
/// <param name="Sequence">序号（快照/output/ack 有）。</param>
/// <param name="Data">输出数据（output 有）。</param>
/// <param name="Screen">屏幕文本（snapshot 有）。</param>
/// <param name="Info">宿主侧状态（snapshot/state 有）。</param>
/// <param name="Writable">是否可写（snapshot/state 有）。</param>
/// <param name="Refusal">拒绝原因（ack 有）：<c>read-only</c> 或 <c>not-running</c>。</param>
public sealed record TerminalFrame(
    TerminalFrameType Type,
    long? Sequence = null,
    string? Data = null,
    string? Screen = null,
    WebTerminalInfo? Info = null,
    bool? Writable = null,
    string? Refusal = null)
{
    /// <summary>一条输入命令的确认（上游 `ack`）。</summary>
    /// <param name="sequence">被确认的命令序号。</param>
    /// <param name="refusal">拒绝原因；为空表示已接受。</param>
    public static TerminalFrame ForAck(long sequence, string? refusal = null) =>
        new(TerminalFrameType.Ack, sequence, Refusal: refusal);

    /// <summary>一帧 output。</summary>
    public static TerminalFrame Output(long sequence, string data) => new(TerminalFrameType.Output, sequence, data);

    /// <summary>一次附着的首个完整屏幕快照。</summary>
    /// <param name="sequence">当前序号。</param>
    /// <param name="screen">屏幕文本。</param>
    /// <param name="info">宿主侧状态。</param>
    /// <param name="writable">本附着是否可写。</param>
    public static TerminalFrame ForSnapshot(long sequence, string screen, WebTerminalInfo info, bool writable) =>
        new(TerminalFrameType.Snapshot, sequence, Screen: screen, Info: info, Writable: writable);

    /// <summary>宿主侧状态变化帧。</summary>
    /// <param name="info">宿主侧状态。</param>
    /// <param name="writable">本附着是否可写。</param>
    public static TerminalFrame ForState(WebTerminalInfo info, bool writable) =>
        new(TerminalFrameType.State, Info: info, Writable: writable);

    /// <summary>
    /// 这一帧的 UTF-8 字节数，按上游 <c>Buffer.byteLength(JSON.stringify(frame))</c> 计。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 键顺序＝声明顺序，且不写空值键。</b> JS 的 <c>JSON.stringify</c> 跳过值为
    /// <see langword="undefined"/> 的键；本仓用可空字段表达"没有这个键"，所以这里逐键判断。
    /// 写成通用序列化器会让某个帧多一个 <c>null</c> 键，字节数就对不上了。
    /// </remarks>
    public int JsonByteLength()
    {
        var text = ToJson();
        return Encoding.UTF8.GetByteCount(text);
    }

    /// <summary>按上游 <c>JSON.stringify</c> 的形状写出这一帧。</summary>
    public string ToJson()
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendKey(builder, "type", Type switch
        {
            TerminalFrameType.Snapshot => "snapshot",
            TerminalFrameType.Output => "output",
            TerminalFrameType.State => "state",
            _ => "ack",
        }, first: true);

        switch (Type)
        {
            case TerminalFrameType.Snapshot:
                AppendKey(builder, "sequence", Sequence!.Value);
                AppendKey(builder, "screen", Screen ?? string.Empty);
                AppendKey(builder, "info", InfoJson(Info!));
                AppendKey(builder, "writable", Writable!.Value);
                break;
            case TerminalFrameType.Output:
                AppendKey(builder, "sequence", Sequence!.Value);
                AppendKey(builder, "data", Data ?? string.Empty);
                break;
            case TerminalFrameType.State:
                AppendKey(builder, "info", InfoJson(Info!));
                AppendKey(builder, "writable", Writable!.Value);
                break;
            default:
                AppendKey(builder, "sequence", Sequence!.Value);
                if (Refusal is not null) AppendKey(builder, "refusal", Refusal);
                break;
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static string ShellJson(TerminalShell shell)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendKey(builder, "path", shell.Path, first: true);
        builder.Append(",\"args\":[");
        for (var index = 0; index < shell.Args.Count; index += 1)
        {
            if (index > 0) builder.Append(',');
            AppendQuoted(builder, shell.Args[index]);
        }

        builder.Append(']');
        AppendKey(builder, "name", shell.Name);
        builder.Append('}');
        return builder.ToString();
    }

    private static void AppendRawValue(StringBuilder builder, string key, string raw)
    {
        AppendQuoted(builder, key);
        builder.Append(':').Append(raw);
    }

    private static string InfoJson(WebTerminalInfo info)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        AppendKey(builder, "id", info.Id, first: true);
        AppendKey(builder, "title", info.Title);
        AppendRawValue(builder, "shell", ShellJson(info.Shell));
        AppendKey(builder, "cwd", info.Cwd);
        AppendKey(builder, "cols", info.Cols);
        AppendKey(builder, "rows", info.Rows);
        AppendKey(builder, "state", info.State);
        if (info.ExitCode is { } exitCode) AppendKey(builder, "exitCode", exitCode);
        else AppendRaw(builder, "exitCode", "null");
        if (info.Error is not null) AppendKey(builder, "error", info.Error);
        builder.Append('}');
        return builder.ToString();
    }

    private static void AppendKey(StringBuilder builder, string key, string value, bool first = false)
    {
        if (!first) builder.Append(',');
        AppendQuoted(builder, key);
        builder.Append(':');
        AppendQuoted(builder, value);
    }

    private static void AppendKey(StringBuilder builder, string key, long value, bool first = false)
    {
        if (!first) builder.Append(',');
        AppendQuoted(builder, key);
        builder.Append(':').Append(value);
    }

    private static void AppendKey(StringBuilder builder, string key, bool value, bool first = false)
    {
        if (!first) builder.Append(',');
        AppendQuoted(builder, key);
        builder.Append(':').Append(value ? "true" : "false");
    }

    private static void AppendRaw(StringBuilder builder, string key, string raw)
    {
        AppendQuoted(builder, key);
        builder.Append(':').Append(raw);
    }

    private static void AppendQuoted(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default: builder.Append(character); break;
            }
        }

        builder.Append('"');
    }
}

/// <summary>
/// 一个远端流代次的**有界输出队列**（上游 <c>api/terminal-controller/src/stream.ts</c> 的
/// <c>TerminalFollower</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 慢消费者显式失败，而不是无限缓冲。</b> 超过 <c>maxBytes</c> 就 <c>fail</c> 掉这一个
/// 附着——它失效不影响终端本身，稍后重新附着会从屏幕快照恢复。
/// <para>
/// <b>⚠️ 三态各自独立：<c>closed</c>（消费者走了）、<c>finished</c>（进程正常结束）、
/// <c>failure</c>（失败）。</b> 判据钉了三处微妙区别：
/// </para>
/// <list type="number">
/// <item>已经 <c>close</c> 或 <c>finish</c> 之后再来的 <c>fail</c> **被忽略**（不把已结束的附着
/// 变成失败）。</item>
/// <item><c>finish</c> 之后来的 <c>fail</c>，**已排队的帧仍要交付完**，然后才抛。</item>
/// <item>消费者提前 <c>return</c>（C# 里是停止枚举）会让附着 <c>close</c>，之后的输出被丢弃。</item>
/// </list>
/// <para>
/// <b>形状差：<c>async generator</c> → <see cref="IAsyncEnumerable{T}"/>，
/// <c>AbortSignal</c> → <see cref="CancellationToken"/>。</b> 上游用
/// <c>signal.addEventListener('abort')</c> 唤醒挂起的读；这里用
/// <see cref="TaskCompletionSource"/> 在同一时刻完成"有数据可按/已结束/已取消"三件事——
/// 因为 C# 的阻塞点在 <see cref="SemaphoreSlim.WaitAsync(CancellationToken)"/> 上，
/// 取消由 token 自己唤醒，不需要额外的监听器。
/// </para>
/// </remarks>
public sealed class TerminalFollower
{
    private readonly Deque<(TerminalFrame Frame, int Bytes)> _queue = new();
    private readonly int _maxBytes;
    private readonly object _gate = new();
    private TaskCompletionSource<bool>? _wake;
    private int _bytes;
    private bool _closed;
    private bool _finished;
    private Exception? _failure;

    /// <summary>本附着最多排队多少 UTF-8 字节。</summary>
    /// <param name="maxBytes">字节上限。</param>
    public TerminalFollower(int maxBytes) => _maxBytes = maxBytes;

    /// <summary>
    /// 当前是否有一个读正挂在唤醒点上。判据用它**观测**"读已挂起"，而不是靠 sleep 猜时序。
    /// </summary>
    public bool IsWaiting
    {
        get
        {
            lock (_gate)
            {
                return _wake is not null;
            }
        }
    }

    /// <summary>本附着是否仍接收输入与输出。</summary>
    public bool Active
    {
        get
        {
            lock (_gate)
            {
                return !_closed && !_finished;
            }
        }
    }

    /// <summary>排入一帧；超过字节上限时让本附着失败。</summary>
    /// <param name="frame">下一帧（有序）。</param>
    public void Push(TerminalFrame frame)
    {
        lock (_gate)
        {
            if (_closed || _finished) return;

            var bytes = frame.JsonByteLength();
            if (_bytes + bytes > _maxBytes)
            {
                FailLocked(new InvalidOperationException(
                    "Terminal output consumer exceeded its buffer; reconnect to recover the current screen"));
                return;
            }

            _queue.PushBack((frame, bytes));
            _bytes += bytes;
            WakeLocked();
        }
    }

    /// <summary>让本附着失败但不停止它的终端；已结束或已关闭时忽略。</summary>
    /// <param name="error">报给已附着消费者的输入或输出失败。</param>
    public void Fail(Exception error)
    {
        lock (_gate)
        {
            FailLocked(error);
        }
    }

    private void FailLocked(Exception error)
    {
        if (_closed || _finished) return;
        _failure = error;
        CloseLocked();
    }

    /// <summary>交付完所有已排队帧之后结束。</summary>
    public void Finish()
    {
        lock (_gate)
        {
            _finished = true;
            WakeLocked();
        }
    }

    /// <summary>停止本附着但不停止它的终端。</summary>
    public void Close()
    {
        lock (_gate)
        {
            CloseLocked();
        }
    }

    private void CloseLocked()
    {
        _closed = true;
        _queue.Clear();
        _bytes = 0;
        WakeLocked();
    }

    private void WakeLocked()
    {
        var wake = _wake;
        _wake = null;
        wake?.TrySetResult(true);
    }

    /// <summary>
    /// 排空直到脱离或失败。
    /// </summary>
    /// <param name="signal">远端代次的取消。</param>
    /// <returns>有序终端帧。</returns>
    public async IAsyncEnumerable<TerminalFrame> Read([EnumeratorCancellation] CancellationToken signal = default)
    {
        try
        {
            // ⚠️ 进入循环**前**就处理已取消的请求：上游在这里就 `if (signal.aborted) abort()`，
            // 于是"已经排了缓冲、但请求一开始就取消了"不会交付任何一帧。
            // 只在挂起处检查会漏掉这一档（缓冲里有货就走不到挂起）。
            if (signal.IsCancellationRequested) yield break;

            while (true)
            {
                TerminalFrame frame;
                lock (_gate)
                {
                    if (_closed) break;

                    // ⚠️ 用 Count 判空，不用 `PopFront() is not null`：本仓 Deque<T> 对
                    // 值类型元组的 `T?` 不是 Nullable<T>，判空会失效。
                    if (_queue.Count > 0)
                    {
                        var (queued, queuedBytes) = _queue.PopFront();
                        _bytes -= queuedBytes;
                        frame = queued;
                    }
                    else
                    {
                        if (_finished) break;

                        // 没有可交付的帧：挂起等唤醒（Push/Finish/Close 都会唤醒它），
                        // 取消则由 token 自己唤醒。
                        _wake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        frame = null!;
                    }
                }

                if (frame is null)
                {
                    await WaitForWakeAsync(signal).ConfigureAwait(false);
                    continue;
                }

                yield return frame;
            }

            if (_failure is { } failure) throw failure;
        }
        finally
        {
            // 消费者提前停止枚举（上游的 `stream.return()`）也必须让附着关闭。
            Close();
        }
    }

    private async Task WaitForWakeAsync(CancellationToken signal)
    {
        Task<bool> pending;
        lock (_gate)
        {
            pending = _wake?.Task ?? Task.FromResult(true);
        }

        if (!signal.CanBeCanceled)
        {
            await pending.ConfigureAwait(false);
            return;
        }

        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (signal.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false), cancelled))
        {
            if (await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(false) == cancelled.Task)
            {
                Close();
            }
        }
    }
}
