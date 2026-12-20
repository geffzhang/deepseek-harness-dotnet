namespace Dsh.Attachment.Local;

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Dsh.Ai;
using Dsh.Infra;

/// <summary>逐字节内容寻址的本地文件存储（上游 <c>attachment-local/src/file-store.ts</c>）。</summary>
/// <remarks>
/// 布局：<c>&lt;root&gt;/file-objects/&lt;aa&gt;/&lt;sha256&gt;</c> 是同一摘要共享的对象，
/// <c>&lt;root&gt;/files/&lt;aa&gt;/&lt;sha256&gt;/&lt;净化叶子名&gt;</c> 是面向用户的别名。
/// <b>C160 降级：</b> 上游别名用硬链接共享 inode；本仓无硬链接 API，别名发布降级为
/// 暂存副本＋独占移动，每个名字一份物理副本，不共享 inode。
/// </remarks>
public static class AttachmentFileStore
{
    private const int BoundedBufferSize = 1 << 16;

    /// <summary>上游 <c>fileLeafName</c>（本仓复用 <see cref="FileLeafNameRules.Sanitize"/>）。</summary>
    /// <param name="value">调用方展示名，可能是完整客户端路径。</param>
    /// <returns>在所有支持文件系统上都安全的非空叶子名。</returns>
    public static string FileLeafName(string? value) => FileLeafNameRules.Sanitize(value);

    /// <summary>校验文件引用（上游 <c>ensureFileReference</c>）。</summary>
    /// <param name="reference">持久文件引用。</param>
    /// <returns>摘要十六进制部分。</returns>
    /// <exception cref="AttachmentException">摘要非法或名字未净化（<c>INVALID_ATTACHMENT_REF</c>）。</exception>
    public static string EnsureFileReference(FileAttachmentRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var value = reference.AttachmentId.Value;
        const string prefix = "sha256:";
        var validDigest = value.Length == prefix.Length + 64
            && value.StartsWith(prefix, StringComparison.Ordinal);
        if (validDigest)
        {
            foreach (var character in value.AsSpan(prefix.Length))
            {
                if (!((character >= '0' && character <= '9') || (character >= 'a' && character <= 'f')))
                {
                    validDigest = false;
                    break;
                }
            }
        }

        if (!validDigest || !string.Equals(reference.Name, FileLeafName(reference.Name), StringComparison.Ordinal))
        {
            throw new AttachmentException(
                "File attachment reference is invalid.", AttachmentErrorCodes.InvalidAttachmentRef);
        }

        return value[prefix.Length..];
    }

    /// <summary>派生一份已存文件的宿主可读路径（上游 <c>storedFilePath</c>）。</summary>
    /// <param name="root">绝对 <c>DSH_HOME/attachments/v1</c> 根。</param>
    /// <param name="reference">持久文件引用。</param>
    /// <returns>以真实文件名收尾的绝对路径。</returns>
    public static string StoredFilePath(string root, FileAttachmentRef reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var sha256 = EnsureFileReference(reference);
        return Path.Join(root, "files", sha256[..2], sha256, reference.Name);
    }

    /// <summary>同一摘要的所有展示名共享的规范对象路径。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="sha256">摘要十六进制。</param>
    /// <returns>对象路径。</returns>
    internal static string StoredFileObjectPath(string root, string sha256) =>
        Path.Join(root, "file-objects", sha256[..2], sha256);

    /// <summary>逐字节提交一份文件（上游 <c>saveFileVerbatim</c>）。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="input">精确字节与可选展示名。</param>
    /// <returns>持久内容寻址文件引用。</returns>
    public static async Task<FileAttachmentRef> SaveFileVerbatimAsync(string root, SaveFileAttachment input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Data);
        var sha256 = AttachmentImageStore.DigestHex(input.Data);
        var reference = new FileAttachmentRef(
            new AttachmentId($"sha256:{sha256}"),
            FileLeafName(input.Name),
            input.Data.LongLength);
        var objectPath = StoredFileObjectPath(root, sha256);
        await AttachmentImageStore.PublishImmutableObjectAsync(root, objectPath, input.Data, sha256)
            .ConfigureAwait(false);
        await AttachmentImageStore.PublishImmutableAliasAsync(
            root, objectPath, StoredFilePath(root, reference), sha256).ConfigureAwait(false);
        return reference;
    }

    /// <summary>从有界块流式逐字节提交一份文件（上游 <c>saveFileStreamVerbatim</c>）。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="input">按序精确字节、取消信号与可选展示名。</param>
    /// <returns>持久内容寻址文件引用。</returns>
    public static async Task<FileAttachmentRef> SaveFileStreamVerbatimAsync(
        string root,
        SaveFileStreamAttachment input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Data);
        var name = FileLeafName(input.Name);
        var stored = await AttachmentImageStore.PublishImmutableObjectStreamAsync(
            root,
            input.Data,
            (sha256, _) => StoredFileObjectPath(root, sha256),
            input.Signal).ConfigureAwait(false);
        var reference = new FileAttachmentRef(
            new AttachmentId($"sha256:{stored.Sha256}"),
            name,
            stored.Bytes);
        input.Signal.ThrowIfCancellationRequested();
        await AttachmentImageStore.PublishImmutableAliasAsync(
            root,
            StoredFileObjectPath(root, stored.Sha256),
            StoredFilePath(root, reference),
            stored.Sha256).ConfigureAwait(false);
        input.Signal.ThrowIfCancellationRequested();
        return reference;
    }

    /// <summary>按有界块读回一份已存文件并校验字节数与摘要（上游 <c>readFileStreamVerbatim</c>）。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="reference">会话日志记录的文件引用。</param>
    /// <param name="cancellationToken">文件系统读取的取消信号。</param>
    /// <returns>按序精确字节块；完整性失败在末块之后拒绝。</returns>
    public static async IAsyncEnumerable<byte[]> ReadFileStreamVerbatimAsync(
        string root,
        FileAttachmentRef reference,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sha256 = EnsureFileReference(reference);
        var path = StoredFilePath(root, reference);
        FileStream stream;
        try
        {
            stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BoundedBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception error)
        {
            throw MapReadError(error, cancellationToken);
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long bytes = 0;
        try
        {
            var buffer = new byte[BoundedBufferSize];
            while (true)
            {
                int read;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    throw MapReadError(error, cancellationToken);
                }

                if (read == 0)
                {
                    break;
                }

                var chunk = buffer.AsSpan(0, read).ToArray();
                hash.AppendData(chunk);
                bytes += chunk.LongLength;
                yield return chunk;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (bytes != reference.Bytes
                || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), sha256, StringComparison.Ordinal))
            {
                throw new AttachmentException(
                    "Stored file attachment failed integrity verification.",
                    AttachmentErrorCodes.AttachmentCorrupt);
            }
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static Exception MapReadError(Exception error, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AttachmentException(
                "File attachment object is missing.", AttachmentErrorCodes.AttachmentNotFound, error);
        }

        if (error is OperationCanceledException)
        {
            return error;
        }

        return new AttachmentException(
            "Unable to read file attachment.", AttachmentErrorCodes.AttachmentReadFailed, error);
    }
}
