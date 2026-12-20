namespace Dsh.Attachment.Local.Tests;

using System.Buffers.Binary;
using System.Text;
using Dsh.Ai;

public sealed class AttachmentProbeEdgeTests
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    [Fact]
    public void ProbeImage_PngAnimationTransparencyMetadataAndMalformedChunks()
    {
        Assert.True(AttachmentImageProbe.ProbeImage(Png(
            ("IHDR", Ihdr(2, 1, 8, 2)),
            ("acTL", [0, 0, 0, 2, 0, 0, 0, 0]),
            ("IDAT", [1, 2]),
            ("IEND", []))).Animated);

        var transparent = AttachmentImageProbe.ProbeImage(Png(
            ("IHDR", Ihdr(2, 1, 8, 2)),
            ("tRNS", [0, 4]),
            ("IDAT", [1, 2]),
            ("IEND", [])));
        Assert.True(transparent.HasAlpha);
        Assert.Equal("uchar", transparent.Depth);

        foreach (var chunk in new[]
                 {
                     ("eXIf", new byte[] { 1, 2 }),
                     ("iCCP", Encoding.UTF8.GetBytes("p3\0\0data")),
                     ("tEXt", Encoding.UTF8.GetBytes("XML:com.adobe.xmp\0x")),
                 })
        {
            var detected = AttachmentImageProbe.ProbeImage(Png(
                ("IHDR", Ihdr(1, 1, 8, 2)),
                chunk,
                ("IDAT", [1]),
                ("IEND", [])));
            Assert.True(detected.CarriesMetadata);
        }

        var valid = TestSupport.Png();
        var corruptCrc = valid.ToArray();
        corruptCrc[^1] ^= 0xFF;
        TestSupport.AssertAttachmentError(
            Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage(corruptCrc)),
            AttachmentErrorCodes.InvalidImage);

        foreach (var malformed in new[]
                 {
                     Png(("IHDR", Ihdr(1, 1, 8, 2)), ("IEND", [])),
                     Png(("IHDR", Ihdr(1, 1, 8, 2)), ("IDAT", [1]), ("IEND", [0])),
                     Png(("IHDR", Ihdr(1, 1, 8, 2)), ("IHDR", Ihdr(1, 1, 8, 2)), ("IDAT", [1]), ("IEND", [])),
                     Png(("IHDR", Ihdr(1, 1, 4, 2)), ("IDAT", [1]), ("IEND", [])),
                     Png(("IHDR", Ihdr(1, 1, 8, 2)), ("IDAT", [1])),
                 })
        {
            TestSupport.AssertAttachmentError(
                Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage(malformed)),
                AttachmentErrorCodes.InvalidImage);
        }
    }

    [Fact]
    public void ProbeImage_JpegMetadataPrecisionComponentsAndStructure()
    {
        var xmp = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0<x/>");
        var icc = Encoding.ASCII.GetBytes("ICC_PROFILE\0data");
        var photoshop = Encoding.ASCII.GetBytes("Photoshop 3.0\0data");
        foreach (var segment in new (byte Marker, byte[] Payload)[]
                 {
                     (0xE1, xmp),
                     (0xE2, icc),
                     (0xED, photoshop),
                     (0xFE, Encoding.ASCII.GetBytes("comment")),
                 })
        {
            Assert.True(AttachmentImageProbe.ProbeImage(Jpeg(8, 3, 3, 8, [segment])).CarriesMetadata);
        }

        var gray = AttachmentImageProbe.ProbeImage(Jpeg(8, 3, 1, 8, []));
        Assert.Equal("b-w", gray.Space);
        Assert.Equal("uchar", gray.Depth);
        var cmyk = AttachmentImageProbe.ProbeImage(Jpeg(8, 3, 4, 8, []));
        Assert.Equal("cmyk", cmyk.Space);
        var deep = AttachmentImageProbe.ProbeImage(Jpeg(8, 3, 3, 12, []));
        Assert.Equal("ushort", deep.Depth);

        var progressive = TestSupport.MakeJpeg(4, 2);
        progressive[Array.IndexOf(progressive, (byte)0xC0)] = 0xC2;
        Assert.Equal(4, AttachmentImageProbe.ProbeImage(progressive).Width);

        var withoutSof = new List<byte> { 0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x04, 0x01, 0x02, 0xFF, 0xD9 };
        TestSupport.AssertAttachmentError(
            Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage([.. withoutSof])),
            AttachmentErrorCodes.InvalidImage);

        var badMarker = new List<byte> { 0xFF, 0xD8, 0x00, 0x01 };
        TestSupport.AssertAttachmentError(
            Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage([.. badMarker])),
            AttachmentErrorCodes.InvalidImage);
    }

    [Fact]
    public void ProbeImage_WebpAnimatedExtendedAlphaMetadataAndMalformed()
    {
        var vp8x = new byte[10];
        vp8x[0] = 0x02 | 0x10;
        vp8x[4] = 4;
        vp8x[7] = 2;
        var anim = new byte[6];
        var anmf = new byte[16];
        var animated = Webp(
            ("VP8X", vp8x),
            ("ANIM", anim),
            ("ANMF", anmf));
        var detected = AttachmentImageProbe.ProbeImage(animated);
        Assert.True(detected.Animated);
        Assert.True(detected.HasAlpha);
        Assert.Equal(5, detected.Width);
        Assert.Equal(3, detected.Height);

        var withMetadata = AttachmentImageProbe.ProbeImage(Webp(
            ("VP8L", [0x2F, 0, 0, 0, 0]),
            ("EXIF", [1, 2]),
            ("XMP ", [3]),
            ("ICCP", [4])));
        Assert.True(withMetadata.CarriesMetadata);
        Assert.Equal(1, withMetadata.Width);
        Assert.Equal(1, withMetadata.Height);

        var lossy = AttachmentImageProbe.ProbeImage(Webp(("VP8 ", [0, 0, 0, 0x9D, 0x01, 0x2A, 4, 0, 2, 0])));
        Assert.Equal(4, lossy.Width);
        Assert.Equal(2, lossy.Height);
        Assert.False(lossy.HasAlpha);

        foreach (var malformed in new[]
                 {
                     Webp(("VP8L", [0x00, 0, 0, 0, 0])),
                     Webp(("VP8 ", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0])),
                     Webp(("VP8X", [0x02, 0, 0, 0, 4, 0, 0, 2, 0, 0])),
                     Webp(("EXIF", [1])),
                     [1, 2, 3],
                 })
        {
            TestSupport.AssertAttachmentError(
                Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage(malformed)),
                AttachmentErrorCodes.InvalidImage);
        }
    }

    [Fact]
    public void ProbeImage_GifMetadataExtensionsAndMalformedBlocks()
    {
        var plain = TestSupport.MakeGif(2, 3);
        var comment = new List<byte>();
        comment.AddRange(plain[..(plain.Length - 1)]);
        comment.AddRange([0x21, 0xFE, 3, (byte)'a', (byte)'b', (byte)'c', 0, 0x3B]);
        var commented = AttachmentImageProbe.ProbeImage([.. comment]);
        Assert.True(commented.CarriesMetadata);
        Assert.False(commented.Animated);

        var xmp = Encoding.ASCII.GetBytes("XMP DataXMP");
        var xmpBlock = new List<byte>();
        xmpBlock.AddRange(plain[..(plain.Length - 1)]);
        xmpBlock.AddRange([0x21, 0xFF, 11]);
        xmpBlock.AddRange(xmp);
        xmpBlock.AddRange([1, 0x41, 0, 0x3B]);
        Assert.True(AttachmentImageProbe.ProbeImage([.. xmpBlock]).CarriesMetadata);

        var noTrailer = plain[..(plain.Length - 1)];
        var unknownBlock = new List<byte>(plain[..(plain.Length - 1)]) { 0x99, 0x3B };
        var zeroSize = TestSupport.MakeGif(0, 0);
        foreach (var malformed in new[] { noTrailer, [.. unknownBlock], zeroSize, plain[..6] })
        {
            TestSupport.AssertAttachmentError(
                Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage(malformed)),
                AttachmentErrorCodes.InvalidImage);
        }
    }

    [Fact]
    public void DetectImage_ChecksPixelBudgetBeforeDimensionAndSupportsOptionalLimits()
    {
        var both = Assert.Throws<AttachmentException>(
            () => AttachmentImageProbe.DetectImage(TestSupport.MakePng(3, 2), maxPixels: 5, maxDimension: 2));
        TestSupport.AssertAttachmentError(both, AttachmentErrorCodes.ImageTooManyPixels);
        var dimension = Assert.Throws<AttachmentException>(
            () => AttachmentImageProbe.DetectImage(TestSupport.MakePng(3, 2), maxPixels: 6, maxDimension: 2));
        TestSupport.AssertAttachmentError(dimension, AttachmentErrorCodes.ImageDimensionTooLarge);
        Assert.Equal(3, AttachmentImageProbe.DetectImage(TestSupport.MakePng(3, 2)).Width);
    }

    private static byte[] Png(params (string Type, byte[] Payload)[] chunks)
    {
        var bytes = new List<byte>([137, 80, 78, 71, 13, 10, 26, 10]);
        foreach (var (type, payload) in chunks)
        {
            var length = (uint)payload.Length;
            bytes.AddRange([
                (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length,
            ]);
            var crcInput = new List<byte>(Encoding.ASCII.GetBytes(type));
            crcInput.AddRange(payload);
            bytes.AddRange(crcInput);
            var crc = Crc32(crcInput);
            bytes.AddRange([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
        }

        return [.. bytes];
    }

    private static byte[] Ihdr(int width, int height, byte bitDepth, byte colorType)
    {
        var payload = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), (uint)height);
        payload[8] = bitDepth;
        payload[9] = colorType;
        return payload;
    }

    private static byte[] Jpeg(int width, int height, int components, byte precision, (byte Marker, byte[] Payload)[] segments)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        foreach (var (marker, payload) in segments)
        {
            Segment(bytes, marker, payload);
        }

        var sof = new List<byte> { precision, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components };
        for (var index = 0; index < components; index += 1)
        {
            sof.AddRange([(byte)(index + 1), 0x11, 0]);
        }

        Segment(bytes, 0xC0, sof);
        Segment(bytes, 0xDA, [1, 1, 0, 0, 0x3F, 0]);
        bytes.AddRange([0xAA, 0xFF, 0xD9]);
        return [.. bytes];
    }

    private static byte[] Webp(params (string Fourcc, byte[] Payload)[] chunks)
    {
        var bytes = new List<byte>(Encoding.ASCII.GetBytes("RIFF"));
        bytes.AddRange([0, 0, 0, 0]);
        bytes.AddRange(Encoding.ASCII.GetBytes("WEBP"));
        foreach (var (fourcc, payload) in chunks)
        {
            bytes.AddRange(Encoding.ASCII.GetBytes(fourcc));
            bytes.AddRange(BitConverter.GetBytes((uint)payload.Length));
            bytes.AddRange(payload);
            if ((payload.Length & 1) != 0)
            {
                bytes.Add(0);
            }
        }

        var riff = (uint)(bytes.Count - 8);
        bytes[4] = (byte)riff;
        bytes[5] = (byte)(riff >> 8);
        bytes[6] = (byte)(riff >> 16);
        bytes[7] = (byte)(riff >> 24);
        return [.. bytes];
    }

    private static void Segment(List<byte> bytes, byte marker, IReadOnlyList<byte> payload)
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
