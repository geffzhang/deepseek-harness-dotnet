namespace Dsh.Attachment.Local;

using System.Globalization;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.HomePaths;
using Dsh.Infra;

/// <summary>持久内容寻址的本地附件存储服务（上游 <c>attachment-local/src/index.ts::LocalAttachmentStore</c>）。</summary>
/// <remarks>
/// <para>
/// <b>与上游同一格：</b>上游类继承 <c>AttachmentStore</c> 服务并注册在 <c>ctx.attachments</c>；
/// 本类继承 <see cref="AttachmentStore"/> 抽象基类并覆盖全部图片／文件／请求版本入口。
/// 独立构造（<c>new LocalAttachmentStore(config)</c>）不挂服务，给纯存储判据用；
/// 宿主经 <see cref="Plugin"/>（插件名 <c>attachment-local</c>）或 <see cref="Install"/> 装载，
/// 把实例 <see cref="Dsh.Cordis.Context.Provide"/> 成 <see cref="AttachmentStore.ServiceName"/> 服务。
/// </para>
/// <para>
/// <b>⚠️ 装配顺序：</b>必须在构造 <c>LlmRuntime</c> 之前挂载——后者在 <c>attachments</c> 缺席时
/// 会放一份 <see cref="HostPathAttachmentStore"/> 占位，同作用域不能重复 Provide 同名服务。
/// </para>
/// </remarks>
public sealed class LocalAttachmentStore : AttachmentStore
{
    /// <summary>插件名（上游 base bundle 条目 id）。</summary>
    public const string PluginName = "attachment-local";

    /// <summary>插件声明：装载即提供一个本地附件存储服务实例（上游包默认导出的类本身即插件）。</summary>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new LocalAttachmentStore(ctx, ParseConfig(config));
            return Effect.None.Instance;
        },
        PluginName);

    private static readonly ImageMediaType[] DefaultMediaTypes =
        [ImageMediaType.Png, ImageMediaType.Jpeg, ImageMediaType.Webp, ImageMediaType.Gif];

    private readonly string _cacheRoot;
    private readonly CompressionLimiter _compression;
    private readonly Dictionary<string, SharedRequest<RequestImageAttachment>> _requestInflight = new(StringComparer.Ordinal);
    private readonly object _inflightGate = new();

    /// <summary>按配置构造一个本地附件后端（不注册服务）。</summary>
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

    /// <summary>按配置构造并在 <paramref name="ctx"/> 上注册 <c>attachments</c> 服务。</summary>
    /// <param name="ctx">装载上下文（服务注册落在这个 fiber 上）。</param>
    /// <param name="config">配置；省略表示全部默认。</param>
    /// <exception cref="InvalidOperationException">本作用域已有 <c>attachments</c> 服务。</exception>
    public LocalAttachmentStore(Context ctx, AttachmentLocalConfig? config = null)
        : this(config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ = ctx.Provide(AttachmentStore.ServiceName, this);
    }

    /// <summary>把插件配置对象解析成 <see cref="AttachmentLocalConfig"/>。</summary>
    /// <param name="config">插件装载配置：<see langword="null"/>、记录实例或键值字典。</param>
    /// <returns>解析后的配置。</returns>
    /// <exception cref="InvalidOperationException">配置对象类型不可识别。</exception>
    public static AttachmentLocalConfig ParseConfig(object? config) => config switch
    {
        null => new AttachmentLocalConfig(),
        AttachmentLocalConfig typed => typed,
        IDictionary<string, object?> map => new AttachmentLocalConfig
        {
            DshHome = ReadString(map, "dshHome"),
            MaxImageBytes = ReadInt64(map, "maxImageBytes"),
            MaxImagesPerMessage = ReadInt32(map, "maxImagesPerMessage"),
            MaxMessageImageBytes = ReadInt64(map, "maxMessageImageBytes"),
            MaxImagePixels = ReadInt64(map, "maxImagePixels"),
            MaxImageDimension = ReadInt32(map, "maxImageDimension"),
            NormalizedImageMaxPixels = ReadInt64(map, "normalizedImageMaxPixels"),
            NormalizedImageMaxDimension = ReadInt32(map, "normalizedImageMaxDimension"),
            NormalizedImageMaxBytes = ReadInt64(map, "normalizedImageMaxBytes"),
            ImageCompressionConcurrency = ReadInt32(map, "imageCompressionConcurrency"),
        },
        _ => throw new InvalidOperationException("attachment-local: unrecognized configuration object"),
    };

    /// <summary>幂等地在上下文里挂一个本地附件存储服务（已有真后端时不重复注册）。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="config">配置；省略表示全部默认。</param>
    /// <returns>上下文里的真附件存储服务。</returns>
    /// <exception cref="InvalidOperationException">
    /// 已有真后端但类型不是本类，或同作用域只有 <see cref="HostPathAttachmentStore"/> 占位。
    /// </exception>
    public static AttachmentStore Install(Context ctx, AttachmentLocalConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var existing = ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false);
        if (existing is { IsMounted: true })
        {
            return existing;
        }

        if (existing is not null)
        {
            throw new InvalidOperationException(
                "attachment-local: an attachments placeholder is already registered; mount attachment-local before constructing LlmRuntime");
        }

        return new LocalAttachmentStore(ctx, config);
    }

    /// <summary>本实例是真持久化后端。</summary>
    public override bool IsMounted => true;

    /// <summary>绝对版本化存储根（<c>DSH_HOME/attachments/v1</c>）。</summary>
    public string Root { get; }

    /// <summary>解析后的图片准入限制。</summary>
    public override ImageAttachmentLimits ImageLimits { get; }

    /// <summary>解析后的提供方无关规范化策略。</summary>
    public NormalizationPolicy NormalizationPolicy { get; }

    /// <summary>解析后的实例级压缩并发上限。</summary>
    public int ImageCompressionConcurrency { get; }

    /// <summary>校验一张图片但不持久化（上游 <c>validateImage</c>）。</summary>
    /// <param name="input">编码字节与声明媒体类型。</param>
    /// <returns>校验完成。</returns>
    public override async Task ValidateImageAsync(SaveImageAttachment input)
    {
        await _compression.RunAsync(
            () => AttachmentImageStore.ValidateImageFileAsync(input, ImageLimits, NormalizationPolicy))
            .ConfigureAwait(false);
    }

    /// <summary>校验并持久提交一个有序图片批次（上游 <c>saveImages</c>）。</summary>
    /// <param name="inputs">按所属消息顺序排列的图片。</param>
    /// <returns>同序的持久规范化引用，全部成员成功后返回。</returns>
    public override async Task<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(IReadOnlyList<SaveImageAttachment> inputs)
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
    public override async Task<ImageAttachmentRef> SaveImageAsync(SaveImageAttachment input)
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
    public override Task<StoredImageAttachment> ReadImageAsync(
        ImageAttachmentRef reference,
        CancellationToken cancellationToken = default) =>
        AttachmentImageStore.ReadImageFileAsync(Root, reference, cancellationToken);

    /// <summary>一张规范化附件在当前宿主的只读路径（上游 <c>imageHostPath</c>）。</summary>
    /// <param name="reference">持久图片引用。</param>
    /// <returns>绝对对象路径。</returns>
    public override string ImageHostPath(ImageAttachmentRef reference) =>
        AttachmentImageStore.NormalizedImagePath(Root, reference);

    /// <summary>逐字节提交一份文件（上游 <c>saveFile</c>）。</summary>
    /// <param name="input">精确字节与可选展示名。</param>
    /// <returns>持久文件引用。</returns>
    public override Task<FileAttachmentRef> SaveFileAsync(SaveFileAttachment input) =>
        AttachmentFileStore.SaveFileVerbatimAsync(Root, input);

    /// <summary>从有界块流式提交一份文件（上游 <c>saveFileStream</c>）。</summary>
    /// <param name="input">按序字节块、取消信号与可选展示名。</param>
    /// <returns>持久文件引用。</returns>
    public override Task<FileAttachmentRef> SaveFileStreamAsync(SaveFileStreamAttachment input) =>
        AttachmentFileStore.SaveFileStreamVerbatimAsync(Root, input);

    /// <summary>按有界块读回一份文件（上游 <c>readFileStream</c>）。</summary>
    /// <param name="reference">持久文件引用。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>按序精确字节块。</returns>
    public override IAsyncEnumerable<byte[]> ReadFileStream(
        FileAttachmentRef reference,
        CancellationToken cancellationToken = default) =>
        AttachmentFileStore.ReadFileStreamVerbatimAsync(Root, reference, cancellationToken);

    /// <summary>一份已存文件在当前宿主的只读路径（上游 <c>fileHostPath</c>）。</summary>
    /// <param name="reference">持久文件引用。</param>
    /// <returns>绝对别名路径。</returns>
    public override string FileHostPath(FileAttachmentRef reference) =>
        AttachmentFileStore.StoredFilePath(Root, reference);

    /// <summary>生成或复用一张确定性请求图片（上游 <c>readImageRequest</c>）。</summary>
    /// <param name="reference">持久规范化图片引用。</param>
    /// <param name="target">路由选择的尺寸与字节目标。</param>
    /// <param name="cancellationToken">取消信号；取消只影响本调用方。</param>
    /// <returns>已验证的请求图片版本。</returns>
    public override Task<RequestImageAttachment> ReadImageRequestAsync(
        ImageAttachmentRef reference,
        ImageRequestTarget target,
        CancellationToken cancellationToken = default) =>
        RequestVersionAsync(reference, target, stored: null, cancellationToken);

    private static string? ReadString(IDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value) && value is not null
            ? value as string ?? throw new InvalidOperationException(
                $"attachment-local: {key} must be a string")
            : null;

    private static long? ReadInt64(IDictionary<string, object?> map, string key)
    {
        if (ReadNumber(map, key) is not { } number)
        {
            return null;
        }

        if (number is float or double or decimal)
        {
            var exact = Convert.ToDecimal(number, CultureInfo.InvariantCulture);
            if (decimal.Truncate(exact) != exact)
            {
                throw new InvalidOperationException($"attachment-local: {key} must be an integer");
            }

            return Convert.ToInt64(exact, CultureInfo.InvariantCulture);
        }

        return Convert.ToInt64(number, CultureInfo.InvariantCulture);
    }

    private static int? ReadInt32(IDictionary<string, object?> map, string key) =>
        ReadInt64(map, key) is { } number
            ? number is >= int.MinValue and <= int.MaxValue
                ? (int)number
                : throw new InvalidOperationException($"attachment-local: {key} is out of range")
            : null;

    private static object? ReadNumber(IDictionary<string, object?> map, string key)
    {
        if (!map.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value is sbyte or byte or short or ushort or int or uint or long or ulong
            or float or double or decimal
            ? value
            : throw new InvalidOperationException($"attachment-local: {key} must be a number");
    }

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
