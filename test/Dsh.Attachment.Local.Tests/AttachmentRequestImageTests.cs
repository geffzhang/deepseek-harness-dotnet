namespace Dsh.Attachment.Local.Tests;

using Dsh.Ai;

/// <summary>请求图片变体描述符、直通、缓存校验与缓存隔离判据（§1092）。</summary>
public sealed class AttachmentRequestImageTests
{
    [Fact]
    public void VariantId_HashesExactDescriptorAndChangesWithEveryRouteInput()
    {
        var png = TestSupport.Png();
        var attachment = TestSupport.ImageRef(png);
        var target = new ImageRequestTarget(1302, 1302, 2_097_152);
        var descriptor =
            "{\"transformVersion\":\"request-image-v6\",\"attachmentId\":\""
            + attachment.AttachmentId.Value
            + "\",\"targetWidth\":1302,\"targetHeight\":1302,\"encodedByteBudget\":2097152,"
            + "\"encoding\":{\"webpQualities\":[85,75,60],\"webpEffort\":0,\"jpegQualities\":[85,75,60],"
            + "\"order\":[\"alpha:webp\",\"opaque:jpeg\"],\"colourspace\":\"srgb\"}}";
        Assert.Equal(descriptor, AttachmentRequestImage.Descriptor(attachment, target));
        var variant = AttachmentRequestImage.RequestImageVariantId(attachment, target);
        Assert.Equal($"sha256:{TestSupport.Sha256Hex(descriptor)}", variant.Value);
        Assert.Equal("request-image-v6", AttachmentRequestImage.RequestImageTransformVersion);

        Assert.NotEqual(variant, AttachmentRequestImage.RequestImageVariantId(attachment, target with { Width = 1303 }));
        Assert.NotEqual(variant, AttachmentRequestImage.RequestImageVariantId(attachment, target with { Height = 1303 }));
        Assert.NotEqual(variant, AttachmentRequestImage.RequestImageVariantId(attachment, target with { MaxBytes = 2_097_153 }));
        Assert.NotEqual(
            variant,
            AttachmentRequestImage.RequestImageVariantId(
                attachment with { AttachmentId = new AttachmentId($"sha256:{new string('f', 64)}") }, target));

        // 引用里的宽高/名字不进入描述符；只有 attachmentId 与路由目标是身份输入。
        Assert.Equal(variant, AttachmentRequestImage.RequestImageVariantId(attachment with { Width = 99, Name = "renamed.png" }, target));
    }

    [Fact]
    public void ValidateTarget_RejectsNonPositiveWidthHeightAndBudget()
    {
        var width = Assert.Throws<AttachmentException>(
            () => AttachmentRequestImage.ValidateTarget(new ImageRequestTarget(0, 4, 100)));
        TestSupport.AssertAttachmentError(
            width, AttachmentErrorCodes.InvalidAttachmentRef, "Image request width must be a positive integer.");

        var height = Assert.Throws<AttachmentException>(
            () => AttachmentRequestImage.ValidateTarget(new ImageRequestTarget(8, -1, 100)));
        TestSupport.AssertAttachmentError(
            height, AttachmentErrorCodes.InvalidAttachmentRef, "Image request height must be a positive integer.");

        var budget = Assert.Throws<AttachmentException>(
            () => AttachmentRequestImage.ValidateTarget(new ImageRequestTarget(8, 4, 0)));
        TestSupport.AssertAttachmentError(
            budget, AttachmentErrorCodes.InvalidAttachmentRef, "Image request maxBytes must be a positive integer.");

        AttachmentRequestImage.ValidateTarget(new ImageRequestTarget(8, 4, 1));
    }

    [Fact]
    public async Task ReadRequestImageFile_PassesThroughInBudgetSourceAndNeverWritesCache()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var attachmentsRoot = Path.Join(temp, "attachments", "v1");
            var cacheRoot = Path.Join(temp, "cache", "attachments");
            var png = TestSupport.Png();
            var reference = await AttachmentImageStore.SaveImageFileAsync(
                attachmentsRoot,
                new SaveImageAttachment(png, ImageMediaType.Png),
                TestSupport.Limits(),
                TestSupport.Policy());
            var stored = await AttachmentImageStore.ReadImageFileAsync(attachmentsRoot, reference);

            var exact = new ImageRequestTarget(1, 1, png.LongLength);
            var request = await AttachmentRequestImage.ReadRequestImageFileAsync(cacheRoot, stored, exact);
            Assert.Equal(AttachmentRequestImage.RequestImageVariantId(reference, exact), request.VariantId);
            Assert.Equal(reference, request.Attachment);
            Assert.Equal(png, request.Data);
            Assert.Equal(ImageMediaType.Png, request.MediaType);
            Assert.Equal(png.LongLength, request.Bytes);
            Assert.Equal(1, request.Width);
            Assert.Equal(1, request.Height);
            Assert.Equal("uchar", request.Depth);
            Assert.Equal("srgb", request.Space);
            Assert.False(request.HasAlpha);

            var larger = new ImageRequestTarget(8, 8, 1024 * 1024);
            var enlarged = await AttachmentRequestImage.ReadRequestImageFileAsync(cacheRoot, stored, larger);
            Assert.Equal(png, enlarged.Data);
            Assert.Equal(1, enlarged.Width);
            Assert.Equal(1, enlarged.Height);
            Assert.NotEqual(request.VariantId, enlarged.VariantId);

            var hash = request.VariantId.Value["sha256:".Length..];
            Assert.False(File.Exists(Path.Join(cacheRoot, "request-images", hash[..2], hash)));
            Assert.False(Directory.Exists(Path.Join(attachmentsRoot, "request-images")));
            Assert.False(Directory.Exists(cacheRoot));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ReadRequestImageFile_RejectsNonPassThroughWhenCacheIsAbsentAndValidatesTarget()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var attachmentsRoot = Path.Join(temp, "attachments", "v1");
            var cacheRoot = Path.Join(temp, "cache", "attachments");
            var png = TestSupport.Png();
            var reference = await AttachmentImageStore.SaveImageFileAsync(
                attachmentsRoot,
                new SaveImageAttachment(png, ImageMediaType.Png),
                TestSupport.Limits(),
                TestSupport.Policy());
            var stored = await AttachmentImageStore.ReadImageFileAsync(attachmentsRoot, reference);

            var budgetError = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentRequestImage.ReadRequestImageFileAsync(
                    cacheRoot, stored, new ImageRequestTarget(1, 1, 1)));
            TestSupport.AssertAttachmentError(
                budgetError,
                AttachmentErrorCodes.AttachmentWriteFailed,
                "The request image could not be encoded to the verified 8-bit sRGB form.");

            var needsDownscale = stored with
            {
                Ref = stored.Ref with { Width = 2, Height = 2 },
            };
            var scaleError = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentRequestImage.ReadRequestImageFileAsync(
                    cacheRoot, needsDownscale, new ImageRequestTarget(1, 1, 1024 * 1024)));
            TestSupport.AssertAttachmentError(scaleError, AttachmentErrorCodes.AttachmentWriteFailed);
            Assert.False(Directory.Exists(cacheRoot));

            var invalidTarget = new ImageRequestTarget(0, 1, 10);
            var invalid = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentRequestImage.ReadRequestImageFileAsync(cacheRoot, stored, invalidTarget));
            TestSupport.AssertAttachmentError(
                invalid, AttachmentErrorCodes.InvalidAttachmentRef, "Image request width must be a positive integer.");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => AttachmentRequestImage.ReadRequestImageFileAsync(
                    cacheRoot, stored, invalidTarget, cancelled.Token));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ReadRequestImageFile_ReusesCompatibleCacheAndRejectsEveryStaleShape()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var attachmentsRoot = Path.Join(temp, "attachments", "v1");
            var cacheRoot = Path.Join(temp, "cache", "attachments");
            var png = TestSupport.Png();
            var reference = await AttachmentImageStore.SaveImageFileAsync(
                attachmentsRoot,
                new SaveImageAttachment(png, ImageMediaType.Png),
                TestSupport.Limits(),
                TestSupport.Policy());
            var stored = await AttachmentImageStore.ReadImageFileAsync(attachmentsRoot, reference);
            var target = new ImageRequestTarget(1, 1, 1);
            var variant = AttachmentRequestImage.RequestImageVariantId(reference, target);
            var hash = variant.Value["sha256:".Length..];
            var path = Path.Join(cacheRoot, "request-images", hash[..2], hash);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var cachedPng = TestSupport.MakePng(1, 1);
            await File.WriteAllBytesAsync(path, cachedPng);
            var fromPng = await AttachmentRequestImage.ReadRequestImageFileAsync(cacheRoot, stored, target);
            Assert.Equal(cachedPng, fromPng.Data);
            Assert.Equal(ImageMediaType.Png, fromPng.MediaType);
            Assert.Equal(cachedPng.LongLength, fromPng.Bytes);
            Assert.Equal(variant, fromPng.VariantId);
            Assert.Equal(reference, fromPng.Attachment);
            Assert.Equal(cachedPng, await File.ReadAllBytesAsync(path));

            var cachedJpeg = TestSupport.MakeJpeg(1, 1);
            await File.WriteAllBytesAsync(path, cachedJpeg);
            var fromJpeg = await AttachmentRequestImage.ReadRequestImageFileAsync(cacheRoot, stored, target);
            Assert.Equal(cachedJpeg, fromJpeg.Data);
            Assert.Equal(ImageMediaType.Jpeg, fromJpeg.MediaType);
            Assert.Equal(1, fromJpeg.Width);
            Assert.Equal(1, fromJpeg.Height);
            Assert.False(fromJpeg.HasAlpha);

            foreach (var stale in new[]
                     {
                         TestSupport.MakePng(2, 1),
                         TestSupport.MakePng(1, 1, bitDepth: 16),
                         TestSupport.MakePng(1, 1, colorType: 6),
                         new byte[] { 1, 2, 3 },
                     })
            {
                await File.WriteAllBytesAsync(path, stale);
                var error = await Assert.ThrowsAsync<AttachmentException>(
                    () => AttachmentRequestImage.ReadRequestImageFileAsync(cacheRoot, stored, target));
                TestSupport.AssertAttachmentError(
                    error,
                    AttachmentErrorCodes.AttachmentWriteFailed,
                    "The request image could not be encoded to the verified 8-bit sRGB form.");
            }

            // 缓存键由目标决定：另一个目标不会被坏缓存拖累。
            var wider = new ImageRequestTarget(8, 8, 1024 * 1024);
            var passthrough = await AttachmentRequestImage.ReadRequestImageFileAsync(cacheRoot, stored, wider);
            Assert.Equal(png, passthrough.Data);
            Assert.False(Directory.Exists(Path.Join(attachmentsRoot, "request-images")));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }
}
