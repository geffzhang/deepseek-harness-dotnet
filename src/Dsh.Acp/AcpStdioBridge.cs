namespace Dsh.Acp;

using System.Text;
using Dsh.Sdk.Protocol;

/// <summary>
/// 把 <see cref="IJsonRpcInput"/> 的字节流按行喂给 <see cref="AcpJsonRpcDispatcher"/>。
/// </summary>
/// <remarks>
/// 对齐上游 NDJSON 流的两个要害：UTF-8 多字节字符可能跨 chunk 切断，必须走增量
/// <see cref="Decoder"/>；逐行分派是 <c>void</c>（互不等待），但坏行不能把输入监听器
/// 炸掉，后续行照旧处理。<see cref="DrainAsync"/> 只给测试与有序关闭用。
/// </remarks>
public sealed class AcpStdioBridge : IDisposable
{
    private readonly IJsonRpcInput _input;
    private readonly AcpJsonRpcDispatcher _dispatcher;
    private readonly Action? _onTransportEnded;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _buffer = new();
    private readonly object _gate = new();
    private readonly List<Task> _pending = [];
    private bool _started;
    private bool _disposed;

    /// <summary>创建一座桥。</summary>
    public AcpStdioBridge(
        IJsonRpcInput input,
        AcpJsonRpcDispatcher dispatcher,
        Action? onTransportEnded = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _input = input;
        _dispatcher = dispatcher;
        _onTransportEnded = onTransportEnded;
    }

    /// <summary>订阅输入事件；重复调用是 no-op。</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _input.Data += OnData;
        _input.Error += OnError;
        _input.End += OnEnd;
        _started = true;
    }

    /// <summary>等待当前已收下的所有行分派完成。</summary>
    public Task DrainAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_pending.ToArray());
        }
    }

    /// <summary>取消订阅；输入结束前残留的字节由 <see cref="OnEnd"/> 处理。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        if (_started)
        {
            _input.Data -= OnData;
            _input.Error -= OnError;
            _input.End -= OnEnd;
        }

        _started = false;
        _disposed = true;
    }

    private void OnData(ReadOnlyMemory<byte> chunk)
    {
        var chars = new char[Encoding.UTF8.GetMaxCharCount(chunk.Length)];
        var used = _decoder.GetChars(chunk.Span, chars, flush: false);
        _buffer.Append(chars, 0, used);
        DrainLines();
    }

    private void OnError(Exception error)
    {
        _ = error;
        // 上游 writer.abort() 走 error 事件：输入侧已死，但仍要把 owned sessions 收掉。
        _onTransportEnded?.Invoke();
    }

    private void OnEnd()
    {
        var chars = new char[16];
        var used = _decoder.GetChars(ReadOnlySpan<byte>.Empty, chars, flush: true);
        _buffer.Append(chars, 0, used);
        if (_buffer.Length > 0)
        {
            DispatchLine(_buffer.ToString());
            _buffer.Clear();
        }

        // 尾字节先 dispatch，再通知断连：否则最后一行 response 会被 teardown 吞掉。
        _onTransportEnded?.Invoke();
    }

    private void DrainLines()
    {
        while (true)
        {
            var newline = _buffer.ToString().IndexOf('\n');
            if (newline < 0) return;
            var line = _buffer.ToString(0, newline).TrimEnd('\r');
            _buffer.Remove(0, newline + 1);
            DispatchLine(line);
        }
    }

    private void DispatchLine(string line)
    {
        if (line.Length == 0) return;
        var task = DispatchSafelyAsync(line);
        lock (_gate)
        {
            _pending.Add(task);
        }

        _ = task.ContinueWith(static (finished, state) =>
        {
            var owner = (AcpStdioBridge)state!;
            lock (owner._gate)
            {
                owner._pending.Remove(finished);
            }
        }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task DispatchSafelyAsync(string line)
    {
        try
        {
            await _dispatcher.HandleLineAsync(line).ConfigureAwait(false);
        }
        catch
        {
            // 上游 `void this.handleLine(line)`：坏行只丢这一行，不冒泡到输入监听器。
        }
    }
}
