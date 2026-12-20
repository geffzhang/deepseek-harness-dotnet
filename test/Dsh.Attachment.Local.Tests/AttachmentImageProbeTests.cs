namespace Dsh.Attachment.Local.Tests;

using Dsh.Ai;

/// <summary>上游 <c>tests/image.spec.ts</c> 对应的纯托管头探测判据。</summary>
public sealed class AttachmentImageProbeTests
{
    [Fact]
    public void ProbeImage_ParsesCleanPngFixtureAndSupportedHeaders()
    {
        var png = AttachmentImageProbe.ProbeImage(TestSupport.Png());
        Assert.Equal(
            new DetectedImage(ImageMediaType.Png, 1, 1, false, false, "uchar", "srgb", false),
            png);

        var rgba = AttachmentImageProbe.ProbeImage(TestSupport.MakePng(3, 2, colorType: 6));
        Assert.Equal(
            new DetectedImage(ImageMediaType.Png, 3, 2, false, false, "uchar", "srgb", true),
            rgba);

        var wide = AttachmentImageProbe.ProbeImage(TestSupport.MakePng(7, 5, bitDepth: 16));
        Assert.Equal(
            new DetectedImage(ImageMediaType.Png, 7, 5, false, false, "ushort", "rgb16", false),
            wide);

        var profiled = AttachmentImageProbe.ProbeImage(TestSupport.MakePng(4, 2, withIccProfile: true));
        Assert.True(profiled.CarriesMetadata);
    }

    [Fact]
    public void ProbeImage_ReportsJpegOrientationWebpAndGifMetadata()
    {
        var jpeg = AttachmentImageProbe.ProbeImage(TestSupport.MakeJpeg(4, 2));
        Assert.Equal(
            new DetectedImage(ImageMediaType.Jpeg, 4, 2, false, false, "uchar", "srgb", false),
            jpeg);

        var oriented = AttachmentImageProbe.ProbeImage(TestSupport.MakeJpeg(4, 2, orientation: 6));
        Assert.Equal(ImageMediaType.Jpeg, oriented.MediaType);
        Assert.Equal(2, oriented.Width);
        Assert.Equal(4, oriented.Height);
        Assert.True(oriented.CarriesMetadata);

        var webp = AttachmentImageProbe.ProbeImage(TestSupport.MakeWebp(5, 3, hasAlpha: true));
        Assert.Equal(
            new DetectedImage(ImageMediaType.Webp, 5, 3, false, false, "uchar", "srgb", true),
            webp);

        var gif = AttachmentImageProbe.ProbeImage(TestSupport.MakeGif(3, 2));
        Assert.Equal(
            new DetectedImage(ImageMediaType.Gif, 3, 2, false, false, "uchar", "srgb", true),
            gif);

        var animated = AttachmentImageProbe.ProbeImage(TestSupport.TwoFrameGif());
        Assert.True(animated.Animated);
        Assert.Equal(ImageMediaType.Gif, animated.MediaType);
    }

    [Fact]
    public void DetectImage_RejectsMalformedTruncatedAndAppliesLimitsInOrder()
    {
        var malformed = Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage([1, 2, 3]));
        TestSupport.AssertAttachmentError(
            malformed, AttachmentErrorCodes.InvalidImage, "Unsupported or malformed image data.");

        var empty = Assert.Throws<AttachmentException>(() => AttachmentImageProbe.ProbeImage([]));
        TestSupport.AssertAttachmentError(
            empty, AttachmentErrorCodes.InvalidImage, "Unsupported or malformed image data.");

        var complete = TestSupport.Png();
        var truncated = complete[..62];
        var truncatedError = Assert.Throws<AttachmentException>(() => AttachmentImageProbe.DetectImage(truncated));
        TestSupport.AssertAttachmentError(truncatedError, AttachmentErrorCodes.InvalidImage);

        var tooMany = Assert.Throws<AttachmentException>(
            () => AttachmentImageProbe.DetectImage(TestSupport.MakePng(3, 2), maxPixels: 5));
        TestSupport.AssertAttachmentError(
            tooMany,
            AttachmentErrorCodes.ImageTooManyPixels,
            "Image exceeds the configured decoded-pixel limit.");

        var sideError = Assert.Throws<AttachmentException>(
            () => AttachmentImageProbe.DetectImage(TestSupport.MakePng(3, 2), maxDimension: 2));
        TestSupport.AssertAttachmentError(
            sideError,
            AttachmentErrorCodes.ImageDimensionTooLarge,
            "Image exceeds the configured per-side pixel limit.");

        var atLimit = AttachmentImageProbe.DetectImage(TestSupport.MakePng(3, 2), maxPixels: 6, maxDimension: 3);
        Assert.Equal(3, atLimit.Width);
        Assert.Equal(2, atLimit.Height);
    }

    [Theory]
    [InlineData(true, ImageMediaType.Webp, false, true)]
    [InlineData(true, ImageMediaType.Jpeg, false, false)]
    [InlineData(true, ImageMediaType.Webp, true, true)]
    [InlineData(false, ImageMediaType.Webp, false, true)]
    [InlineData(false, ImageMediaType.Jpeg, true, false)]
    public void EncodedAlphaIsCompatible_MatchesUpstreamTruthTable(
        bool sourceAlpha,
        ImageMediaType outputMediaType,
        bool outputAlpha,
        bool expected)
    {
        Assert.Equal(expected, AttachmentImageProbe.EncodedAlphaIsCompatible(sourceAlpha, outputMediaType, outputAlpha));
        Assert.True(AttachmentImageProbe.EncodedAlphaIsCompatible(null, outputMediaType, outputAlpha));
    }
}
