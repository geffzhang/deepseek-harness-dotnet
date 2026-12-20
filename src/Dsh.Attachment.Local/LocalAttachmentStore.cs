namespace Dsh.Attachment.Local;

using Dsh.Ai;
using Dsh.HomePaths;

/// <summary>持久内容寻址的本地附件存储服务（上游 <c>attachment-local/src/index.ts::LocalAttachmentStore</c>）。</summary>
/// <remarks>
/// <b>与 Cordis 装配的差异：</b> 上游类继承 <c>AttachmentStore</c> 服务并注册在 <c>ctx.attachments</c>；
/// 本仓当前由 <c>Dsh.Ai.AttachmentStore</c>（只登记宿主路径）与宿主消费点按需组合，本类提供同一组
/// 实例方法（<c>root</c>／<c>imageLimits</c>／<c>normalizationPolicy</c>／
/// <c>imageCompressionConcurrency</c> 与保存/读回/请求版本入口），服务装配留到宿主接线刀。
/// </remarks>
public sealed class LocalAttachmentStore
{
    private static readonly ImageMediaType[] DefaultMediaTypes =
        [ImageMediaType.Png, ImageMediaType.Jpeg, ImageMediaType.Webp, ImageMediaType.Gif];

    private readonly string _cacheRoot;
    private readonly CompressionLimiter _compression;
    private readonly Dictionary<string, SharedRequest<RequestImageAttachment>> _requestInflight = new(StringComparer.Ordinal);
    private readonly object _inflightGate = new();

    /// <summary>按配置构造一个本地附件后端。</summary>
    /// <param name="config">配置；省略表示全部默认。</param>
    /// <exception cref="ArgumentException">并发配置越界。</exception>
    public LocalAttachmentStore(AttachmentLocalConfig? config = null)
    {
        config ??= new AttachmentLocalConfig();
        var dshHome = HomePath.ResolveDshHome(config.DshHome);
        Root = Path.Join(dshHome, "attachments", "v1");
        _cacheRoot = HomePath.DshCachePath(new DshCachePathOptions(config.DshHome), "attachments");
        ImageLimits = new ImageAttachmentLimits(
            config.MaxImageBytes ?? AttachmentLocalDefaults.MaxImageBytes,
            config.MaxImagesPerMessage ?? AttachmentLocalDefaults.MaxImagesPerMessage,
            config.MaxMessageImageBytes ?? AttachmentLocalDefaults.MaxMessageImageBytes,
            config.MaxImagePixels ?? AttachmentLocalDefaults.MaxImagePixels,
            config.MaxImageDimension ?? AttachmentLocalDefaults.MaxImageDimension,
            DefaultMediaTypes);
        NormalizationPolicy = new NormalizationPolicy(
            config.NormalizedImageMaxPixels ?? AttachmentLocalDefaults.NormalizedImageMaxPixels,
            config.NormalizedImageMaxDimension ?? AttachmentLocalDefaults.NormalizedImageMaxDimension,
            config.NormalizedImageMaxBytes ?? AttachmentLocalDefaults.NormalizedImageMaxBytes);
        var concurrency = config.ImageCompressionConcurrency ?? AttachmentLocalDefaults.ImageCompressionConcurrency;
        if (concurrency < 1 || concurrency > AttachmentLocalDefaults.MaxImageCompressionConcurrency)
        {
            throw new ArgumentException(
                $"attachment-local: imageCompressionConcurrency must be an integer from 1 through {AttachmentLocalDefaults.MaxImageCompressionConcurrency}");
        }

        ImageCompressionConcurrency = concurrency;
        _compression = new CompressionLimiter(concurrency);
    }

    /// <summary>绝对版本化存储根（<c>DSH_HOME/attachments/v1</c>）。</summary>
    public string Root { get; }

    /// <summary>解析后的图片准入限制。</summary>
    public ImageAttachmentLimits ImageLimits { get; }

    /// <summary>解析后的提供方无关规范化策略。</summary>
    public NormalizationPolicy NormalizationPolicy { get; }

    /// <summary>解析后的实例级压缩并发上限。</summary>
    public int ImageCompressionConcurrency { get; }

    /// <summary>校验一张图片但不持久化（上游 <c>validateImage</c>）。</summary>
    /// <param name="input">编码字节与声明媒体类型。</param>
    /// <returns>校验完成。</returns>
    public async Task ValidateImageAsync(SaveImageAttachment input)
    {
        await _compression.RunAsync(
            () => AttachmentImageStore.ValidateImageFileAsync(input, ImageLimits, NormalizationPolicy))
            .ConfigureAwait(false);
    }

    /// <summary>校验并持久提交一个有序图片批次（上游 <c>saveImages</c>）。</summary>
    /// <param name="inputs">按所属消息顺序排列的图片。</param>
    /// <returns>同序的持久规范化引用，全部成员成功后返回。</returns>
    public async Task<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(IReadOnlyList<SaveImageAttachment> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        AttachmentImageStore.ValidateImageBatch(inputs, ImageLimits);
        var tasks = new Task<PreparedImageFile>[inputs.Count];
        for (var index = 0; index < inputs.Count; index += 1)
        {
            var input = inputs[index];
            tasks[index] = _compression.RunAsync(
                () => AttachmentImageStore.PrepareImageFileAsync(input, ImageLimits, NormalizationPolicy));
        }

        var prepared = await Task.WhenAll(tasks).ConfigureAwait(false);
        var refs = new List<ImageAttachmentRef>(prepared.Length);
        foreach (var image in prepared)
        {
            refs.Add(await AttachmentImageStore.CommitPreparedImageFileAsync(Root, image).ConfigureAwait(false));
        }

        return refs;
    }

    /// <summary>校验并提交一张图片（上游 <c>saveImage</c>）。</summary>
    /// <param name="input">编码字节与声明媒体类型。</param>
    /// <returns>持久规范化引用。</returns>
    public async Task<ImageAttachmentRef> SaveImageAsync(SaveImageAttachment input)
    {
        var prepared = await _compression.RunAsync(
            () => AttachmentImageStore.PrepareImageFileAsync(input, ImageLimits, NormalizationPolicy))
            .ConfigureAwait(false);
        return await AttachmentImageStore.CommitPreparedImageFileAsync(Root, prepared).ConfigureAwait(false);
    }

    /// <summary>读回并验证一张存储图片（上游 <c>readImage</c>）。</summary>
    /// <param name="reference">持久图片引用。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>已验证字节与引用。</returns>
    public Task<StoredImageAttachment> ReadImageAsync(
        ImageAttachmentRef reference,
        CancellationToken cancellationToken = default) =>
        AttachmentImageStore.ReadImageFileAsync(Root, reference, cancellationToken);

    /// <summary>一张规范化附件在当前宿主的只读路径（上游 <c>imageHostPath</c>）。</summary>
    /// <param name="reference">持久图片引用。</param>
    /// <returns>绝对对象路径。</returns>
    public string ImageHostPath(ImageAttachmentRef reference) =>
        AttachmentImageStore.NormalizedImagePath(Root, reference);

    /// <summary>逐字节提交一份文件（上游 <c>saveFile</c>）。</summary>
    /// <param name="input">精确字节与可选展示名。</param>
    /// <returns>持久文件引用。</returns>
    public Task<FileAttachmentRef> SaveFileAsync(SaveFileAttachment input) =>
        AttachmentFileStore.SaveFileVerbatimAsync(Root, input);

    /// <summary>从有界块流式提交一份文件（上游 <c>saveFileStream</c>）。</summary>
    /// <param name="input">按序字节块、取消信号与可选展示名。</param>
    /// <returns>持久文件引用。</returns>
    public Task<FileAttachmentRef> SaveFileStreamAsync(SaveFileStreamAttachment input) =>
        AttachmentFileStore.SaveFileStreamVerbatimAsync(Root, input);

    /// <summary>按有界块读回一份文件（上游 <c>readFileStream</c>）。</summary>
    /// <param name="reference">持久文件引用。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>按序精确字节块。</returns>
    public IAsyncEnumerable<byte[]> ReadFileStream(
        FileAttachmentRef reference,
        CancellationToken cancellationToken = default) =>
        AttachmentFileStore.ReadFileStreamVerbatimAsync(Root, reference, cancellationToken);

    /// <summary>一份已存文件在当前宿主的只读路径（上游 <c>fileHostPath</c>）。</summary>
    /// <param name="reference">持久文件引用。</param>
    /// <returns>绝对别名路径。</returns>
    public string FileHostPath(FileAttachmentRef reference) =>
        AttachmentFileStore.StoredFilePath(Root, reference);

    /// <summary>生成或复用一张确定性请求图片（上游 <c>readImageRequest</c>）。</summary>
    /// <param name="reference">持久规范化图片引用。</param>
    /// <param name="target">路由选择的尺寸与字节目标。</param>
    /// <param name="cancellationToken">取消信号；取消只影响本调用方。</param>
    /// <returns>已验证的请求图片版本。</returns>
    public Task<RequestImageAttachment> ReadImageRequestAsync(
        ImageAttachmentRef reference,
        ImageRequestTarget target,
        CancellationToken cancellationToken = default) =>
        RequestVersionAsync(reference, target, stored: null, cancellationToken);

    private Task<RequestImageAttachment> RequestVersionAsync(
        ImageAttachmentRef reference,
        ImageRequestTarget target,
        StoredImageAttachment? stored,
        CancellationToken signal)
    {
        signal.ThrowIfCancellationRequested();
        var variantId = AttachmentRequestImage.RequestImageVariantId(reference, target);
        var key = variantId.Value;
        SharedRequest<RequestImageAttachment>? operation;
        lock (_inflightGate)
        {
            _requestInflight.TryGetValue(key, out operation);
            if (operation is not null && operation.IsAborted)
            {
                _requestInflight.Remove(key);
                operation = null;
            }

            if (operation is null)
            {
                var shared = new SharedRequest<RequestImageAttachment>(sharedSignal =>
                    _compression.RunAsync(async () =>
                    {
                        var attachment = stored
                            ?? await ReadImageAsync(reference, sharedSignal).ConfigureAwait(false);
                        return await AttachmentRequestImage.ReadRequestImageFileAsync(
                            _cacheRoot, attachment, target, sharedSignal).ConfigureAwait(false);
                    }));
                operation = shared;
                _requestInflight[key] = shared;
                _ = shared.Promise.ContinueWith(
                    _ =>
                    {
                        lock (_inflightGate)
                        {
                            if (_requestInflight.TryGetValue(key, out var current)
                                && ReferenceEquals(current, shared))
                            {
                                _requestInflight.Remove(key);
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        return operation.WaitAsync(signal);
    }
}
