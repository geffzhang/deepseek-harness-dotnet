namespace Dsh.Attachment.Local.Tests;

using Dsh.Ai;

public sealed class LocalAttachmentStoreTests
{
    [Fact]
    public void Store_ResolvesDefaultsMediaTypesHostPathsAndRejectsInvalidConcurrency()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var store = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = temp });
            Assert.Equal(Path.Join(temp, "attachments", "v1"), store.Root);
            Assert.Equal(20L * 1024 * 1024, store.ImageLimits.MaxImageBytes);
            Assert.Equal(20, store.ImageLimits.MaxImagesPerMessage);
            Assert.Equal(200L * 1024 * 1024, store.ImageLimits.MaxMessageImageBytes);
            Assert.Equal(64_000_000, store.ImageLimits.MaxImagePixels);
            Assert.Equal(8192, store.ImageLimits.MaxImageDimension);
            Assert.Equal(
                [ImageMediaType.Png, ImageMediaType.Jpeg, ImageMediaType.Webp, ImageMediaType.Gif],
                store.ImageLimits.MediaTypes);
            Assert.Equal(
                new NormalizationPolicy(2048L * 2048, 8192, 4L * 1024 * 1024),
                store.NormalizationPolicy);
            Assert.Equal(2, store.ImageCompressionConcurrency);

            var png = TestSupport.Png();
            var reference = TestSupport.ImageRef(png);
            var digest = TestSupport.Sha256Hex(png);
            Assert.Equal(
                Path.Join(temp, "attachments", "v1", "objects", digest[..2], digest),
                store.ImageHostPath(reference));
            var invalid = Assert.Throws<AttachmentException>(
                () => store.ImageHostPath(reference with { AttachmentId = new AttachmentId("invalid") }));
            TestSupport.AssertAttachmentError(
                invalid, AttachmentErrorCodes.InvalidAttachmentRef, "Attachment reference is invalid.");

            var custom = new LocalAttachmentStore(new AttachmentLocalConfig
            {
                DshHome = temp,
                MaxImageBytes = 101,
                MaxImagesPerMessage = 3,
                MaxMessageImageBytes = 505,
                MaxImagePixels = 707,
                MaxImageDimension = 11,
                NormalizedImageMaxPixels = 13,
                NormalizedImageMaxDimension = 17,
                NormalizedImageMaxBytes = 19,
                ImageCompressionConcurrency = 1,
            });
            Assert.Equal(101, custom.ImageLimits.MaxImageBytes);
            Assert.Equal(3, custom.ImageLimits.MaxImagesPerMessage);
            Assert.Equal(505, custom.ImageLimits.MaxMessageImageBytes);
            Assert.Equal(707, custom.ImageLimits.MaxImagePixels);
            Assert.Equal(11, custom.ImageLimits.MaxImageDimension);
            Assert.Equal(new NormalizationPolicy(13, 17, 19), custom.NormalizationPolicy);
            Assert.Equal(1, custom.ImageCompressionConcurrency);

            foreach (var bad in new[] { 0, 9, -1 })
            {
                var error = Assert.Throws<ArgumentException>(
                    () => new LocalAttachmentStore(new AttachmentLocalConfig
                    {
                        DshHome = temp,
                        ImageCompressionConcurrency = bad,
                    }));
                Assert.Equal(
                    "attachment-local: imageCompressionConcurrency must be an integer from 1 through 8",
                    error.Message);
            }
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task Store_SavesReadsAndStreamsThroughServiceBoundary()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var store = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = temp });
            var png = TestSupport.Png();
            var reference = await store.SaveImageAsync(
                new SaveImageAttachment(png, ImageMediaType.Png, "/private/tmp/pixel.png"));
            Assert.Equal("pixel.png", reference.Name);
            Assert.Equal(ImageMediaType.Png, reference.MediaType);
            Assert.Equal(png.LongLength, reference.Bytes);
            Assert.Equal(1, reference.Width);
            Assert.Equal(1, reference.Height);
            Assert.Null(reference.OriginalDimensions);

            var read = await store.ReadImageAsync(reference);
            Assert.Equal(reference, read.Ref);
            Assert.Equal(png, read.Data);
            var hostPath = store.ImageHostPath(reference);
            var digest = TestSupport.Sha256Hex(png);
            Assert.Equal(Path.Join(store.Root, "objects", digest[..2], digest), hostPath);
            Assert.Equal(png, await File.ReadAllBytesAsync(hostPath));
            Assert.True(File.GetAttributes(hostPath).HasFlag(FileAttributes.ReadOnly));

            var deduplicated = await store.SaveImageAsync(new SaveImageAttachment(png, ImageMediaType.Png));
            Assert.Equal(reference.AttachmentId, deduplicated.AttachmentId);
            Assert.Null(deduplicated.Name);

            var request = await store.ReadImageRequestAsync(reference, new ImageRequestTarget(4, 4, 1024 * 1024));
            Assert.Equal(AttachmentRequestImage.RequestImageVariantId(reference, new ImageRequestTarget(4, 4, 1024 * 1024)), request.VariantId);
            Assert.Equal(png, request.Data);
            Assert.Equal(reference, request.Attachment);

            byte[] fileData = [0, 1, 2, 255];
            var file = await store.SaveFileAsync(new SaveFileAttachment(fileData, "notes.bin"));
            var filePath = store.FileHostPath(file);
            Assert.Contains(Path.Join("files", file.AttachmentId.Value["sha256:".Length..][..2]), filePath);
            Assert.Equal(fileData, await File.ReadAllBytesAsync(filePath));

            var streamed = await store.SaveFileStreamAsync(
                new SaveFileStreamAttachment(Chunks(fileData[..2], fileData[2..]), Name: "stream.bin"));
            Assert.Equal(file.AttachmentId, streamed.AttachmentId);
            Assert.Equal("stream.bin", streamed.Name);
            Assert.Equal(fileData, await File.ReadAllBytesAsync(store.FileHostPath(streamed)));
            var chunks = await ReadAll(store.ReadFileStream(streamed));
            var joined = chunks.SelectMany(chunk => chunk).ToArray();
            Assert.Equal(fileData, joined);
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task Store_PreparesImageBatchBeforeAnyWriteAndPreservesInputOrder()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var dshHome = Path.Join(temp, "batch");
            var store = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = dshHome });
            var first = TestSupport.MakePng(2, 1);
            var second = TestSupport.MakePng(1, 2);
            var refs = await store.SaveImagesAsync(
            [
                new SaveImageAttachment(first, ImageMediaType.Png, "first.png"),
                new SaveImageAttachment(second, ImageMediaType.Png, "second.png"),
            ]);
            Assert.Equal(["first.png", "second.png"], refs.Select(r => r.Name));
            Assert.Equal(2, refs[0].Width);
            Assert.Equal(1, refs[0].Height);
            Assert.Equal(1, refs[1].Width);
            Assert.Equal(2, refs[1].Height);
            Assert.Equal(first, (await store.ReadImageAsync(refs[0])).Data);
            Assert.Equal(second, (await store.ReadImageAsync(refs[1])).Data);

            var freshHome = Path.Join(temp, "batch-failure");
            var fresh = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = freshHome });
            var invalidBatch = await Assert.ThrowsAsync<AttachmentException>(
                () => fresh.SaveImagesAsync(
                [
                    new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Png),
                    new SaveImageAttachment([1, 2, 3], ImageMediaType.Png),
                ]));
            TestSupport.AssertAttachmentError(
                invalidBatch, AttachmentErrorCodes.InvalidImage, "Unsupported or malformed image data.");
            Assert.False(Directory.Exists(fresh.Root));

            var invalid = await Assert.ThrowsAsync<AttachmentException>(
                () => fresh.ValidateImageAsync(new SaveImageAttachment([1, 2, 3], ImageMediaType.Png)));
            TestSupport.AssertAttachmentError(invalid, AttachmentErrorCodes.InvalidImage);
            await fresh.ValidateImageAsync(new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Png));
            Assert.False(Directory.Exists(fresh.Root));

            var limited = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = freshHome, MaxImageBytes = 1 });
            var tooLarge = await Assert.ThrowsAsync<AttachmentException>(
                () => limited.ValidateImageAsync(new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Png)));
            TestSupport.AssertAttachmentError(
                tooLarge, AttachmentErrorCodes.ImageTooLarge, "Image exceeds the configured byte limit.");
            Assert.False(Directory.Exists(limited.Root));

            var oneImage = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = freshHome, MaxImagesPerMessage = 1 });
            var tooMany = await Assert.ThrowsAsync<AttachmentException>(
                () => oneImage.SaveImagesAsync(
                [
                    new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Png),
                    new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Png),
                ]));
            TestSupport.AssertAttachmentError(
                tooMany, AttachmentErrorCodes.TooManyImages, "Image batch exceeds the configured image-count limit.");

            var tinyTotal = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = freshHome, MaxMessageImageBytes = 10 });
            var total = await Assert.ThrowsAsync<AttachmentException>(
                () => tinyTotal.SaveImagesAsync([new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Png)]));
            TestSupport.AssertAttachmentError(
                total, AttachmentErrorCodes.ImagesTooLarge, "Image batch exceeds the configured aggregate image-byte limit.");

            var pngOnly = TestSupport.Limits() with { MediaTypes = [ImageMediaType.Png] };
            var unsupported = Assert.Throws<AttachmentException>(
                () => AttachmentImageStore.ValidateImageBatch(
                    [new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Jpeg)], pngOnly));
            TestSupport.AssertAttachmentError(
                unsupported, AttachmentErrorCodes.UnsupportedImageType, "Image type image/jpeg is not accepted by this deployment.");
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task Store_KeepsAdmittedHistoryReadableUnderStricterLimitsAndFailsNonPassThroughSaves()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var store = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = temp });
            var png = TestSupport.Png();
            var reference = await store.SaveImageAsync(new SaveImageAttachment(png, ImageMediaType.Png));
            var stricter = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = temp, MaxImageBytes = 1 });
            Assert.Equal(png, (await stricter.ReadImageAsync(reference)).Data);
            var refused = await Assert.ThrowsAsync<AttachmentException>(
                () => stricter.ValidateImageAsync(new SaveImageAttachment(png, ImageMediaType.Png)));
            TestSupport.AssertAttachmentError(refused, AttachmentErrorCodes.ImageTooLarge);

            var nonPassHome = Path.Join(temp, "non-pass");
            var nonPass = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = nonPassHome });
            var bit16 = await Assert.ThrowsAsync<AttachmentException>(
                () => nonPass.SaveImageAsync(new SaveImageAttachment(TestSupport.MakePng(1, 1, bitDepth: 16), ImageMediaType.Png)));
            TestSupport.AssertAttachmentError(
                bit16,
                AttachmentErrorCodes.AttachmentWriteFailed,
                "The 16-bit PNG could not be converted to the normalized 8-bit sRGB form.");
            var gif = await Assert.ThrowsAsync<AttachmentException>(
                () => nonPass.SaveImageAsync(new SaveImageAttachment(TestSupport.MakeGif(1, 1), ImageMediaType.Gif)));
            TestSupport.AssertAttachmentError(
                gif,
                AttachmentErrorCodes.AttachmentWriteFailed,
                "The uchar GIF could not be converted to the normalized 8-bit sRGB form.");
            Assert.False(Directory.Exists(nonPass.Root));

            var cacheRoot = Path.Join(temp, "cache");
            var policy = new ImageRequestTarget(4, 4, 1024 * 1024);
            var first = await store.ReadImageRequestAsync(reference, policy);
            Assert.Equal(png, first.Data);
            TestSupport.ForceDelete(cacheRoot);
            var reopened = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = temp });
            Assert.Equal(png, (await reopened.ReadImageAsync(reference)).Data);
            Assert.Equal(png, (await reopened.ReadImageRequestAsync(reference, policy)).Data);
            Assert.False(Directory.Exists(cacheRoot));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    private static async IAsyncEnumerable<byte[]> Chunks(params byte[][] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask;
    }

    private static async Task<List<byte[]>> ReadAll(IAsyncEnumerable<byte[]> stream)
    {
        var chunks = new List<byte[]>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
        }

        return chunks;
    }
}
