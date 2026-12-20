namespace Dsh.Attachment.Local.Tests;

using Dsh.Ai;

/// <summary>上游 <c>tests/store.spec.ts</c> 的发布与准备判据。</summary>
public sealed class AttachmentImageStoreTests
{
    private static string NewRoot(out string temp)
    {
        temp = TestSupport.NewTempRoot();
        return Path.Join(temp, "attachments", "v1");
    }

    [Fact]
    public async Task SaveImage_PublishesContentAddressedObjectAndDeduplicates()
    {
        var root = NewRoot(out var temp);
        try
        {
            var png = TestSupport.Png();
            var sha = TestSupport.Sha256Hex(png);
            var limits = TestSupport.Limits();
            var policy = TestSupport.Policy();

            var first = await AttachmentImageStore.SaveImageFileAsync(
                root, new SaveImageAttachment(png, ImageMediaType.Png, "/private/tmp/pixel.png"), limits, policy);
            var second = await AttachmentImageStore.SaveImageFileAsync(
                root, new SaveImageAttachment(png, ImageMediaType.Png), limits, policy);

            Assert.Equal(
                new ImageAttachmentRef(
                    new AttachmentId($"sha256:{sha}"), ImageMediaType.Png, png.LongLength, 1, 1, "pixel.png"),
                first);
            Assert.Equal(first.AttachmentId, second.AttachmentId);
            var objectPath = Path.Join(root, "objects", sha[..2], sha);
            Assert.Equal(png, await File.ReadAllBytesAsync(objectPath));
            Assert.True(File.GetAttributes(objectPath).HasFlag(FileAttributes.ReadOnly));

            TestSupport.ClearReadOnly(objectPath);
            await AttachmentImageStore.SaveImageFileAsync(
                root, new SaveImageAttachment(png, ImageMediaType.Png), limits, policy);
            Assert.True(File.GetAttributes(objectPath).HasFlag(FileAttributes.ReadOnly));

            var stored = await AttachmentImageStore.ReadImageFileAsync(root, first);
            Assert.Equal(first, stored.Ref);
            Assert.Equal(png, stored.Data);
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task PrepareAndValidate_DoNotTouchStorageAndRejectInvalidImages()
    {
        var root = NewRoot(out var temp);
        try
        {
            var png = TestSupport.Png();
            var limits = TestSupport.Limits();
            var policy = TestSupport.Policy();

            await AttachmentImageStore.ValidateImageFileAsync(
                new SaveImageAttachment(png, ImageMediaType.Png), limits, policy);
            Assert.False(Directory.Exists(root));

            var invalid = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.ValidateImageFileAsync(
                    new SaveImageAttachment([1, 2, 3], ImageMediaType.Png), limits, policy));
            TestSupport.AssertAttachmentError(
                invalid, AttachmentErrorCodes.InvalidImage, "Unsupported or malformed image data.");

            var tooLarge = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.ValidateImageFileAsync(
                    new SaveImageAttachment(png, ImageMediaType.Png), limits with { MaxImageBytes = 1 }, policy));
            TestSupport.AssertAttachmentError(
                tooLarge, AttachmentErrorCodes.ImageTooLarge, "Image exceeds the configured byte limit.");
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task SaveImage_RejectsEmptyMismatchLimitsAndDropsControlOnlyName()
    {
        var root = NewRoot(out var temp);
        try
        {
            var png = TestSupport.Png();
            var limits = TestSupport.Limits();
            var policy = TestSupport.Policy();

            var empty = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.SaveImageFileAsync(
                    root, new SaveImageAttachment([], ImageMediaType.Png), limits, policy));
            TestSupport.AssertAttachmentError(empty, AttachmentErrorCodes.InvalidImage, "Image is empty.");

            var mismatch = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.SaveImageFileAsync(
                    root, new SaveImageAttachment(png, ImageMediaType.Jpeg), limits, policy));
            TestSupport.AssertAttachmentError(
                mismatch, AttachmentErrorCodes.ImageTypeMismatch, "Declared image type does not match its bytes.");

            var tooLarge = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.SaveImageFileAsync(
                    root,
                    new SaveImageAttachment(png, ImageMediaType.Png),
                    limits with { MaxImageBytes = 1 },
                    policy));
            TestSupport.AssertAttachmentError(tooLarge, AttachmentErrorCodes.ImageTooLarge);

            var wide = TestSupport.MakePng(5, 5);
            var tooMany = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.SaveImageFileAsync(
                    root, new SaveImageAttachment(wide, ImageMediaType.Png), limits, policy));
            TestSupport.AssertAttachmentError(tooMany, AttachmentErrorCodes.ImageTooManyPixels);

            var tooWide = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.SaveImageFileAsync(
                    root,
                    new SaveImageAttachment(wide, ImageMediaType.Png),
                    limits with { MaxImagePixels = 25, MaxImageDimension = 4 },
                    policy));
            TestSupport.AssertAttachmentError(tooWide, AttachmentErrorCodes.ImageDimensionTooLarge);

            var unnamed = await AttachmentImageStore.SaveImageFileAsync(
                root, new SaveImageAttachment(png, ImageMediaType.Png, "\0"), limits, policy);
            Assert.Null(unnamed.Name);
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }
}
