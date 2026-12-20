namespace Dsh.Attachment.Local;

using System.Security.Cryptography;
using System.Text;
using Dsh.Ai;
using Dsh.Infra;

/// <summary>为模型请求生成或复用确定性缓存图片版本（上游 <c>attachment-local/src/request-image.ts</c>）。</summary>
/// <remarks>
/// <para>
/// 变体标识对固定变换描述符求 sha256：<c>transformVersion</c>、附件 id、目标宽高、编码字节预算与
/// 固定编码参数（质量阶梯 85／75／60、WebP effort 0、codec 顺序、sRGB）。
/// </para>
/// <para>
/// <b>边界（§1092 复核，记入 N008）：</b> 目标宽高均不小于源、且源字节在预算内时按上游直通
/// （原样字节、不写缓存）；缓存命中走头探测校验后复用。需要缩放/重编码的分支依赖 sharp，
/// 本仓不引原生编码器，按 <c>ATTACHMENT_WRITE_FAILED</c> 拒绝，不伪装成功。
/// </para>
/// </remarks>
public static class AttachmentRequestImage
{
    /// <summary>每个缓存与上传索引身份都包含的变换版本。</summary>
    public const string RequestImageTransformVersion = "request-image-v6";

    private sealed record EncodedRequestImage(byte[] Data, ImageMediaType MediaType, int Width, int Height);

    private sealed record VerifiedRequestImage(
        byte[] Data, ImageMediaType MediaType, int Width, int Height, bool HasAlpha);

    /// <summary>附件与路由选择目标的完整确定性身份（上游 <c>requestImageVariantId</c>）。</summary>
    /// <param name="attachment">提供方无关的持久规范化附件引用。</param>
    /// <param name="target">路由选择的尺寸与字节目标。</param>
    /// <returns>对全部变换输入求摘要的标识。</returns>
    public static ImageVariantId RequestImageVariantId(ImageAttachmentRef attachment, ImageRequestTarget target)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentNullException.ThrowIfNull(target);
        var descriptor = Descriptor(attachment, target);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(descriptor)));
        return new ImageVariantId($"sha256:{digest}");
    }

    internal static string Descriptor(ImageAttachmentRef attachment, ImageRequestTarget target)
    {
        var builder = new StringBuilder(320);
        builder.Append("{\"transformVersion\":\"").Append(RequestImageTransformVersion);
        builder.Append("\",\"attachmentId\":");
        AppendJsonString(builder, attachment.AttachmentId.Value);
        builder.Append(",\"targetWidth\":").Append(target.Width);
        builder.Append(",\"targetHeight\":").Append(target.Height);
        builder.Append(",\"encodedByteBudget\":").Append(target.MaxBytes);
        builder.Append(",\"encoding\":{");
        AppendQualities(builder, "webpQualities");
        builder.Append(",\"webpEffort\":").Append(ImageEncodingRules.WebpEffort);
        builder.Append(',');
        AppendQualities(builder, "jpegQualities");
        builder.Append(",\"order\":[\"alpha:webp\",\"opaque:jpeg\"],\"colourspace\":\"srgb\"}}");
        return builder.ToString();
    }

    private static void AppendQualities(StringBuilder builder, string name)
    {
        builder.Append('"').Append(name).Append("\":[");
        for (var index = 0; index < ImageEncodingRules.Qualities.Count; index += 1)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append(ImageEncodingRules.Qualities[index]);
        }

        builder.Append(']');
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    /// <summary>校验请求目标为正整数（上游 <c>validateTarget</c>）。</summary>
    /// <param name="target">目标。</param>
    /// <exception cref="AttachmentException">任一字段非正（<c>INVALID_ATTACHMENT_REF</c>）。</exception>
    public static void ValidateTarget(ImageRequestTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        CheckedPositive(target.Width, "Image request width");
        CheckedPositive(target.Height, "Image request height");
        CheckedPositive(target.MaxBytes, "Image request maxBytes");
    }

    private static void CheckedPositive(long value, string name)
    {
        if (value <= 0)
        {
            throw new AttachmentException(
                $"{name} must be a positive integer.", AttachmentErrorCodes.InvalidAttachmentRef);
        }
    }

    private static string CachePath(string root, string hash) =>
        Path.Join(root, "request-images", hash[..2], hash);

    /// <summary>在本地缓存根下生成或复用一张请求图片（上游 <c>readRequestImageFile</c>）。</summary>
    /// <param name="root">绝对附件缓存根；变体位于其 <c>request-images</c> 子目录。</param>
    /// <param name="attachment">已验证的规范化附件字节与引用。</param>
    /// <param name="target">精确的路由选择尺寸与字节目标；高于源时保留源尺寸。</param>
    /// <param name="cancellationToken">缓存 I/O 与变换的取消信号。</param>
    /// <returns>已验证的请求字节与确定性变体身份。</returns>
    public static async Task<RequestImageAttachment> ReadRequestImageFileAsync(
        string root,
        StoredImageAttachment attachment,
        ImageRequestTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateTarget(target);
        var source = AttachmentImageProbe.ProbeImage(attachment.Data);
        var variantId = RequestImageVariantId(attachment.Ref, target);
        var hash = variantId.Value["sha256:".Length..];
        var path = CachePath(root, hash);
        var cached = await ReadCachedAsync(path, target, source.HasAlpha, cancellationToken).ConfigureAwait(false);
        VerifiedRequestImage version;
        if (cached is not null)
        {
            version = cached;
        }
        else
        {
            if (target.Width < attachment.Ref.Width
                || target.Height < attachment.Ref.Height
                || attachment.Data.LongLength > target.MaxBytes)
            {
                throw new AttachmentException(
                    "The request image could not be encoded to the verified 8-bit sRGB form.",
                    AttachmentErrorCodes.AttachmentWriteFailed);
            }

            var created = new EncodedRequestImage(
                attachment.Data, attachment.Ref.MediaType, attachment.Ref.Width, attachment.Ref.Height);
            version = ReferenceEquals(created.Data, attachment.Data)
                ? new VerifiedRequestImage(created.Data, created.MediaType, created.Width, created.Height, source.HasAlpha)
                : await VerifyRequestImageAsync(created, source.HasAlpha, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (cached is null && !ReferenceEquals(version.Data, attachment.Data))
        {
            await WriteCachedAsync(path, version.Data, cancellationToken).ConfigureAwait(false);
        }

        return new RequestImageAttachment(
            variantId,
            attachment.Ref,
            version.Data,
            version.MediaType,
            version.Data.LongLength,
            version.Width,
            version.Height,
            "uchar",
            "srgb",
            version.HasAlpha);
    }

    private static async Task<VerifiedRequestImage?> ReadCachedAsync(
        string path,
        ImageRequestTarget target,
        bool expectedAlpha,
        CancellationToken cancellationToken)
    {
        try
        {
            var data = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var detected = AttachmentImageProbe.ProbeImage(data);
            if (detected.Depth != "uchar"
                || detected.Space != "srgb"
                || detected.Width > target.Width
                || detected.Height > target.Height
                || !AttachmentImageProbe.EncodedAlphaIsCompatible(expectedAlpha, detected.MediaType, detected.HasAlpha))
            {
                return null;
            }

            return new VerifiedRequestImage(
                data, detected.MediaType, detected.Width, detected.Height, detected.HasAlpha);
        }
        catch (Exception error)
        {
            if (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static Task<VerifiedRequestImage> VerifyRequestImageAsync(
        EncodedRequestImage image,
        bool expectedAlpha,
        CancellationToken cancellationToken)
    {
        var detected = AttachmentImageProbe.DetectImage(image.Data);
        if (detected.Depth != "uchar"
            || detected.Space != "srgb"
            || detected.Width != image.Width
            || detected.Height != image.Height
            || detected.MediaType != image.MediaType
            || !AttachmentImageProbe.EncodedAlphaIsCompatible(expectedAlpha, detected.MediaType, detected.HasAlpha))
        {
            throw new AttachmentException(
                "Encoded model-request image does not match its verified 8-bit sRGB metadata.",
                AttachmentErrorCodes.AttachmentWriteFailed);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new VerifiedRequestImage(
            image.Data, image.MediaType, image.Width, image.Height, detected.HasAlpha));
    }

    private static async Task WriteCachedAsync(string path, byte[] data, CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(path)
            ?? throw new AttachmentException(
                "Unable to persist attachment.", AttachmentErrorCodes.AttachmentWriteFailed);
        Directory.CreateDirectory(parent);
        var temporary = $"{path}.{Guid.NewGuid():D}.tmp";
        try
        {
            await using (var handle = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await handle.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // 重命名成功后暂存名已消失（上游 finally rm force）。
            }
        }
    }
}
