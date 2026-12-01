namespace Dsh.Acp;

using System.Text;
using Dsh.Sdk.Protocol;

/// <summary>可以在订阅完成后再启动读循环的输入端。</summary>
public interface IStartableJsonRpcInput : IJsonRpcInput
{
    /// <summary>开始从底层流读取；重复调用是 no-op。</summary>
    void Start();
}

/// <summary>把任意字节流接成 <see cref="IJsonRpcInput"/>。</summary>
/// <remarks>不解码、不切行；这两件事由 <see cref="AcpStdioBridge"/> 负责。</remarks>
public sealed class AcpStreamJsonRpcInput(Stream stream, int bufferSize = 64 * 1024) : IStartableJsonRpcInput
{
    private readonly object _gate = new();
    private bool _started;

    /// <inheritdoc />
    public event Action<ReadOnlyMemory<byte>>? Data;

    /// <inheritdoc />
    public event Action<Exception>? Error;

    /// <inheritdoc />
    public event Action? End;

    /// <inheritdoc />
    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
        }

        _ = ReadLoopAsync();
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[bufferSize];
        try
        {
            while (true)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                if (count == 0) break;
                Data?.Invoke(buffer.AsMemory(0, count));
            }

            End?.Invoke();
        }
        catch (Exception error)
        {
            Error?.Invoke(error);
        }
    }
}

/// <summary>把一段文本按 UTF-8 原样写到输出流。</summary>
public sealed class AcpStreamJsonRpcOutput(Stream stream) : IJsonRpcOutput
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <inheritdoc />
    public void Write(string chunk, Action<Exception?>? callback = null)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        try
        {
            var bytes = StrictUtf8.GetBytes(chunk);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
            callback?.Invoke(null);
        }
        catch (Exception error)
        {
            callback?.Invoke(error);
            if (callback is null) throw;
        }
    }
}

/// <summary>进程 stdio 的默认两端。</summary>
public static class AcpStandardStreams
{
    /// <summary>用进程标准输入输出构造一对端。</summary>
    public static (IStartableJsonRpcInput Input, IJsonRpcOutput Output) Create() =>
        (new AcpStreamJsonRpcInput(Console.OpenStandardInput()),
         new AcpStreamJsonRpcOutput(Console.OpenStandardOutput()));
}
