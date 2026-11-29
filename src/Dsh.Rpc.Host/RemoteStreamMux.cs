namespace Dsh.Rpc.Host;

using System.Text;
using Dsh.Rpc;

/// <summary>
/// 一条连接上的流多路复用器（上游 <c>RemoteStreamMuxConnection</c>）。
/// </summary>
/// <remarks>
/// <b>它只认连接内的 frame 与流表，不认识 socket。</b> 下行交给构造时的
/// <see cref="_send"/> 委托，上行由 <see cref="Receive"/> 喂入；这样判据可以自立，
/// 真载具以后只要把读写两端的委托接进来。
/// <para>
/// <b>重复 open 是唯一的协议违规。</b> 上游直接关物理连接；这里抛
/// <see cref="RemoteStreamFrameException"/> 让载具决定怎么关。其余三种帧对未知 streamId
/// 一律静默丢弃——网络在途帧撤不回。
/// </para>
/// </remarks>
public sealed class RemoteStreamMux : IAsyncDisposable
{
    /// <summary>开一条流的委托（上游的 bound stream opener）。</summary>
    public delegate IAsyncEnumerable<RemoteFrame> Opener(
        string streamId,
        string endpoint,
        string payloadJson,
        IAsyncEnumerable<string> uplink,
        CancellationToken signal);

    private readonly RemoteStreamTable _table = new();
    private readonly Dictionary<string, RemoteUplinkWindow> _windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> _signals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _pumps = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Func<RemoteFrame, Task> _send;
    private readonly Opener _open;
    private readonly int _maxBytes;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>造一个多路复用器。</summary>
    public RemoteStreamMux(
        Func<RemoteFrame, Task> send,
        Opener open,
        int maxBytes = RemoteUplinkWindow.DefaultMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(open);
        _send = send;
        _open = open;
        _maxBytes = maxBytes;
    }

    /// <summary>当前存活的流数。</summary>
    public int Count => _table.Count;

    /// <summary>收到一条上行帧。</summary>
    /// <exception cref="RemoteStreamFrameException">形状不对、type 未知或重复 open。</exception>
    public void Receive(string frameJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frameJson);
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(RemoteStreamMux));
        }

        var frame = RemoteStreamFrames.ParseClient(frameJson);
        switch (frame)
        {
            case OpenStreamFrame open:
                OpenStream(open);
                break;

            case UplinkItemFrame item:
                WindowOf(item.StreamId)?.Push(item.ValueJson, Encoding.UTF8.GetByteCount(frameJson));
                break;

            case UplinkEndFrame end:
                WindowOf(end.StreamId)?.End();
                break;

            case CancelStreamFrame cancel:
                Cancel(cancel.StreamId);
                break;
        }
    }

    private void OpenStream(OpenStreamFrame frame)
    {
        RemoteStreamTable.RemoteStreamHandle handle;
        try
        {
            handle = _table.Open(frame.StreamId);
        }
        catch (DuplicateStreamException error)
        {
            throw new RemoteStreamFrameException("gateway/protocol", error.Message);
        }

        var window = new RemoteUplinkWindow(
            frame.StreamId, _maxBytes, RemoteUplinkWindow.OverheadBytes(frame.StreamId));
        var signal = new CancellationTokenSource();
        lock (_gate)
        {
            _windows.Add(frame.StreamId, window);
            _signals.Add(frame.StreamId, signal);
        }

        var pump = PumpAsync(frame.StreamId, frame, window, handle, signal);
        lock (_gate)
        {
            _pumps.Add(frame.StreamId, pump);
        }

        _ = pump.ContinueWith(
            static (_, state) => ((RemoteStreamMux)state!).ForgetPump(),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void Cancel(string streamId)
    {
        RemoteUplinkWindow? window;
        CancellationTokenSource? signal;
        lock (_gate)
        {
            _windows.TryGetValue(streamId, out window);
            _signals.TryGetValue(streamId, out signal);
        }

        if (window is null)
        {
            return; // 迟到帧静默丢弃。
        }

        _table.Cancel(streamId);
        signal?.Cancel();
        window.Fail(new OperationCanceledException("Remote stream cancelled"));
    }

    private async Task PumpAsync(
        string streamId,
        OpenStreamFrame frame,
        RemoteUplinkWindow window,
        RemoteStreamTable.RemoteStreamHandle handle,
        CancellationTokenSource signal)
    {
        try
        {
            await foreach (var outgoing in _open(
                streamId,
                frame.Endpoint,
                frame.PayloadJson,
                window.ReadAsync(signal.Token),
                signal.Token).ConfigureAwait(false))
            {
                // 上游 cancel 是静默取消：不发 end，也不发 error。
                if (signal.IsCancellationRequested)
                {
                    continue;
                }

                await SendAsync(outgoing).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            // 静默取消。
        }
        catch (RemoteUplinkException error)
        {
            if (!signal.IsCancellationRequested)
            {
                await SendAsync(new DownlinkErrorFrame
                {
                    StreamId = streamId,
                    Code = error.Code,
                    Message = error.Message,
                }).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            if (!signal.IsCancellationRequested)
            {
                await SendAsync(new DownlinkErrorFrame
                {
                    StreamId = streamId,
                    Code = "gateway/failed",
                    Message = error.Message,
                }).ConfigureAwait(false);
            }
        }
        finally
        {
            window.Close();
            lock (_gate)
            {
                _windows.Remove(streamId);
                _signals.Remove(streamId);
                _pumps.Remove(streamId);
            }

            handle.Retire();
        }
    }

    private async Task SendAsync(RemoteFrame frame)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _send(frame).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private void ForgetPump()
    {
        // 泵自己处理了所有异常；这里只需要让 ContinueWith 的 Task 不留下未观察异常。
    }

    private RemoteUplinkWindow? WindowOf(string streamId)
    {
        lock (_gate)
        {
            return _windows.GetValueOrDefault(streamId);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Task[] pumps;
        CancellationTokenSource[] signals;
        lock (_gate)
        {
            pumps = [.. _pumps.Values];
            signals = [.. _signals.Values];
        }

        foreach (var signal in signals)
        {
            signal.Cancel();
        }

        await Task.WhenAll(pumps).ConfigureAwait(false);
        foreach (var signal in signals)
        {
            signal.Dispose();
        }

        await _table.DisposeAsync().ConfigureAwait(false);
        _writeGate.Dispose();
    }
}
