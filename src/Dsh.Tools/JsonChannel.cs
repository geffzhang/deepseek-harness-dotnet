using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Dsh.Tools;

/// <summary>控制通道失败的两类来源（上游 <c>failure(error, 'io' | 'protocol')</c>）。</summary>
public enum JsonChannelFailureKind
{
    Io,
    Protocol,
}

/// <summary>
/// 帧通道的传输接缝（上游 <c>JsonChannel</c> 持有的 <c>Duplex</c>）。
/// </summary>
/// <remarks>
/// <b>形状差：不持有真 <c>Duplex</c>。</b> 上游用 EventEmitter 的
/// <c>data/error/end/close</c> 四个监听和 <c>cork/write/uncork/destroy</c>；
/// 本仓把这些动作收成显式接口，判据用可脚本化的替身驱动，不需要真进程或真流。
/// <see cref="Attach"/> 时通道即成为接收端，<see cref="Detach"/> 对应上游的 <c>off</c>。
/// </remarks>
public interface IJsonChannelTransport
{
    void Attach(IJsonChannelSink sink);

    void Detach();

    /// <summary>写一整帧（4 字节头 + body），返回回执；同步抛错也算失败。</summary>
    Task WriteAsync(ReadOnlyMemory<byte> frame);

    void Destroy();
}

/// <summary>帧通道的接收端（由 <see cref="JsonChannel"/> 实现）。</summary>
public interface IJsonChannelSink
{
    void OnData(ReadOnlySpan<byte> chunk);

    void OnError(Exception error);

    void OnEnd();

    void OnClose();
}

/// <summary>
/// 长度前缀 JSON 控制通道（上游 <c>ptc-runtime-node/src/channel.ts</c> 的 <c>JsonChannel</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>4 字节大端长度 + 严格 UTF-8 + 有界队列。</b> 输入侧把任意切分的字节流重组成帧：
/// length 为 0 或超 <c>maxBytes</c> 直接判 protocol 失败，body 用 fatal 解码器（坏序列当场失败），
/// 解析出的 JSON 树经 <see cref="OutputLedger.FromJsonNode"/> 变成 <see cref="PtcJsonValue"/>。
/// 输出侧在写之前用 <see cref="JsonByteMeter.ValueBytesUpTo"/> 预检，且已排队未回执的字节
/// 一并计入同一个 <c>maxBytes</c> 预算——避免"每帧都合规、连发把内存撑爆"。
/// </para>
/// <para>
/// <b>回执幂等、close 收口全部在途写。</b> 每条写用 <see cref="TaskCompletionSource"/> 当回执，
/// <c>finish</c> 先把自己从集合摘掉再结算，重复回执（callback + error）不会二次扣减队列字节；
/// <see cref="Close"/> 幂等，摘监听、清半帧、把全部在途写判成 closed，<see cref="DrainAsync"/>
/// 观察所有回执但不抛（上游 <c>Promise.allSettled</c>）。
/// </para>
/// <para>
/// <b>形状差：不做 <c>cork/uncork</c> 与两次 <c>write</c>。</b> 上游把头与 body 分两次写并以
/// body 的 callback 当回执；本仓一次 <see cref="IJsonChannelTransport.WriteAsync"/> 写整帧，
/// 帧序与预算语义不变，但"头已写、body 回执迟到"的中间态在 C# 侧不可观察。
/// </para>
/// </remarks>
public sealed class JsonChannel : IJsonChannelSink, IDisposable
{
    private static readonly UTF8Encoding FatalUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IJsonChannelTransport _transport;
    private readonly int _maxBytes;
    private readonly Action<PtcJsonValue, int> _receive;
    private readonly Action<Exception, JsonChannelFailureKind> _failure;
    private readonly byte[] _header = new byte[4];
    private readonly HashSet<PendingWrite> _writes = [];
    private byte[]? _payload;
    private int _headerBytes;
    private int _payloadBytes;
    private int _queuedBytes;
    private bool _closed;

    public JsonChannel(
        IJsonChannelTransport transport,
        int maxBytes,
        Action<PtcJsonValue, int> receive,
        Action<Exception, JsonChannelFailureKind> failure)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(receive);
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        _transport = transport;
        _maxBytes = maxBytes;
        _receive = receive;
        _failure = failure;
        _transport.Attach(this);
    }

    /// <summary>提交一帧并等回执；拒绝只发生在预算/关闭检查，返回的任务承载传输结果。</summary>
    public Task SendAsync(PtcJsonValue message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (_closed)
        {
            return Task.FromException(new InvalidOperationException("control channel is closed"));
        }

        var size = JsonByteMeter.ValueBytesUpTo(message, _maxBytes);
        if (size is null || _queuedBytes + size.Value > _maxBytes)
        {
            return Task.FromException(
                new InvalidOperationException($"control output exceeds {_maxBytes} queued bytes"));
        }

        var body = PtcJsonValueBytes.Serialize(message);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)body.Length);
        body.CopyTo(frame, 4);

        _queuedBytes += body.Length;
        var pending = new PendingWrite(this, body.Length);
        _writes.Add(pending);

        try
        {
            return AwaitWriteAsync(pending, _transport.WriteAsync(frame));
        }
        catch (Exception error)
        {
            pending.Finish(Normalize(error));
            return pending.Task;
        }
    }

    /// <summary>停止读取、关闭本端；在途写全部失败，重复调用无副作用。</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _payload = null;
        FinishWrites(new InvalidOperationException("control channel is closed"));
        _transport.Detach();
        _transport.Destroy();
    }

    /// <summary>等所有已接受的写结算，但不把它们的失败传播出去。</summary>
    public async Task DrainAsync()
    {
        var pending = _writes.Select(write => write.Task).ToArray();
        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch
        {
            // 上游 allSettled：只为收敛，不改写调用方的失败语义。
        }
    }

    public void OnData(ReadOnlySpan<byte> chunk)
    {
        if (_closed) return;
        try
        {
            var offset = 0;
            // receive 可能同步关闭通道；关闭后不得继续投递同一次 data 里的后续帧。
            while (offset < chunk.Length && !_closed)
            {
                if (_payload is null)
                {
                    var bytes = Math.Min(4 - _headerBytes, chunk.Length - offset);
                    chunk.Slice(offset, bytes).CopyTo(_header.AsSpan(_headerBytes));
                    _headerBytes += bytes;
                    offset += bytes;
                    if (_headerBytes != 4) continue;

                    var length = BinaryPrimitives.ReadUInt32BigEndian(_header);
                    _headerBytes = 0;
                    if (length == 0 || length > (uint)_maxBytes)
                    {
                        throw new InvalidOperationException(
                            $"control frame exceeds {_maxBytes} bytes or is empty");
                    }

                    _payload = new byte[(int)length];
                    _payloadBytes = 0;
                }

                var taken = Math.Min(_payload.Length - _payloadBytes, chunk.Length - offset);
                chunk.Slice(offset, taken).CopyTo(_payload.AsSpan(_payloadBytes));
                _payloadBytes += taken;
                offset += taken;
                if (_payloadBytes != _payload.Length) continue;

                var frame = _payload;
                _payload = null;
                _payloadBytes = 0;
                var text = FatalUtf8.GetString(frame);
                var node = JsonNode.Parse(text);
                var value = OutputLedger.FromJsonNode(node);
                _receive(value, frame.Length);
            }
        }
        catch (Exception error)
        {
            _failure(Normalize(error), JsonChannelFailureKind.Protocol);
        }
    }

    public void OnError(Exception error)
    {
        FinishWrites(error);
        if (!_closed) _failure(Normalize(error), JsonChannelFailureKind.Io);
    }

    public void OnClose() =>
        FinishWrites(new InvalidOperationException("control channel closed during a write"));

    public void OnEnd()
    {
        if (!_closed)
        {
            _failure(
                new InvalidOperationException("control channel ended before the program settled"),
                JsonChannelFailureKind.Io);
        }
    }

    /// <summary>与 <see cref="Close"/> 同义，便于 <c>using</c> 收口。</summary>
    public void Dispose() => Close();

    private async Task AwaitWriteAsync(PendingWrite pending, Task write)
    {
        // 上游 close/error 会直接 reject 所有 pending write 的 Promise，写回执可能永远不来。
        // 因此谁先到就按谁结算，不能只 await write，否则 close 会把 SendAsync 焊死。
        if (await Task.WhenAny(write, pending.Task).ConfigureAwait(false) == pending.Task)
        {
            // 迟到的传输结果只观察，不改写已经结算的关闭/失败语义。
            _ = write.ContinueWith(static task => _ = task.Exception,
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            await pending.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await write.ConfigureAwait(false);
            pending.Finish(null);
        }
        catch (Exception error)
        {
            pending.Finish(Normalize(error));
        }

        await pending.Task.ConfigureAwait(false);
    }

    private void FinishWrites(Exception error)
    {
        foreach (var write in _writes.ToArray()) write.Finish(error);
    }

    private static Exception Normalize(Exception error) => error;

    private sealed class PendingWrite
    {
        private readonly JsonChannel _owner;
        private readonly int _bytes;
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal PendingWrite(JsonChannel owner, int bytes)
        {
            _owner = owner;
            _bytes = bytes;
        }

        internal Task Task => _completion.Task;

        internal void Finish(Exception? error)
        {
            if (!_owner._writes.Remove(this)) return;
            _owner._queuedBytes -= _bytes;
            if (error is null) _completion.TrySetResult();
            else _completion.TrySetException(error);
        }
    }
}

/// <summary>
/// <see cref="PtcJsonValue"/> 的 JSON 文本序列化（上游 <c>JSON.stringify</c> 的口径）。
/// </summary>
/// <remarks>
/// <b>为什么不用 <c>JsonNode.ToJsonString()</c>：</b> 默认 encoder 会把中文等非 ASCII 转成
/// <c>\uXXXX</c>，而 <see cref="JsonByteMeter"/> 按 JS <c>JSON.stringify</c> 计——中文是 3 字节、
/// emoji 代理对是 4 字节、孤立代理是 6 字节。两条口径必须逐字相同，否则预检通过的帧序列化后
/// 会超长。这里按 <see cref="JsonByteMeter"/> 的同一张规则表手写，不用默认 encoder。
/// </remarks>
public static class PtcJsonValueBytes
{
    /// <summary>序列化成 UTF-8 字节；<see cref="PtcJsonUndefined"/> 不是合法 JSON，直接拒绝。</summary>
    public static byte[] Serialize(PtcJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = new StringBuilder();
        Append(text, value);
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static void Append(StringBuilder text, PtcJsonValue value)
    {
        switch (value)
        {
            case PtcJsonNull:
                text.Append("null");
                break;
            case PtcJsonBool boolean:
                text.Append(boolean.Value ? "true" : "false");
                break;
            case PtcJsonNumber number:
                text.Append(number.Value.ToString("R", CultureInfo.InvariantCulture));
                break;
            case PtcJsonString str:
                AppendString(text, str.Value);
                break;
            case PtcJsonArray array:
                text.Append('[');
                for (var index = 0; index < array.Items.Count; index++)
                {
                    if (index > 0) text.Append(',');
                    Append(text, array.Items[index]);
                }
                text.Append(']');
                break;
            case PtcJsonObject obj:
                text.Append('{');
                var first = true;
                foreach (var (key, item) in obj.Entries)
                {
                    if (!first) text.Append(',');
                    first = false;
                    AppendString(text, key);
                    text.Append(':');
                    Append(text, item);
                }
                text.Append('}');
                break;
            default:
                throw new ArgumentException($"not a lossless JSON value: {value.GetType().Name}", nameof(value));
        }
    }

    private static void AppendString(StringBuilder text, string value)
    {
        text.Append('"');
        for (var index = 0; index < value.Length;)
        {
            var character = CharacterAt(value, index);
            if (character.Length == 2)
            {
                text.Append(character);
            }
            else
            {
                var code = character[0];
                switch (code)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\b': text.Append("\\b"); break;
                    case '\t': text.Append("\\t"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\f': text.Append("\\f"); break;
                    case '\r': text.Append("\\r"); break;
                    default:
                        if (code < 0x20 || code is >= '\ud800' and <= '\udfff')
                        {
                            text.Append("\\u").Append(((int)code).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            text.Append(code);
                        }
                        break;
                }
            }
            index += character.Length;
        }
        text.Append('"');
    }

    private static string CharacterAt(string text, int index) =>
        char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
            ? text.Substring(index, 2)
            : text[index].ToString();
}
