namespace Dsh.Rpc;

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

/// <summary>
/// 一条流的有界上行窗口（上游 <c>UplinkInbox</c>）。
/// </summary>
/// <remarks>
/// <b>按线上信封字节计费，不按业务值计费。</b> 上游把整帧 UTF-8 长度交给窗口，
/// 再用当前 streamId 算出的信封开销扣掉；这里让调用方给 <c>frameBytes</c>，
/// 并公开 <see cref="OverheadBytes"/> 用同一个 streamId 算信封。
/// <para>
/// <b>半关闭、失败、关闭是三件事。</b> End 后排空已缓存项再 DONE；Fail 清队并让下一次读抛错；
/// Close（消费者主动 stop）直接丢掉未读项并 DONE。end 之后再 Push 是协议违规，
/// 失败只发生在这条流上，不关连接。
/// </para>
/// </remarks>
public sealed class RemoteUplinkWindow
{
    /// <summary>上游默认窗口容量（字节）。</summary>
    public const int DefaultMaxBytes = 262144;

    private readonly Lock _gate = new();
    private readonly Queue<(string Json, int Bytes)> _items = new();
    private readonly List<TaskCompletionSource<bool>> _waiters = [];
    private readonly string _streamId;
    private readonly int _maxBytes;
    private readonly int _frameOverheadBytes;
    private long _bytes;
    private bool _ended;
    private bool _closed;
    private bool _taken;
    private Exception? _failure;

    /// <summary>建一个窗口。</summary>
    public RemoteUplinkWindow(
        string streamId,
        int maxBytes = DefaultMaxBytes,
        int? frameOverheadBytes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        _streamId = streamId;
        _maxBytes = maxBytes;
        _frameOverheadBytes = frameOverheadBytes ?? OverheadBytes(streamId);
    }

    /// <summary>当前 buffered 的线上字节数。</summary>
    public long BufferedBytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>这条流的信封开销字节数（判据可读）。</summary>
    public int FrameOverheadBytes => _frameOverheadBytes;

    /// <summary>计算 <c>{"type":"item","streamId":…,"value":null}</c> 去掉 null 后的 UTF-8 长度。</summary>
    public static int OverheadBytes(string streamId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);
        var escaped = JsonEncodedText.Encode(streamId, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
        var frame = "{\"type\":\"item\",\"streamId\":\"" + escaped + "\",\"value\":null}";
        return Encoding.UTF8.GetByteCount(frame) - 4;
    }

    /// <summary>投递一帧；迟到（已关闭或已失败）的帧静默丢弃。</summary>
    /// <exception cref="RemoteUplinkException">end 之后再投递（gateway/protocol）。</exception>
    public void Push(string valueJson, int frameBytes)
    {
        ArgumentNullException.ThrowIfNull(valueJson);
        if (frameBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameBytes));
        }

        lock (_gate)
        {
            if (_closed || _failure is not null)
            {
                return;
            }

            if (_ended)
            {
                Fail(new RemoteUplinkException(
                    _streamId,
                    RemoteUplinkFailure.Protocol,
                    "uplink item arrived after the uplink ended"));
                return;
            }

            if (_bytes + frameBytes > _maxBytes)
            {
                Fail(new RemoteUplinkException(
                    _streamId,
                    RemoteUplinkFailure.Overflow,
                    "buffered uplink frames exceed the window capacity"));
                return;
            }

            _items.Enqueue((valueJson, frameBytes));
            _bytes += frameBytes;
            if (_waiters.Count > 0)
            {
                Wake(_waiters[0]);
                _waiters.RemoveAt(0);
            }
        }
    }

    /// <summary>客户端半关闭；幂等，已有项仍可读完。</summary>
    public void End()
    {
        lock (_gate)
        {
            if (_closed || _failure is not null || _ended)
            {
                return;
            }

            _ended = true;
            WakeAll();
        }
    }

    /// <summary>让所有挂起的读收到失败，并清空缓冲。</summary>
    public void Fail(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        lock (_gate)
        {
            if (_closed || _failure is not null)
            {
                return;
            }

            _failure = error;
            _items.Clear();
            _bytes = 0;
            WakeAll();
        }
    }

    /// <summary>消费者停止读取：丢掉未读项并让所有挂起的读正常结束。</summary>
    public void Close()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _items.Clear();
            _bytes = 0;
            WakeAll();
        }
    }

    /// <summary>取这个窗口的唯一消费者。</summary>
    /// <exception cref="InvalidOperationException">已经有人取过。</exception>
    public async IAsyncEnumerable<string> ReadAsync(
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        lock (_gate)
        {
            if (_taken)
            {
                throw new InvalidOperationException("uplink window already has a consumer");
            }

            _taken = true;
        }

        while (true)
        {
            // 取消后不再重挂 waiter，否则 Register 的立即回调会让这里空转。
            signal.ThrowIfCancellationRequested();

            // ⚠️ lock 的作用域不能跨过 yield：先把这一轮的决定算出来，退出锁再交付。
            string? item = null;
            var done = false;
            Exception? failure = null;
            TaskCompletionSource<bool>? waiter = null;
            lock (_gate)
            {
                if (_failure is not null)
                {
                    failure = _failure;
                }
                else if (_items.Count > 0)
                {
                    var entry = _items.Dequeue();
                    _bytes -= entry.Bytes;
                    item = entry.Json;
                }
                else if (_ended || _closed)
                {
                    done = true;
                }
                else
                {
                    waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add(waiter);
                }
            }

            if (failure is not null)
            {
                throw failure;
            }

            if (item is not null)
            {
                yield return item;
                continue;
            }

            if (done)
            {
                yield break;
            }

            var registration = signal.Register(
                static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false), waiter!);
            try
            {
                await waiter!.Task.ConfigureAwait(false);
            }
            finally
            {
                registration.Dispose();
                lock (_gate)
                {
                    _waiters.Remove(waiter!);
                }
            }
        }
    }

    private static void Wake(TaskCompletionSource<bool> waiter) => waiter.TrySetResult(true);

    private void WakeAll()
    {
        foreach (var waiter in _waiters)
        {
            Wake(waiter);
        }

        _waiters.Clear();
    }
}

/// <summary>上行失败形态。</summary>
public enum RemoteUplinkFailure
{
    /// <summary>线上顺序违规（end 之后的 item）。</summary>
    Protocol,

    /// <summary>有界窗口被撑爆。</summary>
    Overflow,
}

/// <summary>上行窗口失败（上游 <c>gateway/protocol</c> / <c>gateway/uplink-overflow</c>）。</summary>
public sealed class RemoteUplinkException(string streamId, RemoteUplinkFailure failure, string problem)
    : Exception($"Remote stream \"{streamId}\" has a failed uplink: {problem}")
{
    /// <summary>流身份。</summary>
    public string StreamId { get; } = streamId;

    /// <summary>失败形态。</summary>
    public RemoteUplinkFailure Failure { get; } = failure;

    /// <summary>稳定 wire 码。</summary>
    public string Code => Failure switch
    {
        RemoteUplinkFailure.Overflow => "gateway/uplink-overflow",
        _ => "gateway/protocol",
    };
}
