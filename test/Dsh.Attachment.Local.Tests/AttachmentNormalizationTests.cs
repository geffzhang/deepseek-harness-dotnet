namespace Dsh.Attachment.Local.Tests;

using Dsh.Ai;

/// <summary>上游 <c>tests/normalization.spec.ts</c> 的规范化纯规则与直通判据。</summary>
public sealed class AttachmentNormalizationTests
{
    private static readonly NormalizationPolicy Policy = new(2048L * 2048, 8192, 4L * 1024 * 1024);

    private static DetectedImage Clean(ImageMediaType mediaType = ImageMediaType.Png) =>
        new(mediaType, 4, 4, false, false, "uchar", "srgb", false);

    [Fact]
    public void CanPassThroughNormalization_AcceptsCleanInBudgetSourcesAndRefusesOtherwise()
    {
        Assert.True(AttachmentNormalization.CanPassThroughNormalization(Clean(), 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(Clean(ImageMediaType.Gif), 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(
            Clean() with { Animated = true }, 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(
            Clean(ImageMediaType.Jpeg) with { CarriesMetadata = true }, 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(
            Clean() with { Depth = "ushort" }, 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(
            Clean() with { Space = "rgb16" }, 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(
            Clean() with { Width = 2049, Height = 2048 }, 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(
            Clean() with { Width = 8193 }, 100, Policy));
        Assert.False(AttachmentNormalization.CanPassThroughNormalization(
            Clean(ImageMediaType.Webp), Policy.MaxBytes + 1, Policy));
        Assert.True(AttachmentNormalization.CanPassThroughNormalization(
            Clean() with { Width = 8192, Height = 4 }, 100, Policy));
    }

    [Fact]
    public async Task NormalizeImage_PassesAlreadyNormalizedSourceThroughByteIdentically()
    {
        var data = TestSupport.Png();
        var detected = AttachmentImageProbe.ProbeImage(data);

        var normalized = await AttachmentNormalization.NormalizeImageAsync(data, detected, Policy);

        Assert.Same(data, normalized.Data);
        Assert.Equal(ImageMediaType.Png, normalized.MediaType);
        Assert.Equal(1, normalized.Width);
        Assert.Equal(1, normalized.Height);
    }

    [Fact]
    public async Task NormalizeImage_RejectsNonPassThroughWithStableConversionMessages()
    {
        var sixteenBit = AttachmentImageProbe.ProbeImage(TestSupport.MakePng(7, 5, bitDepth: 16));
        var pngError = await Assert.ThrowsAsync<AttachmentException>(
            () => AttachmentNormalization.NormalizeImageAsync([1, 2, 3], sixteenBit, Policy));
        TestSupport.AssertAttachmentError(
            pngError,
            AttachmentErrorCodes.AttachmentWriteFailed,
            "The 16-bit PNG could not be converted to the normalized 8-bit sRGB form.");

        var floatPng = new DetectedImage(ImageMediaType.Png, 5000, 5000, false, false, "float", "srgb", false);
        var floatError = await Assert.ThrowsAsync<AttachmentException>(
            () => AttachmentNormalization.NormalizeImageAsync([1, 2, 3], floatPng, Policy));
        TestSupport.AssertAttachmentError(
            floatError,
            AttachmentErrorCodes.AttachmentWriteFailed,
            "The float PNG could not be converted to the normalized 8-bit sRGB form.");

        var ucharJpeg = new DetectedImage(ImageMediaType.Jpeg, 5000, 5000, false, false, "uchar", "srgb", false);
        var jpegError = await Assert.ThrowsAsync<AttachmentException>(
            () => AttachmentNormalization.NormalizeImageAsync([1, 2, 3], ucharJpeg, Policy));
        TestSupport.AssertAttachmentError(
            jpegError,
            AttachmentErrorCodes.AttachmentWriteFailed,
            "The uchar JPEG could not be converted to the normalized 8-bit sRGB form.");

        var gif = new DetectedImage(ImageMediaType.Gif, 6, 4, false, false, "uchar", "srgb", true);
        var gifError = await Assert.ThrowsAsync<AttachmentException>(
            () => AttachmentNormalization.NormalizeImageAsync(TestSupport.MakeGif(6, 4), gif, Policy));
        TestSupport.AssertAttachmentError(
            gifError,
            AttachmentErrorCodes.AttachmentWriteFailed,
            "The uchar GIF could not be converted to the normalized 8-bit sRGB form.");
    }
}
