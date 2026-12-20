namespace Dsh.Attachment.Local;

using Dsh.Ai;

/// <summary>部署解析出的持久规范化策略（上游 <c>normalization.ts::NormalizationPolicy</c>）。</summary>
/// <param name="MaxPixels">总像素预算。</param>
/// <param name="MaxDimension">总像素预算之后的单边上限。</param>
/// <param name="MaxBytes">编码字节目标。</param>
public sealed record NormalizationPolicy(long MaxPixels, int MaxDimension, long MaxBytes);

/// <summary>规范化后的字节与事实（上游 <c>NormalizedImage</c>）。</summary>
/// <param name="Data">规范化字节。</param>
/// <param name="MediaType">媒体类型。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
public sealed record NormalizedImage(byte[] Data, ImageMediaType MediaType, int Width, int Height);

/// <summary>与提供方无关的确定性图像规范化（上游 <c>normalization.ts</c>）。</summary>
/// <remarks>
/// <para>
/// 直通判定逐条件对齐上游 <c>canPassThroughNormalization</c>：非 GIF、非动画、不携带元数据、
/// 8 位（<c>uchar</c>）、<c>srgb</c>、字节数与像素数/单边均在策略内。
/// </para>
/// <para>
/// <b>边界（§1092 复核，记入 N008）：</b> 上游需要重编码的输入（16 位 PNG、缩小、去元数据、
/// GIF 单帧化等）由 sharp 的 <c>rotate → toColourspace('srgb') → resize → 质量阶梯</c> 完成；
/// 本仓不引原生图像库，完整性重编码不可用。非直通输入按上游 <c>normalizeImage</c> catch
/// 分支的稳定码 <c>ATTACHMENT_WRITE_FAILED</c> 与其错误文案形状抛出，不假装转换成功。
/// </para>
/// </remarks>
public static class AttachmentNormalization
{
    /// <summary>字节是否已满足规范化要求（上游 <c>canPassThroughNormalization</c>）。</summary>
    /// <param name="detected">完整解码后的源事实。</param>
    /// <param name="bytes">编码源长度。</param>
    /// <param name="policy">解析后的规范化限额。</param>
    /// <returns>源是否可以逐字节直通。</returns>
    public static bool CanPassThroughNormalization(DetectedImage detected, long bytes, NormalizationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(detected);
        ArgumentNullException.ThrowIfNull(policy);
        return detected.MediaType != ImageMediaType.Gif
            && !detected.Animated
            && !detected.CarriesMetadata
            && detected.Depth == "uchar"
            && detected.Space == "srgb"
            && bytes <= policy.MaxBytes
            && (long)detected.Width * detected.Height <= policy.MaxPixels
            && Math.Max(detected.Width, detected.Height) <= policy.MaxDimension;
    }

    /// <summary>产出一张已完全解码源的提供方无关规范化版本（上游 <c>normalizeImage</c>）。</summary>
    /// <param name="data">已准入源字节。</param>
    /// <param name="detected">完整解码后的源事实。</param>
    /// <param name="policy">解析后的规范化限额。</param>
    /// <returns>已验证的规范化字节与元数据。</returns>
    /// <exception cref="AttachmentException">
    /// 非直通输入在本仓不可重编码：<c>ATTACHMENT_WRITE_FAILED</c>。
    /// </exception>
    public static Task<NormalizedImage> NormalizeImageAsync(
        byte[] data,
        DetectedImage detected,
        NormalizationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(detected);
        ArgumentNullException.ThrowIfNull(policy);
        if (CanPassThroughNormalization(detected, data.LongLength, policy))
        {
            return Task.FromResult(new NormalizedImage(data, detected.MediaType, detected.Width, detected.Height));
        }

        throw new AttachmentException(ConversionFailureMessage(detected), AttachmentErrorCodes.AttachmentWriteFailed);
    }

    /// <summary>上游 catch 分支的源描述与错误文案（不暴露编码器内部错误）。</summary>
    /// <param name="detected">源事实。</param>
    /// <returns>稳定的失败描述。</returns>
    internal static string ConversionFailureMessage(DetectedImage detected)
    {
        var source = detected.MediaType == ImageMediaType.Png && detected.Depth != "uchar"
            ? $"{(detected.Depth == "ushort" ? "16-bit" : detected.Depth)} PNG"
            : $"{detected.Depth} {detected.MediaType.ToWire()["image/".Length..].ToUpperInvariant()}";
        return $"The {source} could not be converted to the normalized 8-bit sRGB form.";
    }
}
