namespace Dsh.Ai;

/// <summary>
/// 上游 <c>attachments</c> 服务那一格：把一个持久附件引用映射到**当前宿主**可读的路径。
/// </summary>
/// <remarks>
/// <b>它只回答"字节在宿主哪里"，不回答"进程世界里的路径"。</b>
/// 后者属于 <see cref="Dsh.Fs.FileSystem.ProcessPathFromHostPath"/>，两步分别在两个服务里，
/// 与本仓 "服务边界不混" 的纪律一致。没有登记过的引用返回 <see langword="null"/>，
/// 等价于上游基类默认（"当前执行环境不能访问"），而不是抛。
/// </remarks>
public sealed class AttachmentStore
{
    /// <summary>服务名（上游字面量）。</summary>
    public const string ServiceName = "attachments";

    private readonly Dictionary<AttachmentId, string> _hostPaths = [];

    /// <summary>登记一个宿主路径；同一 id 后写覆盖前写。</summary>
    public void Register(FileAttachmentRef reference, string hostPath)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrEmpty(hostPath);
        _hostPaths[reference.AttachmentId] = hostPath;
    }

    /// <summary>查这个引用在当前宿主的可读路径；没登记过为 <see langword="null"/>。</summary>
    public string? FileHostPath(FileAttachmentRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return _hostPaths.TryGetValue(reference.AttachmentId, out var path) ? path : null;
    }
}
