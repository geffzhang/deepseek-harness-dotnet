namespace Dsh.Ai;

/// <summary>上游 <c>@deepseek-ai/dsh-attachment/error.ts</c> 的稳定失败码。</summary>
public static class AttachmentErrorCodes
{
    public const string TooManyImages = "TOO_MANY_IMAGES";
    public const string ImagesTooLarge = "IMAGES_TOO_LARGE";
    public const string UnsupportedImageType = "UNSUPPORTED_IMAGE_TYPE";
    public const string InvalidImageBase64 = "INVALID_IMAGE_BASE64";
    public const string InvalidImage = "INVALID_IMAGE";
    public const string ImageTypeMismatch = "IMAGE_TYPE_MISMATCH";
    public const string ImageTooLarge = "IMAGE_TOO_LARGE";
    public const string ImageTooManyPixels = "IMAGE_TOO_MANY_PIXELS";
    public const string ImageDimensionTooLarge = "IMAGE_DIMENSION_TOO_LARGE";
    public const string InvalidFileBase64 = "INVALID_FILE_BASE64";
    public const string InvalidAttachmentRef = "INVALID_ATTACHMENT_REF";
    public const string AttachmentCorrupt = "ATTACHMENT_CORRUPT";
    public const string AttachmentWriteFailed = "ATTACHMENT_WRITE_FAILED";
    public const string AttachmentNotFound = "ATTACHMENT_NOT_FOUND";
    public const string AttachmentReadFailed = "ATTACHMENT_READ_FAILED";
    public const string AttachmentProjectionUnsupported = "ATTACHMENT_PROJECTION_UNSUPPORTED";
    public const string AttachmentFilesUnsupported = "ATTACHMENT_FILES_UNSUPPORTED";

    private static readonly HashSet<string> ImageAdmissionCodes = new(StringComparer.Ordinal)
    {
        TooManyImages,
        ImagesTooLarge,
        UnsupportedImageType,
        InvalidImageBase64,
        InvalidImage,
        ImageTypeMismatch,
        ImageTooLarge,
        ImageTooManyPixels,
        ImageDimensionTooLarge,
    };

    private static readonly HashSet<string> AllCodes = new(StringComparer.Ordinal)
    {
        TooManyImages,
        ImagesTooLarge,
        UnsupportedImageType,
        InvalidImageBase64,
        InvalidImage,
        ImageTypeMismatch,
        ImageTooLarge,
        ImageTooManyPixels,
        ImageDimensionTooLarge,
        InvalidFileBase64,
        InvalidAttachmentRef,
        AttachmentCorrupt,
        AttachmentWriteFailed,
        AttachmentNotFound,
        AttachmentReadFailed,
        AttachmentProjectionUnsupported,
        AttachmentFilesUnsupported,
    };

    /// <summary>
    /// 上游 <c>isAttachmentError</c>：按结构化 <c>code</c> 认全部 17 个稳定码。
    /// </summary>
    /// <param name="error">被捕获的异常；不是携带稳定码的附件异常时为 <see langword="false"/>。</param>
    /// <returns>是否属于附件失败封闭集合。</returns>
    /// <remarks>
    /// 上游判断 <c>error instanceof Error &amp;&amp; typeof error.code === 'string'</c>，而不是
    /// <c>AttachmentError</c> 的具体子类：跨重复安装的包边界时两个类不共享原型。
    /// 本仓用 <see cref="IAttachmentCodedError"/> 表达同一结构事实，不按具体类识别。
    /// </remarks>
    public static bool IsAttachmentError(Exception? error) =>
        error is IAttachmentCodedError { Code: { } code } && AllCodes.Contains(code);

    /// <summary>上游 <c>isImageAdmissionError</c>：只认九个 image-admission code。</summary>
    /// <param name="error">被捕获的异常；不是携带稳定码的附件异常时为 <see langword="false"/>。</param>
    /// <returns>调用方是否可以通过修正图片内容或批次来恢复。</returns>
    public static bool IsImageAdmissionError(Exception? error) =>
        error is IAttachmentCodedError { Code: { } code } && ImageAdmissionCodes.Contains(code);
}

/// <summary>
/// 携带附件稳定失败码的结构化接缝（上游 <c>error.code</c> 的跨包判别形状）。
/// </summary>
/// <remarks>
/// 上游注释强调消费方只按 <c>code</c> 路由、不按原型链；C# 里对应为接口而非具体异常类，
/// 这样其他项目携带同码的异常也可被 <see cref="AttachmentErrorCodes"/> 识别。
/// </remarks>
public interface IAttachmentCodedError
{
    /// <summary>稳定的机器路由码；取自 <see cref="AttachmentErrorCodes"/>。</summary>
    string Code { get; }
}

/// <summary>上游 <c>AttachmentError</c> 的等价物（带稳定机器路由码）。</summary>
/// <param name="message">不含原始字节或宿主机路径的说明。</param>
/// <param name="code">稳定路由码；取自 <see cref="AttachmentErrorCodes"/>。</param>
/// <param name="inner">可选的内层原因。</param>
public sealed class AttachmentException(string message, string code, Exception? inner = null)
    : Exception(message, inner), IAttachmentCodedError
{
    /// <summary>稳定机器路由码。</summary>
    public string Code { get; } = code;
}

/// <summary>一次请求图片变换的确定性标识（上游 <c>ImageVariantId</c>）。</summary>
public readonly struct ImageVariantId : IEquatable<ImageVariantId>
{
    private readonly string? _value;

    /// <summary>构造一个请求图片变体标识。</summary>
    /// <param name="value">形如 <c>sha256:…</c> 的不透明标识。</param>
    public ImageVariantId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(ImageVariantId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ImageVariantId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    public static bool operator ==(ImageVariantId left, ImageVariantId right) => left.Equals(right);

    /// <summary>不等。</summary>
    public static bool operator !=(ImageVariantId left, ImageVariantId right) => !left.Equals(right);
}

/// <summary>部署解析出的图片准入限制（上游 <c>ImageAttachmentLimits</c>）。</summary>
/// <param name="MaxImageBytes">单张提交图片的最大编码字节数。</param>
/// <param name="MaxImagesPerMessage">单条消息最多图片数。</param>
/// <param name="MaxMessageImageBytes">单条消息图片总字节上限。</param>
/// <param name="MaxImagePixels">单张图片解码像素上限。</param>
/// <param name="MaxImageDimension">单张图片单边像素上限。</param>
/// <param name="MediaTypes">部署接受的图片媒体类型。</param>
public sealed record ImageAttachmentLimits(
    long MaxImageBytes,
    int MaxImagesPerMessage,
    long MaxMessageImageBytes,
    long MaxImagePixels,
    int MaxImageDimension,
    IReadOnlyList<ImageMediaType> MediaTypes);

/// <summary>一张待校验与持久化的图片（上游 <c>SaveImageAttachment</c>）。</summary>
/// <param name="Data">已解码的编码字节。</param>
/// <param name="MediaType">调用方声明的媒体类型，会与完整解码字节比对。</param>
/// <param name="Name">可选展示名；从不被解释为路径。</param>
public sealed record SaveImageAttachment(byte[] Data, ImageMediaType MediaType, string? Name = null);

/// <summary>校验并读回后的一张存储图片（上游 <c>StoredImageAttachment</c>）。</summary>
/// <param name="Ref">已验证的引用。</param>
/// <param name="Data">读回的精确字节。</param>
public sealed record StoredImageAttachment(ImageAttachmentRef Ref, byte[] Data);

/// <summary>一份待逐字节持久化的文件（上游 <c>SaveFileAttachment</c>）。</summary>
/// <param name="Data">精确文件字节。</param>
/// <param name="Name">可选展示名；从不被解释为路径。</param>
public sealed record SaveFileAttachment(byte[] Data, string? Name = null);

/// <summary>从有界块流式提交的一份文件（上游 <c>SaveFileStreamAttachment</c>）。</summary>
/// <param name="Data">按序精确字节。</param>
/// <param name="Signal">源读取与存储写入的取消信号。</param>
/// <param name="Name">可选展示名。</param>
public sealed record SaveFileStreamAttachment(IAsyncEnumerable<byte[]> Data, CancellationToken Signal = default, string? Name = null);

/// <summary>由一张规范化附件派生并缓存的一个请求图片版本（上游 <c>RequestImageAttachment</c>）。</summary>
/// <param name="VariantId">确定性变体标识。</param>
/// <param name="Attachment">派生来源的规范化附件引用。</param>
/// <param name="Data">编码后的请求字节。</param>
/// <param name="MediaType">媒体类型。</param>
/// <param name="Bytes">编码字节数。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
/// <param name="Depth">采样深度；已验证为 <c>uchar</c>。</param>
/// <param name="Space">色彩空间；已验证为 <c>srgb</c>。</param>
/// <param name="HasAlpha">是否保留 alpha 通道。</param>
public sealed record RequestImageAttachment(
    ImageVariantId VariantId,
    ImageAttachmentRef Attachment,
    byte[] Data,
    ImageMediaType MediaType,
    long Bytes,
    int Width,
    int Height,
    string Depth,
    string Space,
    bool HasAlpha);
