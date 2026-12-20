namespace Dsh.Attachment.Local.Tests;

using Dsh.Ai;

/// <summary>上游 <c>tests/store.spec.ts</c> 的读回失败、冲突与发布失败判据。</summary>
public sealed class AttachmentImageReadTests
{
    [Fact]
    public async Task ReadImage_FailsClosedOnMissingCorruptAndInvalidReferences()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var root = Path.Join(temp, "attachments", "v1");
            var png = TestSupport.Png();
            var limits = TestSupport.Limits();
            var policy = TestSupport.Policy();
            var reference = await AttachmentImageStore.SaveImageFileAsync(
                root, new SaveImageAttachment(png, ImageMediaType.Png), limits, policy);
            var sha = TestSupport.Sha256Hex(png);
            var objectPath = Path.Join(root, "objects", sha[..2], sha);

            TestSupport.ClearReadOnly(objectPath);
            await File.WriteAllBytesAsync(objectPath, [1, 2, 3]);
            var corrupt = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.ReadImageFileAsync(root, reference));
            TestSupport.AssertAttachmentError(
                corrupt, AttachmentErrorCodes.AttachmentCorrupt, "Stored attachment failed integrity verification.");

            var invalidRef = reference with { AttachmentId = new AttachmentId("bad") };
            var invalid = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.ReadImageFileAsync(root, invalidRef));
            TestSupport.AssertAttachmentError(
                invalid, AttachmentErrorCodes.InvalidAttachmentRef, "Attachment reference is invalid.");

            var missingRoot = Path.Join(temp, "missing");
            Directory.CreateDirectory(missingRoot);
            var missing = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.ReadImageFileAsync(missingRoot, reference));
            TestSupport.AssertAttachmentError(
                missing, AttachmentErrorCodes.AttachmentNotFound, "Attachment object is missing.");

            var unreadableRoot = Path.Join(temp, "unreadable");
            Directory.CreateDirectory(Path.Join(unreadableRoot, "objects", sha[..2], sha));
            var unreadable = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.ReadImageFileAsync(unreadableRoot, reference));
            TestSupport.AssertAttachmentError(
                unreadable, AttachmentErrorCodes.AttachmentReadFailed, "Unable to read image attachment.");

            await File.WriteAllBytesAsync(objectPath, png);
            var mismatch = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.ReadImageFileAsync(root, reference with { Width = reference.Width + 1 }));
            TestSupport.AssertAttachmentError(
                mismatch,
                AttachmentErrorCodes.AttachmentCorrupt,
                "Stored attachment metadata does not match its reference.");
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task SaveImage_RejectsConflictingObjectsAndMapsPublicationFailures()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var root = Path.Join(temp, "attachments", "v1");
            var png = TestSupport.Png();
            var sha = TestSupport.Sha256Hex(png);
            var limits = TestSupport.Limits();
            var policy = TestSupport.Policy();
            var target = Path.Join(root, "objects", sha[..2], sha);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllBytesAsync(target, [1, 2, 3]);

            var conflict = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.SaveImageFileAsync(
                    root, new SaveImageAttachment(png, ImageMediaType.Png), limits, policy));
            TestSupport.AssertAttachmentError(
                conflict,
                AttachmentErrorCodes.AttachmentCorrupt,
                "Stored attachment failed integrity verification.");

            await File.WriteAllBytesAsync(target, png);
            var reference = await AttachmentImageStore.SaveImageFileAsync(
                root, new SaveImageAttachment(png, ImageMediaType.Png), limits, policy);
            Assert.Equal($"sha256:{sha}", reference.AttachmentId.Value);

            var directoryRoot = Path.Join(temp, "directory-root");
            var directoryTarget = Path.Join(directoryRoot, "objects", sha[..2], sha);
            Directory.CreateDirectory(directoryTarget);
            var failed = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.SaveImageFileAsync(
                    directoryRoot, new SaveImageAttachment(png, ImageMediaType.Png), limits, policy));
            TestSupport.AssertAttachmentError(
                failed, AttachmentErrorCodes.AttachmentWriteFailed, "Unable to persist attachment.");
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task Publish_RejectsDigestMismatchAndLeavesNoStagingFiles()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var root = Path.Join(temp, "attachments", "v1");
            var target = Path.Join(root, "objects", "00", "mismatch");

            var error = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.PublishImmutableObjectAsync(
                    root, target, [1], new string('0', 64)));
            TestSupport.AssertAttachmentError(
                error,
                AttachmentErrorCodes.AttachmentCorrupt,
                "Attachment bytes do not match their publication digest.");
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Join(root, "tmp")));

            var policy = TestSupport.Policy();
            var prepared = await AttachmentImageStore.PrepareImageFileAsync(
                new SaveImageAttachment(TestSupport.Png(), ImageMediaType.Png), TestSupport.Limits(), policy);
            var mutated = new PreparedImageFile([.. prepared.Data, 0], prepared.Ref);
            var commitError = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.CommitPreparedImageFileAsync(root, mutated));
            TestSupport.AssertAttachmentError(
                commitError,
                AttachmentErrorCodes.AttachmentCorrupt,
                "Prepared attachment bytes do not match their reference.");
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ReadImage_PreservesCancellationAndStaysReadableWithStricterLimits()
    {
        var temp = TestSupport.NewTempRoot();
        try
        {
            var root = Path.Join(temp, "attachments", "v1");
            var png = TestSupport.Png();
            var reference = await AttachmentImageStore.SaveImageFileAsync(
                root,
                new SaveImageAttachment(png, ImageMediaType.Png),
                TestSupport.Limits(),
                TestSupport.Policy());

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => AttachmentImageStore.ReadImageFileAsync(root, reference, cancelled.Token));

            var stored = await AttachmentImageStore.ReadImageFileAsync(root, reference, CancellationToken.None);
            Assert.Equal(png, stored.Data);
            var direct = new LocalAttachmentStore(new AttachmentLocalConfig { DshHome = temp });
            var read = await direct.ReadImageAsync(reference);
            Assert.Equal(reference, read.Ref);
            Assert.Equal(png, read.Data);
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }
}
