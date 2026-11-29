namespace Dsh.Rpc;

/// <summary>结果路径上的一段（对象字段名或数组下标）。</summary>
public readonly record struct RemoteAttachmentPathStep
{
    private RemoteAttachmentPathStep(string? field, int? index)
    {
        Field = field;
        Index = index;
    }

    /// <summary>对象字段名；数组段为 <see langword="null"/>。</summary>
    public string? Field { get; }

    /// <summary>数组下标；对象段为 <see langword="null"/>。</summary>
    public int? Index { get; }

    /// <summary>对象字段段。</summary>
    public static RemoteAttachmentPathStep OfField(string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return new RemoteAttachmentPathStep(field, null);
    }

    /// <summary>数组下标段。</summary>
    public static RemoteAttachmentPathStep OfIndex(int index)
    {
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return new RemoteAttachmentPathStep(null, index);
    }

    /// <inheritdoc />
    public override string ToString() => Field ?? $"[{Index}]";
}

/// <summary>一个 wire 附件的引用（上游 multipart 的 <c>bytes-N</c> part id）。</summary>
public sealed record RemoteAttachmentRef(string Id)
{
    /// <summary>线上 codec 标记。</summary>
    public const string Codec = "bytes";

    /// <summary>建一个 part id。</summary>
    public static RemoteAttachmentRef OfIndex(int index)
    {
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return new RemoteAttachmentRef($"bytes-{index}");
    }
}

/// <summary>一段字节及其在 JSON 结果里的路径。</summary>
public sealed record RemoteAttachment(
    IReadOnlyList<RemoteAttachmentPathStep> Path,
    byte[] Bytes);

/// <summary>一次响应内的字节旁路（上游 <c>writeBytes</c> 与 multipart 附件表）。</summary>
/// <remarks>
/// <b>一引用一取，没有 TTL。</b> 上游把 part 从 FormData 里取出后立刻删掉；
/// 持久化附件（sha256 内容寻址）是另一套，不能混用。
/// </remarks>
public interface IRemoteAttachmentStore
{
    /// <summary>写入一段字节，拿回 wire 引用。</summary>
    RemoteAttachmentRef Put(byte[] bytes);

    /// <summary>按引用取一次；取走后引用即失效。</summary>
    bool TryTake(RemoteAttachmentRef reference, out byte[] bytes);
}

/// <summary>进程内的瞬态附件表。</summary>
public sealed class RemoteAttachmentTable : IRemoteAttachmentStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, byte[]> _bytes = new(StringComparer.Ordinal);
    private int _next;

    /// <inheritdoc />
    public RemoteAttachmentRef Put(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        lock (_gate)
        {
            var reference = RemoteAttachmentRef.OfIndex(_next++);
            _bytes.Add(reference.Id, bytes);
            return reference;
        }
    }

    /// <inheritdoc />
    public bool TryTake(RemoteAttachmentRef reference, out byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(reference);

        lock (_gate)
        {
            if (!_bytes.Remove(reference.Id, out var found))
            {
                bytes = [];
                return false;
            }

            bytes = found;
            return true;
        }
    }

    /// <summary>当前尚未取走的附件数。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _bytes.Count;
            }
        }
    }
}

/// <summary>附件通道失败（码与上游 gateway 错误族一致）。</summary>
public sealed class RemoteAttachmentException(string code, string problem)
    : Exception($"Remote attachment channel failed ({code}): {problem}")
{
    /// <summary>稳定 wire 码。</summary>
    public string Code { get; } = code;
}
