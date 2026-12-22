namespace Dsh.Fs.Local;

using Dsh.Infra;
using Dsh.Rpc;

/// <summary>把真本地文件系统挂成远端字节源（上游 <c>workspaceFiles/readBytes</c> 的 Host 侧真实现）。</summary>
/// <remarks>
/// <b>两道帽各有各的界，照上游分。</b> 无 <see cref="RemoteByteRange"/> 时读完整文件，
/// 界限是 <c>maxFileBytes</c> 且超限必须是失败而非截断（<c>workspace-file/too-large</c>）；
/// 有窗口时只读 <c>[offset, offset + length)</c>，界限是 <c>maxBytes</c>，
/// 文件可以比两道帽都大，绝不先读全文件再切片。
/// <para>
/// <b>把 <see cref="CancellationToken"/> 桥成 <see cref="AbortSignal"/>。</b> 本仓
/// <see cref="FileSystem"/> 的取消语义是带 reason 的 AbortSignal，RPC 一侧只有令牌；
/// 桥接时注册必须 <c>using</c> 撤销，否则每次远端读都会在调用方的令牌上留一个永不摘下的回调。
/// </para>
/// </remarks>
public sealed class LocalFsByteSource : IRemoteByteSource
{
    /// <summary>上游稳定错误码：完整文件超过部署上限。</summary>
    public const string TooLargeCode = "workspace-file/too-large";

    private readonly FileSystem _fs;
    private readonly long _maxBytes;
    private readonly long _maxFileBytes;

    /// <summary>构造一个挂在 <paramref name="fs"/> 上的远端字节源。</summary>
    /// <param name="fs">真文件系统服务。</param>
    /// <param name="maxBytes">单次字节窗口的最大长度。</param>
    /// <param name="maxFileBytes">整文件读取的最大字节数。</param>
    public LocalFsByteSource(FileSystem fs, long maxBytes, long maxFileBytes)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
        _fs = fs;
        _maxBytes = maxBytes;
        _maxFileBytes = maxFileBytes;
    }

    /// <inheritdoc />
    public async Task<RemoteByteWindow> ReadBytesAsync(
        string path,
        RemoteByteReadOptions options,
        CancellationToken signal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        options ??= new RemoteByteReadOptions();
        signal.ThrowIfCancellationRequested();

        var controller = new AbortController();
        using var registration = signal.Register(() => controller.Abort(new OperationCanceledException(signal)));
        var fsSignal = controller.Signal;

        // 工作区根来自 lookup 解析出的作用域，而不是后端构造时的固定 cwd：
        // 一个进程内多个作用域必须各读各的文件。
        var target = await _fs.ResolveAsync(
            path, new FsResolveOptions(Cwd: options.Cwd, Signal: fsSignal))
            .ConfigureAwait(false);
        var info = await _fs.StatAsync(target, fsSignal).ConfigureAwait(false);
        var size = info?.Size ?? 0;

        if (options.Range is { } range)
        {
            var offset = Math.Max(0, range.Offset);
            var length = Math.Min(Math.Max(0, range.Length), _maxBytes);
            var data = await _fs.ReadByteRangeAsync(
                target, new FsByteRange(offset, length), fsSignal).ConfigureAwait(false);
            return new RemoteByteWindow(offset, size, offset + data.LongLength >= size, data);
        }

        byte[] bytes;
        try
        {
            bytes = await _fs.ReadBytesAsync(target, fsSignal, _maxFileBytes).ConfigureAwait(false);
        }
        catch (FsError error) when (error.Code == FsErrorCodes.TooLarge)
        {
            throw new RemoteByteSourceException(TooLargeCode, error.Message, path, _maxFileBytes);
        }

        return new RemoteByteWindow(0, bytes.LongLength, true, bytes);
    }
}
