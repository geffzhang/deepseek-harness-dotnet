namespace Dsh.Attachment.Local;

using System.Security.Cryptography;
using System.Text;
using Dsh.Ai;

/// <summary>一份已完整准备、尚未发布的规范化图片（上游 <c>PreparedImageFile</c>）。</summary>
/// <param name="Data">确定性规范化字节，摘要即 <see cref="Ref"/> 的 attachmentId。</param>
/// <param name="Ref">描述 <see cref="Data"/> 的持久引用。</param>
public sealed record PreparedImageFile(byte[] Data, ImageAttachmentRef Ref);

/// <summary>流式发布一个不可变对象时产出的摘要与字节数。</summary>
/// <param name="Sha256">已写入字节的 sha256 十六进制。</param>
/// <param name="Bytes">精确字节数。</param>
public sealed record StreamedImmutableObject(string Sha256, long Bytes);

/// <summary>内容寻址不可变对象的本地发布与读回（上游 <c>attachment-local/src/store.ts</c>）。</summary>
/// <remarks>
/// <para>
/// 布局：<c>&lt;root&gt;/objects/&lt;aa&gt;/&lt;sha256&gt;</c>、<c>&lt;root&gt;/tmp/&lt;随机名&gt;</c>。
/// 发布顺序对齐上游意图：暂存写入并计算摘要 → 校验 → 独占移动到目标 → 已存在时校验目标摘要去重
/// → 只读模式。失败一律清理暂存名。
/// </para>
/// <para>
/// <b>已登记降级（C160，§1092 复核）：</b> .NET 无硬链接公开 API，上游 <c>link(staged, target)</c>
/// 的独占发布降级为 <c>File.Move(overwrite:false)</c>；无目录 fsync（逐级 <c>syncDirectory</c> 不可实现）；
/// <c>chmod 0400</c> 近似为 <see cref="FileAttributes.ReadOnly"/>。
/// </para>
/// </remarks>
public static class AttachmentImageStore
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>上游 <c>digest(data)</c>：sha256 小写十六进制。</summary>
    /// <param name="data">字节。</param>
    /// <returns>64 位小写十六进制摘要。</returns>
    public static string DigestHex(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    /// <summary>上游 <c>store.ts::displayName</c>：剥两种分隔符取叶子、去控制字符、截 255 字符。</summary>
    /// <param name="value">调用方展示名。</param>
    /// <returns>净化后的展示名；空为空引用。</returns>
    public static string? DisplayName(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var separator = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\'));
        var leaf = separator < 0 ? value : value[(separator + 1)..];
        var builder = new StringBuilder(leaf.Length);
        foreach (var character in leaf)
        {
            if (character <= 0x1F || character == 0x7F)
            {
                continue;
            }

            builder.Append(character);
        }

        var clean = builder.ToString().Trim();
        if (clean.Length > 255)
        {
            clean = clean[..255];
        }

        return clean.Length == 0 ? null : clean;
    }

    /// <summary>上游 <c>ensureReference</c>：只认 <c>sha256:&lt;64 位小写 hex&gt;</c>。</summary>
    /// <param name="reference">图片引用。</param>
    /// <returns>摘要十六进制部分。</returns>
    /// <exception cref="AttachmentException">引用格式非法（<c>INVALID_ATTACHMENT_REF</c>）。</exception>
    public static string EnsureReference(ImageAttachmentRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var value = reference.AttachmentId.Value;
        const string prefix = "sha256:";
        if (value.Length != prefix.Length + 64 || !value.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new AttachmentException("Attachment reference is invalid.", AttachmentErrorCodes.InvalidAttachmentRef);
        }

        var digest = value.AsSpan(prefix.Length);
        foreach (var character in digest)
        {
            if (!((character >= '0' && character <= '9') || (character >= 'a' && character <= 'f')))
            {
                throw new AttachmentException("Attachment reference is invalid.", AttachmentErrorCodes.InvalidAttachmentRef);
            }
        }

        return value[prefix.Length..];
    }

    /// <summary>规范化不可变对象路径（上游 <c>normalizedImagePath</c>）。</summary>
    /// <param name="root">绝对 <c>DSH_HOME/attachments/v1</c> 根。</param>
    /// <param name="reference">持久图片引用。</param>
    /// <returns>不计读取的对象路径。</returns>
    public static string NormalizedImagePath(string root, ImageAttachmentRef reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var sha256 = EnsureReference(reference);
        return Path.Join(root, "objects", sha256[..2], sha256);
    }

    /// <summary>校验准入批次（上游 <c>AttachmentStore.validateImageBatch</c>）。</summary>
    /// <param name="inputs">按消息顺序的待存图片。</param>
    /// <param name="limits">解析后的准入限制。</param>
    /// <exception cref="AttachmentException">数量、总字节或媒体类型越限。</exception>
    public static void ValidateImageBatch(IReadOnlyList<SaveImageAttachment> inputs, ImageAttachmentLimits limits)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(limits);
        if (inputs.Count > limits.MaxImagesPerMessage)
        {
            throw new AttachmentException(
                "Image batch exceeds the configured image-count limit.", AttachmentErrorCodes.TooManyImages);
        }

        long totalBytes = 0;
        foreach (var input in inputs)
        {
            totalBytes += input.Data.LongLength;
        }

        if (totalBytes > limits.MaxMessageImageBytes)
        {
            throw new AttachmentException(
                "Image batch exceeds the configured aggregate image-byte limit.", AttachmentErrorCodes.ImagesTooLarge);
        }

        foreach (var input in inputs)
        {
            if (!limits.MediaTypes.Contains(input.MediaType))
            {
                throw new AttachmentException(
                    $"Image type {input.MediaType.ToWire()} is not accepted by this deployment.",
                    AttachmentErrorCodes.UnsupportedImageType);
            }
        }
    }

    /// <summary>完整跑一遍单张图片准入策略但不触碰存储（上游 <c>validateImageFile</c>）。</summary>
    /// <param name="input">编码字节与声明媒体类型。</param>
    /// <param name="limits">源准入策略。</param>
    /// <param name="policy">独立规范化策略。</param>
    /// <returns>完成时表示已完整解码并证明规范化版本在策略内。</returns>
    public static async Task ValidateImageFileAsync(
        SaveImageAttachment input,
        ImageAttachmentLimits limits,
        NormalizationPolicy policy)
    {
        _ = await PrepareImageFileAsync(input, limits, policy).ConfigureAwait(false);
    }

    /// <summary>解码、规范化并校验一张提交图片但不触碰存储（上游 <c>prepareImageFile</c>）。</summary>
    /// <param name="input">编码字节与声明媒体类型。</param>
    /// <param name="limits">源准入策略。</param>
    /// <param name="policy">独立规范化策略。</param>
    /// <returns>可供原子发布的不可变引用与字节。</returns>
    public static async Task<PreparedImageFile> PrepareImageFileAsync(
        SaveImageAttachment input,
        ImageAttachmentLimits limits,
        NormalizationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Data);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(policy);
        if (input.Data.LongLength > limits.MaxImageBytes)
        {
            throw new AttachmentException(
                "Image exceeds the configured byte limit.", AttachmentErrorCodes.ImageTooLarge);
        }

        var detected = await InspectMetadataAsync(input.Data, input.MediaType, limits).ConfigureAwait(false);
        var normalized = await AttachmentNormalization.NormalizeImageAsync(input.Data, detected, policy)
            .ConfigureAwait(false);
        var sha256 = DigestHex(normalized.Data);
        var name = DisplayName(input.Name);
        var downscaled = detected.Width != normalized.Width || detected.Height != normalized.Height;
        var reference = new ImageAttachmentRef(
            new AttachmentId($"sha256:{sha256}"),
            normalized.MediaType,
            normalized.Data.LongLength,
            normalized.Width,
            normalized.Height,
            name,
            downscaled ? new ImageDimensions(detected.Width, detected.Height) : null);
        return new PreparedImageFile(normalized.Data, reference);
    }

    private static Task<DetectedImage> InspectMetadataAsync(
        byte[] data,
        ImageMediaType declaredMediaType,
        ImageAttachmentLimits limits)
    {
        if (data.Length == 0)
        {
            throw new AttachmentException("Image is empty.", AttachmentErrorCodes.InvalidImage);
        }

        var detected = AttachmentImageProbe.DetectImage(data, limits.MaxImagePixels, limits.MaxImageDimension);
        if (detected.MediaType != declaredMediaType)
        {
            throw new AttachmentException(
                "Declared image type does not match its bytes.", AttachmentErrorCodes.ImageTypeMismatch);
        }

        return Task.FromResult(detected);
    }

    /// <summary>发布一份已校验的规范化图片（上游 <c>commitPreparedImageFile</c>）。</summary>
    /// <param name="root">绝对 <c>DSH_HOME/attachments/v1</c> 根。</param>
    /// <param name="prepared">确定性规范化字节与引用。</param>
    /// <returns>持久内容寻址引用。</returns>
    public static async Task<ImageAttachmentRef> CommitPreparedImageFileAsync(string root, PreparedImageFile prepared)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(prepared.Data);
        var sha256 = EnsureReference(prepared.Ref);
        if (!string.Equals(DigestHex(prepared.Data), sha256, StringComparison.Ordinal)
            || prepared.Data.LongLength != prepared.Ref.Bytes)
        {
            throw new AttachmentException(
                "Prepared attachment bytes do not match their reference.", AttachmentErrorCodes.AttachmentCorrupt);
        }

        await PublishImmutableObjectAsync(root, NormalizedImagePath(root, prepared.Ref), prepared.Data, sha256)
            .ConfigureAwait(false);
        return prepared.Ref;
    }

    /// <summary>发布一个不可变内容寻址对象（上游 <c>publishImmutableObject</c>）。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="target">绝对最终对象路径。</param>
    /// <param name="data">对象精确字节。</param>
    /// <param name="sha256">对象摘要的十六进制。</param>
    public static async Task PublishImmutableObjectAsync(string root, string target, byte[] data, string sha256)
    {
        ArgumentNullException.ThrowIfNull(data);
        var staged = await StageImmutableObjectAsync(root, SingleChunk(data), CancellationToken.None)
            .ConfigureAwait(false);
        if (!string.Equals(staged.Sha256, sha256, StringComparison.Ordinal))
        {
            await RemoveTemporaryAsync(staged.Path).ConfigureAwait(false);
            throw new AttachmentException(
                "Attachment bytes do not match their publication digest.", AttachmentErrorCodes.AttachmentCorrupt);
        }

        await PublishStagedObjectAsync(root, target, staged).ConfigureAwait(false);
    }

    /// <summary>流式暂存并发布一个不可变对象（上游 <c>publishImmutableObjectStream</c>）。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="data">按序精确字节块。</param>
    /// <param name="targetFor">由完成后的摘要与字节数派生最终绝对目标。</param>
    /// <param name="cancellationToken">源读取与存储写入的取消信号。</param>
    /// <returns>已发布对象的摘要与字节数。</returns>
    public static async Task<StreamedImmutableObject> PublishImmutableObjectStreamAsync(
        string root,
        IAsyncEnumerable<byte[]> data,
        Func<string, long, string> targetFor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(targetFor);
        var staged = await StageImmutableObjectAsync(root, data, cancellationToken).ConfigureAwait(false);
        string target;
        try
        {
            target = targetFor(staged.Sha256, staged.Bytes);
        }
        catch
        {
            await RemoveTemporaryAsync(staged.Path).ConfigureAwait(false);
            throw;
        }

        await PublishStagedObjectAsync(root, target, staged).ConfigureAwait(false);
        return new StreamedImmutableObject(staged.Sha256, staged.Bytes);
    }

    /// <summary>为已有不可变对象发布另一个持久别名（上游 <c>publishImmutableAlias</c>）。</summary>
    /// <param name="root">绝对版本化附件根。</param>
    /// <param name="source">根下已有内容寻址对象。</param>
    /// <param name="target">根下新别名。</param>
    /// <param name="sha256">目标已存在竞态时用于校验的期望摘要。</param>
    /// <remarks>
    /// <b>C160 降级：</b> 上游用 <c>link(2)</c> 共享 inode；本仓无硬链接 API，降级为
    /// 暂存副本＋独占移动 ⇒ 每个别名一份物理副本，不共享 inode。
    /// </remarks>
    public static async Task PublishImmutableAliasAsync(string root, string source, string target, string sha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var staging = Path.Join(root, "tmp");
        Directory.CreateDirectory(staging);
        var temporary = Path.Join(staging, Guid.NewGuid().ToString());
        try
        {
            try
            {
                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                File.Copy(source, temporary, overwrite: false);
                // 源对象是只读的，副本继承 ReadOnly 属性；Linux 上 unlink 只读文件不受文件位影响，
                // Windows 会拒绝删除只读名，复制后清位以对齐上游"临时副本可清理"的可观察效果（C160）。
                File.SetAttributes(temporary, File.GetAttributes(temporary) & ~FileAttributes.ReadOnly);
                await MoveExclusiveOrVerifyAsync(temporary, target, sha256).ConfigureAwait(false);
                MarkReadOnly(target);
            }
            finally
            {
                await RemoveTemporaryAsync(temporary).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            if (error is AttachmentException)
            {
                throw;
            }

            throw new AttachmentException("Unable to persist attachment.", AttachmentErrorCodes.AttachmentWriteFailed, error);
        }
    }

    internal sealed record StagedImmutableObject(string Path, string Sha256, long Bytes);

    private static async IAsyncEnumerable<byte[]> SingleChunk(byte[] data)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return data;
    }

    private static async Task<StagedImmutableObject> StageImmutableObjectAsync(
        string root,
        IAsyncEnumerable<byte[]> data,
        CancellationToken cancellationToken)
    {
        var staging = Path.Join(root, "tmp");
        // 上游逐级建立可持久目录（含目录 fsync 到 DSH_HOME 边界）；本仓无目录 fsync（C160）。
        Directory.CreateDirectory(staging);
        var temporary = Path.Join(staging, Guid.NewGuid().ToString());
        FileStream? handle = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            handle = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long bytes = 0;
            await foreach (var chunk in data.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await handle.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                hash.AppendData(chunk);
                bytes += chunk.LongLength;
            }

            cancellationToken.ThrowIfCancellationRequested();
            handle.Flush(flushToDisk: true);
            cancellationToken.ThrowIfCancellationRequested();
            await handle.DisposeAsync().ConfigureAwait(false);
            handle = null;
            return new StagedImmutableObject(temporary, Convert.ToHexStringLower(hash.GetHashAndReset()), bytes);
        }
        catch (Exception error)
        {
            if (handle is not null)
            {
                try
                {
                    await handle.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // 关闭失败被进入清理的存储操作覆盖。
                }
            }

            await RemoveTemporaryAsync(temporary).ConfigureAwait(false);
            if (error is AttachmentException or OperationCanceledException)
            {
                throw;
            }

            throw new AttachmentException("Unable to persist attachment.", AttachmentErrorCodes.AttachmentWriteFailed, error);
        }
    }

    private static async Task PublishStagedObjectAsync(string root, string target, StagedImmutableObject staged)
    {
        var parent = Path.GetDirectoryName(target)
            ?? throw new AttachmentException(
                "Unable to persist attachment.", AttachmentErrorCodes.AttachmentWriteFailed);
        try
        {
            Directory.CreateDirectory(parent);
            await MoveExclusiveOrVerifyAsync(staged.Path, target, staged.Sha256).ConfigureAwait(false);
            await RemoveTemporaryAsync(staged.Path).ConfigureAwait(false);
            MarkReadOnly(target);
        }
        catch (Exception error)
        {
            await RemoveTemporaryAsync(staged.Path).ConfigureAwait(false);
            if (error is AttachmentException)
            {
                throw;
            }

            throw new AttachmentException("Unable to persist attachment.", AttachmentErrorCodes.AttachmentWriteFailed, error);
        }
    }

    /// <summary>独占移动到目标；目标已存在时校验其摘要（上游 link+EEXIST 去重）。</summary>
    private static async Task MoveExclusiveOrVerifyAsync(string source, string target, string sha256)
    {
        try
        {
            File.Move(source, target, overwrite: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!File.Exists(target))
            {
                throw;
            }

            if (!string.Equals(await DigestFileAsync(target).ConfigureAwait(false), sha256, StringComparison.Ordinal))
            {
                throw new AttachmentException(
                    "Stored attachment failed integrity verification.", AttachmentErrorCodes.AttachmentCorrupt);
            }
        }
    }

    private static void MarkReadOnly(string path)
    {
        // 上游 chmod(target, 0o400)；.NET 设 ReadOnly 属性在 Unix 上清除写位（近似等价，C160）。
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
    }

    private static async Task<string> DigestFileAsync(string path)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        while (true)
        {
            var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task RemoveTemporaryAsync(string path)
    {
        try
        {
            // Windows 上只读副本需要先清位才能删除；Linux 上 unlink 不检查文件写位。
            if (File.Exists(path))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }
            }

            File.Delete(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // 暂存名已不存在是允许的清理结果（上游忽略 ENOENT）。
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>解码并规范化后发布为规范化对象（上游 <c>saveImageFile</c>）。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="input">提交的编码字节与声明媒体类型。</param>
    /// <param name="limits">源准入策略。</param>
    /// <param name="policy">规范化策略。</param>
    /// <returns>持久内容寻址引用。</returns>
    public static async Task<ImageAttachmentRef> SaveImageFileAsync(
        string root,
        SaveImageAttachment input,
        ImageAttachmentLimits limits,
        NormalizationPolicy policy)
    {
        var prepared = await PrepareImageFileAsync(input, limits, policy).ConfigureAwait(false);
        return await CommitPreparedImageFileAsync(root, prepared).ConfigureAwait(false);
    }

    /// <summary>读回并验证一张内容寻址图片（上游 <c>readImageFile</c>）。</summary>
    /// <param name="root">绝对附件根。</param>
    /// <param name="reference">会话日志记录的引用。</param>
    /// <param name="cancellationToken">读取与校验的取消信号。</param>
    /// <returns>已验证字节与引用。</returns>
    /// <exception cref="AttachmentException">缺失、损坏或引用非法（稳定码）。</exception>
    public static async Task<StoredImageAttachment> ReadImageFileAsync(
        string root,
        ImageAttachmentRef reference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sha256 = EnsureReference(reference);
        byte[] data;
        try
        {
            data = await File.ReadAllBytesAsync(NormalizedImagePath(root, reference), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (error is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new AttachmentException(
                    "Attachment object is missing.", AttachmentErrorCodes.AttachmentNotFound);
            }

            if (error is OperationCanceledException)
            {
                throw;
            }

            throw new AttachmentException(
                "Unable to read image attachment.", AttachmentErrorCodes.AttachmentReadFailed, error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(DigestHex(data), sha256, StringComparison.Ordinal))
        {
            throw new AttachmentException(
                "Stored attachment failed integrity verification.", AttachmentErrorCodes.AttachmentCorrupt);
        }

        // 摘要已证明这是准入时完整解码的那批字节；读回只从字节头复算 header 字段（不做光栅解码）。
        var metadata = AttachmentImageProbe.ProbeImage(data);
        cancellationToken.ThrowIfCancellationRequested();
        if (metadata.MediaType != reference.MediaType
            || data.LongLength != reference.Bytes
            || metadata.Width != reference.Width
            || metadata.Height != reference.Height)
        {
            throw new AttachmentException(
                "Stored attachment metadata does not match its reference.", AttachmentErrorCodes.AttachmentCorrupt);
        }

        return new StoredImageAttachment(reference, data);
    }
}
