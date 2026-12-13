namespace Dsh.Acp;

using System.Buffers.Binary;
using System.Security.Cryptography;
using Dsh.Ai;

/// <summary>
/// 内容寻址目录里的图片读回（上游 <c>attachment-local/src/store.ts::readImageFile</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是 C068 的第二个消费者。</b> 上游 <c>dsh-attachment</c> 的两个引用记录
/// （<see cref="ImageAttachmentRef"/> / <see cref="FileAttachmentRef"/>）此前只被内容块
/// "引用形状"，没有真实读回端；本类按 durable 引用从目录读回字节并验证，让
/// <see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/> 的 <c>readImage</c> 有真实生产者。
/// </para>
/// <para>
/// 验证顺序与上游逐行对齐：<c>ensureReference</c>（摘要格式）→ 读文件 → <c>digest(data) == sha256</c>
/// → header 字段复算（mediaType / bytes / width / height）与引用逐字段比对。摘要先验保证
/// "读到的就是准入时那批字节"，所以 header 只从字节头取、不做光栅解码（与上游同一理由）。
/// </para>
/// <para>
/// <b>⚠️ 与 <c>SdkDirectoryImageStore</c> 的写侧对称：</b> 后者把 PNG 存成
/// <c>&lt;sha256 hex&gt;.png</c>、引用 id 为 <c>sha256:&lt;hex&gt;</c>。本类只读这一种布局，
/// 不另造一套路径约定；不引 <c>Dsh.Sdk</c>（ACP 依赖方向不允许），写侧由宿主传入的
/// <see cref="ISdkImageStore"/> 等价委托完成，本类只消费目录与引用。
/// </para>
/// </remarks>
public sealed class AcpDirectoryImageStore
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly string _root;

    /// <summary>绑定一个附件目录；绑定时不建目录（读端不产生副作用）。</summary>
    public AcpDirectoryImageStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    /// <summary>构造一个可直接交给 <see cref="AcpDeliveryServices.ReadImage"/> 的委托。</summary>
    public Func<ImageAttachmentRef, ValueTask<AcpStoredImage>> ReadImage =>
        reference => new ValueTask<AcpStoredImage>(ReadImageCore(reference));

    private AcpStoredImage ReadImageCore(ImageAttachmentRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var digest = ExtractSha256(reference.AttachmentId);
        var path = Path.Combine(_root, digest + ".png");

        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (FileNotFoundException)
        {
            throw new AcpAttachmentReadException(
                "Attachment object is missing.", AcpAttachmentReadFailureKind.NotFound);
        }
        catch (DirectoryNotFoundException)
        {
            throw new AcpAttachmentReadException(
                "Attachment object is missing.", AcpAttachmentReadFailureKind.NotFound);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AcpAttachmentReadException(
                "Unable to read image attachment.", AcpAttachmentReadFailureKind.ReadFailed, error);
        }

        // 摘要先验：读到的字节必须是准入时提交的那批。
        var actual = Convert.ToHexStringLower(SHA256.HashData(data));
        if (!string.Equals(actual, digest, StringComparison.Ordinal))
        {
            throw new AcpAttachmentReadException(
                "Stored attachment failed integrity verification.", AcpAttachmentReadFailureKind.Corrupt);
        }

        // header 复算（不做光栅解码）：只取 IHDR 的 width/height，并核 mediaType/bytes。
        var (width, height) = ReadPngDimensions(data);
        if (reference.MediaType != ImageMediaType.Png
            || reference.Bytes != data.LongLength
            || reference.Width != width
            || reference.Height != height)
        {
            throw new AcpAttachmentReadException(
                "Stored attachment metadata does not match its reference.",
                AcpAttachmentReadFailureKind.Corrupt);
        }

        // 返回值带读回的规范化引用：wire mimeType 取自它（与上游 StoredImageAttachment.ref 一致）。
        return new AcpStoredImage(reference, data);
    }

    /// <summary><c>ensureReference</c> 的等价物：只认 <c>sha256:&lt;64 hex&gt;</c>。</summary>
    private static string ExtractSha256(AttachmentId id)
    {
        var value = id.Value;
        const string prefix = "sha256:";
        if (!value.StartsWith(prefix, StringComparison.Ordinal)
            || value.Length != prefix.Length + 64)
        {
            throw new AcpAttachmentReadException(
                "Invalid attachment reference.", AcpAttachmentReadFailureKind.InvalidReference);
        }

        var digest = value.AsSpan(prefix.Length);
        foreach (var ch in digest)
        {
            if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')))
            {
                throw new AcpAttachmentReadException(
                    "Invalid attachment reference.", AcpAttachmentReadFailureKind.InvalidReference);
            }
        }

        return value[prefix.Length..];
    }

    private static (int Width, int Height) ReadPngDimensions(byte[] data)
    {
        if (data.Length < 24
            || !data.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature)
            || !BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4)).Equals(13)
            || !data.AsSpan(12, 4).SequenceEqual("IHDR"u8))
        {
            throw new AcpAttachmentReadException(
                "Stored image is not a PNG with an IHDR chunk.", AcpAttachmentReadFailureKind.Corrupt);
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4));
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
        {
            throw new AcpAttachmentReadException(
                "Stored image has invalid dimensions.", AcpAttachmentReadFailureKind.Corrupt);
        }

        return ((int)width, (int)height);
    }
}

/// <summary>上游 <c>AttachmentError</c> 的 ACP 读侧等价物（带稳定分类）。</summary>
public sealed class AcpAttachmentReadException(
    string message,
    AcpAttachmentReadFailureKind kind,
    Exception? inner = null) : Exception(message, inner)
{
    /// <summary>稳定分类，便于上层映射 wire 错误与判据逐档断言。</summary>
    public AcpAttachmentReadFailureKind Kind { get; } = kind;
}

/// <summary>图片读回失败的四种稳定分类（上游 error code 的封闭投影）。</summary>
public enum AcpAttachmentReadFailureKind
{
    InvalidReference,
    NotFound,
    ReadFailed,
    Corrupt,
}
