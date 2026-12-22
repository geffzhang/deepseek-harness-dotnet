namespace Dsh.Rpc;

/// <summary>一个字节窗口（上游 <c>WorkspaceByteRange</c>）。</summary>
public sealed record RemoteByteRange(long Offset, long Length);

/// <summary>一次 lookup 解析出来的工作区字节作用域（上游 Gateway Session lookup 的结果）。</summary>
/// <param name="Root">该作用域的文件解析根；相对路径按它解析。</param>
public sealed record RemoteByteScope(string Root);

/// <summary>一次远端字节读取的选项（上游 <c>WorkspaceByteReadOptions</c> 的 wire 投影）。</summary>
public sealed record RemoteByteReadOptions(RemoteByteRange? Range = null, string? Cwd = null);

/// <summary>一段来自真字节源的字节窗口（上游 <c>WorkspaceFileBytes</c> 的 wire 投影）。</summary>
/// <param name="Offset">窗口第一个字节的下标，0 起。</param>
/// <param name="Bytes">**完整文件**的字节数，不是窗口长度。</param>
/// <param name="Eof">窗口是否包含文件最后一个字节。</param>
/// <param name="Data">窗口内的原始字节；越界时为空数组。</param>
public sealed record RemoteByteWindow(long Offset, long Bytes, bool Eof, byte[] Data);

/// <summary>真字节源的业务失败，携带上游稳定的 wire 码与可回传的细节。</summary>
/// <remarks>
/// <b>码在契约层定、映射在 Host 层做。</b> 这样真字节源实现（Fs/Acp）不需要认识
/// <c>RemoteInvocationException</c> 或 JSON 细节，对端仍能按 <c>code</c> 分支。
/// </remarks>
public sealed class RemoteByteSourceException(string code, string message, string path, long limit)
    : Exception(message)
{
    /// <summary>稳定 wire 码（如 <c>workspace-file/too-large</c>）。</summary>
    public string Code { get; } = code;

    /// <summary>触发失败的路径，原样回传。</summary>
    public string Path { get; } = path;

    /// <summary>触发失败的字节上限。</summary>
    public long Limit { get; } = limit;
}

/// <summary>真字节源的远端读取接缝（上游 <c>workspaceFiles/readBytes</c> 的 Host 侧真消费者）。</summary>
/// <remarks>
/// <b>放在零依赖契约层，是为了让 Fs/Acp 挂上 RPC 出口而不反向依赖 RPC Host。</b>
/// 真字节源实现这个接口，Host 层的远端适配器把它接到
/// <see cref="Dsh.Rpc.Host.RemoteInvocationExecutor.InvokeEncodedAsync"/>：
/// 结果里的 <c>byte[]</c> 走附件通道，不退化成文本或数字数组。
/// </remarks>
public interface IRemoteByteSource
{
    /// <summary>按可选窗口读一段原始字节。</summary>
    /// <param name="path">字节源路径。</param>
    /// <param name="options">窗口选项；<see langword="null"/> 表示读完整文件。</param>
    /// <param name="signal">调用方取消；必须传进底层读取。</param>
    Task<RemoteByteWindow> ReadBytesAsync(
        string path,
        RemoteByteReadOptions options,
        CancellationToken signal);
}
