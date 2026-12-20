using System.Runtime.CompilerServices;

namespace Dsh.Ai;

/// <summary>
/// 上游 <c>attachments</c> 服务那一格（<c>packages/attachment/attachment/src/index.ts::AttachmentStore</c>）：
/// 存储后端实现校验、持久化与读回，并回答「字节在宿主哪里」。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只回答"字节在宿主哪里"，不回答"进程世界里的路径"。</b>
/// 后者属于 <see cref="Dsh.Fs.FileSystem.ProcessPathFromHostPath"/>，两步分别在两个服务里，
/// 与本仓 "服务边界不混" 的纪律一致。
/// </para>
/// <para>
/// <b>与上游的差异：</b>上游用 <c>abstract</c> 成员强制后端实现校验、保存与读回；本仓保留同一组
/// 抽象成员（<see cref="ImageLimits"/>／<see cref="ValidateImageAsync"/>／<see cref="SaveImageAsync"/>／
/// <see cref="ReadImageAsync"/>），基类提供其余默认实现（文件流拒绝 <c>ATTACHMENT_FILES_UNSUPPORTED</c>、
/// 请求图片拒绝 <c>ATTACHMENT_PROJECTION_UNSUPPORTED</c>、路径默认缺席），与上游基类逐条同形。
/// </para>
/// <para>
/// <b>C# 独有的登记表接缝：</b><see cref="Register"/>／<see cref="FileHostPath"/> 的默认实现保存
/// 「引用 → 宿主路径」的内存映射，供尚未挂载真实存储后端的宿主/判据占位；<c>Dsh.Attachment.Local</c>
/// 的真实后端覆盖 <see cref="FileHostPath"/> 直接按内容寻址布局计算路径，不读这张表。
/// </para>
/// </remarks>
public abstract class AttachmentStore
{
    /// <summary>服务名（上游字面量）。</summary>
    public const string ServiceName = "attachments";

    /// <summary>本实例背后是否挂着真实持久化后端（占位实现为 <see langword="false"/>）。</summary>
    /// <remarks>
    /// <b>⚠️ 形状差：</b>上游没有这个成员——服务缺席时 <c>ctx.get('attachments')</c> 返回
    /// <c>undefined</c>。本仓 <see cref="Dsh.Llm.LlmRuntime"/> 为了不打断旧判据会先放一份
    /// 只保留宿主路径登记表的占位实现，于是消费方用这个位区分"真后端在场"与"只填了空位"。
    /// </remarks>
    public virtual bool IsMounted => false;

    private readonly Dictionary<AttachmentId, string> _hostPaths = [];

    /// <summary>部署解析出的图片准入策略；未挂载真实存储的占位实现访问时抛出。</summary>
    public abstract ImageAttachmentLimits ImageLimits { get; }

    /// <summary>登记一个宿主路径；同一 id 后写覆盖前写。</summary>
    /// <param name="reference">文件附件引用。</param>
    /// <param name="hostPath">宿主可读路径。</param>
    public void Register(FileAttachmentRef reference, string hostPath)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrEmpty(hostPath);
        _hostPaths[reference.AttachmentId] = hostPath;
    }

    /// <summary>查这个引用在当前宿主的可读路径；没登记过为 <see langword="null"/>。</summary>
    /// <param name="reference">文件附件引用。</param>
    /// <returns>宿主路径；缺省返回 <see langword="null"/>。</returns>
    public virtual string? FileHostPath(FileAttachmentRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return _hostPaths.TryGetValue(reference.AttachmentId, out var path) ? path : null;
    }

    /// <summary>校验一张图片但不持久化（上游 <c>validateImage</c>）。</summary>
    /// <param name="input">编码字节与声明媒体类型。</param>
    /// <returns>校验完成。</returns>
    public abstract Task ValidateImageAsync(SaveImageAttachment input);

    /// <summary>校验并持久提交一个有序图片批次（上游 <c>saveImages</c> 的基类默认实现）。</summary>
    /// <param name="inputs">按所属消息顺序排列的图片。</param>
    /// <returns>同序的持久规范化引用，全部成员成功后返回。</returns>
    /// <remarks>
    /// 基类逐条<strong>先校验全部、再保存全部</strong>（上游先 <c>validateImage</c> 再
    /// <c>saveImage</c>）。真实后端可覆盖为并行准备再按输入顺序提交（<c>attachment-local</c>
    /// 即如此）；这份默认实现保留为最小合规形状。
    /// </remarks>
    public virtual async Task<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(
        IReadOnlyList<SaveImageAttachment> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ValidateImageBatch(inputs, ImageLimits);
        foreach (var input in inputs)
        {
            await ValidateImageAsync(input).ConfigureAwait(false);
        }

        var refs = new List<ImageAttachmentRef>(inputs.Count);
        foreach (var input in inputs)
        {
            refs.Add(await SaveImageAsync(input).ConfigureAwait(false));
        }

        return refs;
    }

    /// <summary>校验并持久提交一张图片（上游 <c>saveImage</c>）。</summary>
    /// <param name="input">编码字节与声明媒体类型。</param>
    /// <returns>持久规范化引用。</returns>
    public abstract Task<ImageAttachmentRef> SaveImageAsync(SaveImageAttachment input);

    /// <summary>读回并验证一张存储图片（上游 <c>readImage</c>）。</summary>
    /// <param name="reference">持久图片引用。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>已验证字节与引用。</returns>
    public abstract Task<StoredImageAttachment> ReadImageAsync(
        ImageAttachmentRef reference,
        CancellationToken cancellationToken = default);

    /// <summary>一张规范化附件在当前宿主的只读路径（上游 <c>imageHostPath</c> 默认返回 <c>undefined</c>）。</summary>
    /// <param name="reference">持久图片引用。</param>
    /// <returns>宿主路径；非宿主文件后端默认 <see langword="null"/>。</returns>
    public virtual string? ImageHostPath(ImageAttachmentRef reference)
    {
        _ = reference;
        return null;
    }

    /// <summary>逐字节提交一份文件（上游 <c>saveFile</c> 默认拒绝）。</summary>
    /// <param name="input">精确字节与可选展示名。</param>
    /// <returns>持久文件引用。</returns>
    public virtual Task<FileAttachmentRef> SaveFileAsync(SaveFileAttachment input)
    {
        _ = input;
        return Task.FromException<FileAttachmentRef>(new AttachmentException(
            "The mounted attachment provider cannot store verbatim files.",
            AttachmentErrorCodes.AttachmentFilesUnsupported));
    }

    /// <summary>从有界块流式提交一份文件（上游 <c>saveFileStream</c> 默认拒绝）。</summary>
    /// <param name="input">按序字节块、取消信号与可选展示名。</param>
    /// <returns>持久文件引用。</returns>
    public virtual Task<FileAttachmentRef> SaveFileStreamAsync(SaveFileStreamAttachment input)
    {
        _ = input;
        return Task.FromException<FileAttachmentRef>(new AttachmentException(
            "The mounted attachment provider cannot stream verbatim files.",
            AttachmentErrorCodes.AttachmentFilesUnsupported));
    }

    /// <summary>按有界块读回一份文件（上游 <c>readFileStream</c> 默认拒绝）。</summary>
    /// <param name="reference">持久文件引用。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>按序精确字节块。</returns>
    public virtual IAsyncEnumerable<byte[]> ReadFileStream(
        FileAttachmentRef reference,
        CancellationToken cancellationToken = default)
    {
        _ = reference;
        return UnsupportedFileStream(cancellationToken);
    }

    /// <summary>生成或复用一张确定性请求图片（上游 <c>readImageRequest</c> 默认拒绝）。</summary>
    /// <param name="reference">持久规范化图片引用。</param>
    /// <param name="target">路由选择的尺寸与字节目标。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>已验证的请求图片版本。</returns>
    public virtual Task<RequestImageAttachment> ReadImageRequestAsync(
        ImageAttachmentRef reference,
        ImageRequestTarget target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = reference;
        _ = target;
        return Task.FromException<RequestImageAttachment>(new AttachmentException(
            "The mounted attachment provider cannot derive model-request images.",
            AttachmentErrorCodes.AttachmentProjectionUnsupported));
    }

    /// <summary>按稳定码判别一个异常是否属于附件失败（上游 <c>isAttachmentError</c>）。</summary>
    /// <param name="error">被捕获的异常。</param>
    /// <returns>是否属于附件失败封闭集合。</returns>
    public virtual bool IsAttachmentError(Exception? error) => AttachmentErrorCodes.IsAttachmentError(error);

    /// <summary>按稳定码判别一个异常是否属于可纠正的图片准入失败（上游 <c>isImageAdmissionError</c>）。</summary>
    /// <param name="error">被捕获的异常。</param>
    /// <returns>调用方是否可以通过修正图片内容或批次来恢复。</returns>
    public virtual bool IsImageAdmissionError(Exception? error) => AttachmentErrorCodes.IsImageAdmissionError(error);

    private static async IAsyncEnumerable<byte[]> UnsupportedFileStream([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        throw new AttachmentException(
            "The mounted attachment provider cannot read verbatim files.",
            AttachmentErrorCodes.AttachmentFilesUnsupported);
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    private static void ValidateImageBatch(IReadOnlyList<SaveImageAttachment> inputs, ImageAttachmentLimits limits)
    {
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
}

/// <summary>
/// 尚未挂载真实存储后端时的占位实现：保留宿主路径登记表，其余能力响亮失败。
/// </summary>
/// <remarks>
/// <para>
/// <b>它的存在只为兼容旧接缝。</b><see cref="Dsh.Llm.LlmRuntime"/> 构造时若 <c>attachments</c>
/// 服务缺席就放这一份，让「宿主能在装配前 <see cref="AttachmentStore.Register"/> 路径」与
/// 「<c>FileHostPath</c> 读回登记表」两条既有行为不变；它不读写任何文件、不实现图片策略。
/// </para>
/// <para>
/// 真实宿主必须在构造 <see cref="Dsh.Llm.LlmRuntime"/> 之前挂上
/// <c>Dsh.Attachment.Local.LocalAttachmentStore</c>；否则同作用域再注册同名服务会被
/// Cordis 拒绝（见 <see cref="IsMounted"/> 的形状差说明）。
/// </para>
/// </remarks>
public sealed class HostPathAttachmentStore : AttachmentStore
{
    /// <inheritdoc />
    public override ImageAttachmentLimits ImageLimits =>
        throw new InvalidOperationException(
            "the attachments service is a host-path placeholder; mount a real attachment store backend");

    /// <inheritdoc />
    public override Task ValidateImageAsync(SaveImageAttachment input) =>
        throw new InvalidOperationException(
            "the attachments service is a host-path placeholder; mount a real attachment store backend");

    /// <inheritdoc />
    public override Task<ImageAttachmentRef> SaveImageAsync(SaveImageAttachment input) =>
        throw new InvalidOperationException(
            "the attachments service is a host-path placeholder; mount a real attachment store backend");

    /// <inheritdoc />
    public override Task<StoredImageAttachment> ReadImageAsync(
        ImageAttachmentRef reference,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException(
            "the attachments service is a host-path placeholder; mount a real attachment store backend");
}
