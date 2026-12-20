namespace Dsh.Attachment.Local;

using System.Buffers.Binary;
using Dsh.Ai;

/// <summary>纯托管图像头探测得到的元数据（上游 <c>image.ts::DetectedImage</c>）。</summary>
/// <param name="MediaType">从容器头判定出的媒体类型。</param>
/// <param name="Width">应用 EXIF 方向后的感知宽度。</param>
/// <param name="Height">应用 EXIF 方向后的感知高度。</param>
/// <param name="Animated">容器是否携带多帧。</param>
/// <param name="CarriesMetadata">字节是否携带描述元数据、色彩配置或方向。</param>
/// <param name="Depth">采样深度（上游 sharp 词汇：<c>uchar</c>／<c>ushort</c>）。</param>
/// <param name="Space">色彩空间（上游 sharp 词汇：<c>srgb</c>／<c>rgb16</c> 等）。</param>
/// <param name="HasAlpha">像素是否携带 alpha 通道。</param>
public sealed record DetectedImage(
    ImageMediaType MediaType,
    int Width,
    int Height,
    bool Animated,
    bool CarriesMetadata,
    string Depth,
    string Space,
    bool HasAlpha);

/// <summary>纯托管的图像头探测与尺寸限额判定（上游 <c>attachment-local/src/image.ts</c>）。</summary>
/// <remarks>
/// <para>
/// 上游 <c>probeImage</c> 与 <c>detectImage</c> 走 sharp；本仓零 unsafe 且只引纯托管依赖，
/// 因此这里实现 PNG／JPEG／WebP／GIF 的<strong>容器头解析</strong>：格式、内在尺寸、方向、
/// 帧数、alpha、采样深度/色彩空间与保留元数据标志。
/// </para>
/// <para>
/// <b>边界（§1092 复核，记入 N008）：</b> 上游 <c>detectImage</c> 还会完整解码光栅
/// （<c>image.raw().toBuffer()</c>）；本仓不引原生解码器，不执行像素级完整解码。
/// PNG 走全部 chunk 并校验 CRC，要求 IHDR／IDAT／IEND；JPEG 要求 SOF 与 EOI；
/// WebP 校验 RIFF 长度与必需 chunk；GIF 走完所有块并要求 trailer——头损坏与结构截断会被拒绝，
/// 但容器框架完整、像素数据损坏的字节本层不会发现。
/// </para>
/// </remarks>
public static class AttachmentImageProbe
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>编码输出 alpha 与源事实是否兼容（上游 <c>encodedAlphaIsCompatible</c>）。</summary>
    /// <param name="sourceHasAlpha">源声明是否带 alpha；<see langword="null"/> 表示源未指定。</param>
    /// <param name="outputMediaType">编码输出的媒体类型。</param>
    /// <param name="outputHasAlpha">编码输出是否带 alpha。</param>
    /// <returns>是否兼容。</returns>
    public static bool EncodedAlphaIsCompatible(
        bool? sourceHasAlpha,
        ImageMediaType outputMediaType,
        bool outputHasAlpha) =>
        sourceHasAlpha is null
        || outputHasAlpha == sourceHasAlpha
        || (sourceHasAlpha == true && !outputHasAlpha && outputMediaType == ImageMediaType.Webp);

    /// <summary>只解析编码字节的头并返回元数据（上游 <c>probeImage</c>）。</summary>
    /// <param name="data">完整编码图片字节。</param>
    /// <returns>已验证的格式与尺寸。</returns>
    /// <exception cref="AttachmentException">字节畸形或格式不受支持（<c>INVALID_IMAGE</c>）。</exception>
    public static DetectedImage ProbeImage(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
        {
            throw InvalidImage();
        }

        try
        {
            if (data.AsSpan().StartsWith(PngSignature)) return ProbePng(data);
            if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ProbeJpeg(data);
            if (data.Length >= 12
                && data.AsSpan(0, 4).SequenceEqual("RIFF"u8)
                && data.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            {
                return ProbeWebp(data);
            }

            if (data.Length >= 6
                && (data.AsSpan(0, 6).SequenceEqual("GIF87a"u8)
                    || data.AsSpan(0, 6).SequenceEqual("GIF89a"u8)))
            {
                return ProbeGif(data);
            }

            throw InvalidImage();
        }
        catch (AttachmentException)
        {
            throw;
        }
        catch (Exception error) when (error is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            throw new AttachmentException(
                "Unsupported or malformed image data.", AttachmentErrorCodes.InvalidImage, error);
        }
    }

    /// <summary>探测并应用尺寸限额（上游 <c>detectImage</c> 的限额顺序；像素解码见类备注边界）。</summary>
    /// <param name="data">完整编码图片字节。</param>
    /// <param name="maxPixels">解码像素上限；省略表示不限制。</param>
    /// <param name="maxDimension">单边像素上限；省略表示不限制。</param>
    /// <returns>已验证的格式与尺寸。</returns>
    /// <exception cref="AttachmentException">畸形、超像素或超单边（稳定码）。</exception>
    public static DetectedImage DetectImage(byte[] data, long? maxPixels = null, int? maxDimension = null)
    {
        var detected = ProbeImage(data);
        if (maxPixels is { } pixelLimit && (long)detected.Width * detected.Height > pixelLimit)
        {
            throw new AttachmentException(
                "Image exceeds the configured decoded-pixel limit.", AttachmentErrorCodes.ImageTooManyPixels);
        }

        if (maxDimension is { } dimensionLimit && Math.Max(detected.Width, detected.Height) > dimensionLimit)
        {
            throw new AttachmentException(
                "Image exceeds the configured per-side pixel limit.", AttachmentErrorCodes.ImageDimensionTooLarge);
        }

        return detected;
    }

    private static AttachmentException InvalidImage() =>
        new("Unsupported or malformed image data.", AttachmentErrorCodes.InvalidImage);

    private static DetectedImage ProbePng(byte[] data)
    {
        var position = 8;
        var seenIhdr = false;
        var seenIdat = false;
        var seenIend = false;
        var hasTransparency = false;
        var frames = 1;
        var carriesMetadata = false;
        var width = 0;
        var height = 0;
        var bitDepth = 0;
        var colorType = 0;

        while (position + 12 <= data.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position, 4));
            if (length > int.MaxValue || (long)position + 12 + length > data.Length)
            {
                throw InvalidImage();
            }

            var type = data.AsSpan(position + 4, 4);
            var payload = data.AsSpan(position + 8, (int)length);
            var storedCrc = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 8 + (int)length, 4));
            if (Crc32(data.AsSpan(position + 4, 4 + (int)length)) != storedCrc)
            {
                throw InvalidImage();
            }

            if (!seenIhdr)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13)
                {
                    throw InvalidImage();
                }

                var widthValue = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                var heightValue = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
                if (widthValue == 0 || heightValue == 0 || widthValue > int.MaxValue || heightValue > int.MaxValue)
                {
                    throw InvalidImage();
                }

                bitDepth = payload[8];
                colorType = payload[9];
                if (!IsValidPngDepth(colorType, bitDepth))
                {
                    throw InvalidImage();
                }

                width = (int)widthValue;
                height = (int)heightValue;
                seenIhdr = true;
            }
            else if (type.SequenceEqual("IHDR"u8))
            {
                throw InvalidImage();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                seenIdat = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0)
                {
                    throw InvalidImage();
                }

                seenIend = true;
                break;
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                hasTransparency = true;
            }
            else if (type.SequenceEqual("acTL"u8))
            {
                if (length < 8)
                {
                    throw InvalidImage();
                }

                var declaredFrames = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                frames = declaredFrames > int.MaxValue ? int.MaxValue : (int)declaredFrames;
            }
            else if (type.SequenceEqual("eXIf"u8) || type.SequenceEqual("iCCP"u8))
            {
                carriesMetadata = true;
            }
            else if (type.SequenceEqual("tEXt"u8) || type.SequenceEqual("iTXt"u8) || type.SequenceEqual("zTXt"u8))
            {
                var nul = payload.IndexOf((byte)0);
                if (nul >= 0 && payload[..nul].SequenceEqual("XML:com.adobe.xmp"u8))
                {
                    carriesMetadata = true;
                }
            }

            position += 12 + (int)length;
        }

        if (!seenIhdr || !seenIdat || !seenIend)
        {
            throw InvalidImage();
        }

        var hasAlpha = colorType is 4 or 6 || (hasTransparency && colorType is 0 or 2 or 3);
        var isWide = bitDepth > 8;
        return new DetectedImage(
            ImageMediaType.Png,
            width,
            height,
            frames > 1,
            carriesMetadata,
            isWide ? "ushort" : "uchar",
            isWide ? "rgb16" : "srgb",
            hasAlpha);
    }

    private static bool IsValidPngDepth(int colorType, int bitDepth) => colorType switch
    {
        0 => bitDepth is 1 or 2 or 4 or 8 or 16,
        2 => bitDepth is 8 or 16,
        3 => bitDepth is 1 or 2 or 4 or 8,
        4 => bitDepth is 8 or 16,
        6 => bitDepth is 8 or 16,
        _ => false,
    };

    private static DetectedImage ProbeJpeg(byte[] data)
    {
        var position = 2;
        var seenSof = false;
        var seenEoi = false;
        var carriesMetadata = false;
        var orientation = 0;
        var width = 0;
        var height = 0;
        var precision = 8;
        var components = 3;

        while (position < data.Length)
        {
            if (data[position] != 0xFF)
            {
                throw InvalidImage();
            }

            while (position < data.Length && data[position] == 0xFF)
            {
                position += 1;
            }

            if (position >= data.Length)
            {
                throw InvalidImage();
            }

            var marker = data[position++];
            if (marker == 0xD9)
            {
                seenEoi = true;
                break;
            }

            if (marker == 0x00 || marker == 0x01 || marker is >= 0xD0 and <= 0xD8)
            {
                continue;
            }

            if (position + 2 > data.Length)
            {
                throw InvalidImage();
            }

            var segmentLength = (data[position] << 8) | data[position + 1];
            if (segmentLength < 2 || position + segmentLength > data.Length)
            {
                throw InvalidImage();
            }

            var payload = data.AsSpan(position + 2, segmentLength - 2);
            if (IsStartOfFrame(marker))
            {
                if (payload.Length < 6)
                {
                    throw InvalidImage();
                }

                precision = payload[0];
                height = (payload[1] << 8) | payload[2];
                width = (payload[3] << 8) | payload[4];
                components = payload[5];
                if (width == 0 || height == 0)
                {
                    throw InvalidImage();
                }

                seenSof = true;
            }
            else if (marker == 0xE1)
            {
                if (payload.StartsWith("Exif\0\0"u8))
                {
                    carriesMetadata = true;
                    orientation = ParseTiffOrientation(payload[6..]);
                }
                else if (payload.StartsWith("http://ns.adobe.com/xap/1.0/\0"u8))
                {
                    carriesMetadata = true;
                }
            }
            else if (marker == 0xE2 && payload.StartsWith("ICC_PROFILE\0"u8))
            {
                carriesMetadata = true;
            }
            else if (marker == 0xED && payload.StartsWith("Photoshop 3.0\0"u8))
            {
                carriesMetadata = true;
            }
            else if (marker == 0xFE)
            {
                carriesMetadata = true;
            }
            else if (marker == 0xDA)
            {
                position += segmentLength;
                if (FindEoi(data.AsSpan(position)) < 0)
                {
                    throw InvalidImage();
                }

                seenEoi = true;
                break;
            }

            position += segmentLength;
        }

        if (!seenSof || !seenEoi)
        {
            throw InvalidImage();
        }

        if (orientation >= 5)
        {
            (width, height) = (height, width);
        }

        return new DetectedImage(
            ImageMediaType.Jpeg,
            width,
            height,
            false,
            carriesMetadata,
            precision <= 8 ? "uchar" : "ushort",
            components switch
            {
                1 => "b-w",
                4 => "cmyk",
                _ => "srgb",
            },
            false);
    }

    private static bool IsStartOfFrame(byte marker) =>
        marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;

    private static int FindEoi(ReadOnlySpan<byte> entropy)
    {
        for (var index = 0; index + 1 < entropy.Length; index += 1)
        {
            if (entropy[index] == 0xFF && entropy[index + 1] == 0xD9)
            {
                return index;
            }
        }

        return -1;
    }

    private static int ParseTiffOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return 0;
        }

        bool little;
        if (tiff[0] == (byte)'I' && tiff[1] == (byte)'I')
        {
            little = true;
        }
        else if (tiff[0] == (byte)'M' && tiff[1] == (byte)'M')
        {
            little = false;
        }
        else
        {
            return 0;
        }

        if (ReadTiffU16(tiff, 2, little) != 42)
        {
            return 0;
        }

        var ifdOffset = ReadTiffU32(tiff, 4, little);
        if (ifdOffset > int.MaxValue || (long)ifdOffset + 2 > tiff.Length)
        {
            return 0;
        }

        var count = ReadTiffU16(tiff, (int)ifdOffset, little);
        var entry = (int)ifdOffset + 2;
        for (var index = 0; index < count; index += 1)
        {
            if ((long)entry + 12 > tiff.Length)
            {
                return 0;
            }

            if (ReadTiffU16(tiff, entry, little) == 0x0112)
            {
                var type = ReadTiffU16(tiff, entry + 2, little);
                var valueCount = ReadTiffU32(tiff, entry + 4, little);
                return type == 3 && valueCount == 1 ? ReadTiffU16(tiff, entry + 8, little) : 0;
            }

            entry += 12;
        }

        return 0;
    }

    private static ushort ReadTiffU16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));

    private static uint ReadTiffU32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));

    private static DetectedImage ProbeWebp(byte[] data)
    {
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4));
        if (riffSize < 4 || (long)riffSize + 8 > data.Length)
        {
            throw InvalidImage();
        }

        var end = (int)((long)riffSize + 8);
        var position = 12;
        var hasVp8x = false;
        var vp8xAnimated = false;
        var vp8xAlpha = false;
        var animatedChunks = false;
        var alphaChunk = false;
        var alphaBit = false;
        var carriesMetadata = false;
        var seenImage = false;
        var width = 0;
        var height = 0;

        while (position + 8 <= end)
        {
            var fourcc = data.AsSpan(position, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4, 4));
            var payloadPosition = position + 8;
            if (size > int.MaxValue || (long)payloadPosition + size > end)
            {
                throw InvalidImage();
            }

            var payload = data.AsSpan(payloadPosition, (int)size);
            if (fourcc.SequenceEqual("VP8X"u8))
            {
                if (payload.Length < 10)
                {
                    throw InvalidImage();
                }

                var flags = payload[0];
                vp8xAnimated = (flags & 0x02) != 0;
                vp8xAlpha = (flags & 0x10) != 0;
                width = (payload[4] | (payload[5] << 8) | (payload[6] << 16)) + 1;
                height = (payload[7] | (payload[8] << 8) | (payload[9] << 16)) + 1;
                hasVp8x = true;
            }
            else if (fourcc.SequenceEqual("VP8 "u8))
            {
                if (payload.Length < 10 || payload[3] != 0x9D || payload[4] != 0x01 || payload[5] != 0x2A)
                {
                    throw InvalidImage();
                }

                if (!hasVp8x)
                {
                    width = (payload[6] | (payload[7] << 8)) & 0x3FFF;
                    height = (payload[8] | (payload[9] << 8)) & 0x3FFF;
                }

                seenImage = true;
            }
            else if (fourcc.SequenceEqual("VP8L"u8))
            {
                if (payload.Length < 5 || payload[0] != 0x2F)
                {
                    throw InvalidImage();
                }

                var bits = (uint)(payload[1]
                    | (payload[2] << 8)
                    | (payload[3] << 16)
                    | (payload[4] << 24));
                if (!hasVp8x)
                {
                    width = (int)(bits & 0x3FFF) + 1;
                    height = (int)((bits >> 14) & 0x3FFF) + 1;
                }

                alphaBit = ((bits >> 28) & 1) != 0;
                seenImage = true;
            }
            else if (fourcc.SequenceEqual("ALPH"u8))
            {
                alphaChunk = true;
            }
            else if (fourcc.SequenceEqual("ANIM"u8) || fourcc.SequenceEqual("ANMF"u8))
            {
                animatedChunks = true;
                if (fourcc.SequenceEqual("ANMF"u8))
                {
                    // 动画 WebP 的画帧嵌在 ANMF 内，顶层不出现 VP8/VP8L chunk。
                    seenImage = true;
                }
            }
            else if (fourcc.SequenceEqual("EXIF"u8)
                || fourcc.SequenceEqual("XMP "u8)
                || fourcc.SequenceEqual("ICCP"u8))
            {
                carriesMetadata = true;
            }

            var next = (long)payloadPosition + size + (size & 1);
            if (next > end)
            {
                throw InvalidImage();
            }

            position = (int)next;
        }

        if (!seenImage || width <= 0 || height <= 0)
        {
            throw InvalidImage();
        }

        return new DetectedImage(
            ImageMediaType.Webp,
            width,
            height,
            vp8xAnimated || animatedChunks,
            carriesMetadata,
            "uchar",
            "srgb",
            vp8xAlpha || alphaBit || alphaChunk);
    }

    private static DetectedImage ProbeGif(byte[] data)
    {
        if (data.Length < 13)
        {
            throw InvalidImage();
        }

        var width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6, 2));
        var height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8, 2));
        if (width == 0 || height == 0)
        {
            throw InvalidImage();
        }

        var position = 13;
        var packed = data[10];
        if ((packed & 0x80) != 0)
        {
            position += 3 * (1 << ((packed & 0x07) + 1));
        }

        var frames = 0;
        var carriesMetadata = false;
        var transparency = false;
        var trailer = false;

        while (position < data.Length)
        {
            var block = data[position++];
            if (block == 0x3B)
            {
                trailer = true;
                break;
            }

            if (block == 0x2C)
            {
                if (position + 9 > data.Length)
                {
                    throw InvalidImage();
                }

                var imagePacked = data[position + 8];
                position += 9;
                if ((imagePacked & 0x80) != 0)
                {
                    position += 3 * (1 << ((imagePacked & 0x07) + 1));
                }

                if (position >= data.Length)
                {
                    throw InvalidImage();
                }

                position += 1;
                if (!SkipSubBlocks(data, ref position))
                {
                    throw InvalidImage();
                }

                frames += 1;
            }
            else if (block == 0x21)
            {
                if (position >= data.Length)
                {
                    throw InvalidImage();
                }

                var label = data[position++];
                if (label == 0xF9)
                {
                    if (position >= data.Length || data[position] < 4 || position + 1 + data[position] > data.Length)
                    {
                        throw InvalidImage();
                    }

                    if ((data[position + 1] & 0x01) != 0)
                    {
                        transparency = true;
                    }
                }
                else if (label == 0xFE)
                {
                    carriesMetadata = true;
                }
                else if (label == 0xFF)
                {
                    if (position >= data.Length)
                    {
                        throw InvalidImage();
                    }

                    var appSize = data[position];
                    if (appSize == 11
                        && position + 12 <= data.Length
                        && data.AsSpan(position + 1, 11).SequenceEqual("XMP DataXMP"u8))
                    {
                        carriesMetadata = true;
                    }
                }

                if (!SkipSubBlocks(data, ref position))
                {
                    throw InvalidImage();
                }
            }
            else
            {
                throw InvalidImage();
            }
        }

        if (!trailer || frames == 0)
        {
            throw InvalidImage();
        }

        // 上游判据（normalization.spec.ts）：sharp 的 gifload 恒解码为 RGBA，静态 GIF 的
        // metadata.hasAlpha 也为 true；这里保留该事实，GIF 始终走重编码分支（本仓不可用，见边界）。
        _ = transparency;
        return new DetectedImage(
            ImageMediaType.Gif,
            width,
            height,
            frames > 1,
            carriesMetadata,
            "uchar",
            "srgb",
            HasAlpha: true);
    }

    private static bool SkipSubBlocks(byte[] data, ref int position)
    {
        while (true)
        {
            if (position >= data.Length)
            {
                return false;
            }

            var size = data[position++];
            if (size == 0)
            {
                return true;
            }

            if (position + size > data.Length)
            {
                return false;
            }

            position += size;
        }
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var index = 0u; index < 256u; index += 1)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit += 1)
            {
                value = (value & 1u) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            }

            table[index] = value;
        }

        return table;
    }
}
