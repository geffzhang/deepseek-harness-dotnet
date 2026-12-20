namespace Dsh.Attachment.Local.Tests;

using System.Security.Cryptography;
using Dsh.Ai;

/// <summary>§1092 判据共用的图片夹具、临时目录与断言辅助。</summary>
internal static class TestSupport
{
    /// <summary>上游 index.spec / store.spec 的 1×1 8-bit RGB PNG（90 字节，含 pHYs）。</summary>
    public const string PngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAACXBIWXMAAAPoAAAD6AG1e1JrAAAADElEQVQImWNgZGIGAAAOAAeCcsnOAAAAAElFTkSuQmCC";

    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Png() => Convert.FromBase64String(PngBase64);

    public static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    public static string NewTempRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-attachment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public static void ForceDelete(string? root)
    {
        if (root is null || !Directory.Exists(root))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
        }

        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    public static void ClearReadOnly(string path) =>
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);

    public static ImageAttachmentRef ImageRef(
        byte[] data,
        ImageMediaType mediaType = ImageMediaType.Png,
        int width = 1,
        int height = 1,
        string? name = null)
    {
        var sha = Sha256Hex(data);
        return new ImageAttachmentRef(
            new AttachmentId($"sha256:{sha}"),
            mediaType,
            data.LongLength,
            width,
            height,
            name);
    }

    public static ImageAttachmentLimits Limits(
        long maxImageBytes = 1024,
        int maxImagesPerMessage = 2,
        long maxMessageImageBytes = 2048,
        long maxImagePixels = 16,
        int maxImageDimension = 2000) =>
        new(
            maxImageBytes,
            maxImagesPerMessage,
            maxMessageImageBytes,
            maxImagePixels,
            maxImageDimension,
            [ImageMediaType.Png, ImageMediaType.Jpeg, ImageMediaType.Webp, ImageMediaType.Gif]);

    public static NormalizationPolicy Policy() =>
        new(2048L * 2048, 8192, 1024 * 1024);

    /// <summary>构造一张结构合法的 PNG（仅头与 chunk 框架，payload 固定；用于本仓头探测判据）。</summary>
    public static byte[] MakePng(
        int width,
        int height,
        byte bitDepth = 8,
        byte colorType = 2,
        bool withIccProfile = false)
    {
        var bytes = new List<byte>([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        ihdr[0] = (byte)(width >> 24);
        ihdr[1] = (byte)(width >> 16);
        ihdr[2] = (byte)(width >> 8);
        ihdr[3] = (byte)width;
        ihdr[4] = (byte)(height >> 24);
        ihdr[5] = (byte)(height >> 16);
        ihdr[6] = (byte)(height >> 8);
        ihdr[7] = (byte)height;
        ihdr[8] = bitDepth;
        ihdr[9] = colorType;
        AppendChunk(bytes, "IHDR"u8, ihdr);
        if (withIccProfile)
        {
            AppendChunk(bytes, "iCCP"u8, "p3\0\0payload"u8.ToArray());
        }

        AppendChunk(bytes, "IDAT"u8, [0x78, 0x01, 0x03, 0x00]);
        AppendChunk(bytes, "IEND"u8, []);
        return [.. bytes];
    }

    /// <summary>构造带 SOF0/SOS/EOI 的 JPEG 头夹具；可选 EXIF orientation。</summary>
    public static byte[] MakeJpeg(int width, int height, int? orientation = null)
    {
        var bytes = new List<byte>([0xFF, 0xD8]);
        if (orientation is { } value)
        {
            var tiff = new List<byte>([
                (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0,
                1, 0,
                0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)value, 0, 0, 0,
                0, 0, 0, 0,
            ]);
            var payload = new List<byte>("Exif\0\0"u8.ToArray());
            payload.AddRange(tiff);
            AppendJpegSegment(bytes, 0xE1, payload);
        }

        var sof = new List<byte>([8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3]);
        sof.AddRange([1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1]);
        AppendJpegSegment(bytes, 0xC0, sof);

        var sos = new List<byte>([3, 1, 0x00, 2, 0x11, 3, 0x00, 0, 0x3F, 0]);
        AppendJpegSegment(bytes, 0xDA, sos);
        bytes.AddRange([0xAA, 0xBB, 0xFF, 0xD9]);
        return [.. bytes];
    }

    /// <summary>构造单帧 GIF89a（2 色全局调色板）。</summary>
    public static byte[] MakeGif(int width, int height)
    {
        var bytes = new List<byte>("GIF89a"u8.ToArray());
        bytes.AddRange([(byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8)]);
        bytes.AddRange([0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF]);
        bytes.AddRange([0x2C, 0, 0, 0, 0, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0]);
        bytes.AddRange([2, 2, 0x44, 0x01, 0, 0x3B]);
        return [.. bytes];
    }

    /// <summary>上游 image.spec 的双帧 GIF 头夹具。</summary>
    public static byte[] TwoFrameGif()
    {
        const string header = "47494638396101000100800000000000ffffff";
        const string frame = "21f90401000000002c0000000001000100000202440100";
        var bytes = new List<byte>();
        bytes.AddRange(Convert.FromHexString(header + frame + frame + "3b"));
        return [.. bytes];
    }

    /// <summary>构造 VP8L 无损 WebP 夹具（只含头，尺寸与 alpha 标志）。</summary>
    public static byte[] MakeWebp(int width, int height, bool hasAlpha = false)
    {
        var bits = (uint)((width - 1) & 0x3FFF)
            | ((uint)((height - 1) & 0x3FFF) << 14)
            | (hasAlpha ? 1u << 28 : 0u);
        var payload = new byte[5];
        payload[0] = 0x2F;
        payload[1] = (byte)bits;
        payload[2] = (byte)(bits >> 8);
        payload[3] = (byte)(bits >> 16);
        payload[4] = (byte)(bits >> 24);
        var bytes = new List<byte>("RIFF"u8.ToArray());
        bytes.AddRange([0, 0, 0, 0]);
        bytes.AddRange("WEBP"u8.ToArray());
        bytes.AddRange("VP8L"u8.ToArray());
        bytes.AddRange([5, 0, 0, 0]);
        bytes.AddRange(payload);
        bytes.Add(0);
        var riffSize = (uint)(bytes.Count - 8);
        bytes[4] = (byte)riffSize;
        bytes[5] = (byte)(riffSize >> 8);
        bytes[6] = (byte)(riffSize >> 16);
        bytes[7] = (byte)(riffSize >> 24);
        return [.. bytes];
    }

    public static AttachmentException AssertAttachmentError(
        Exception error,
        string expectedCode,
        string? expectedMessage = null)
    {
        var attachment = Assert.IsType<AttachmentException>(error);
        Assert.Equal(expectedCode, attachment.Code);
        if (expectedMessage is not null)
        {
            Assert.Equal(expectedMessage, attachment.Message);
        }

        return attachment;
    }

    private static void AppendChunk(List<byte> bytes, ReadOnlySpan<byte> type, byte[] payload)
    {
        var length = (uint)payload.Length;
        bytes.AddRange([
            (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length,
        ]);
        var crcInput = new List<byte>(type.ToArray());
        crcInput.AddRange(payload);
        bytes.AddRange(crcInput);
        var crc = Crc32(crcInput);
        bytes.AddRange([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
    }

    private static void AppendJpegSegment(List<byte> bytes, byte marker, List<byte> payload)
    {
        var length = payload.Count + 2;
        bytes.Add(0xFF);
        bytes.Add(marker);
        bytes.Add((byte)(length >> 8));
        bytes.Add((byte)length);
        bytes.AddRange(payload);
    }

    private static uint Crc32(IReadOnlyList<byte> data)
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
