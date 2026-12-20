namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary>
/// §1093：<see cref="AttachmentStore"/> 抽象的默认实现与占位实现的契约。
/// </summary>
public sealed class AttachmentStoreBaseTests
{
    private sealed class FakeStore(ImageAttachmentLimits limits) : AttachmentStore
    {
        public List<string> Calls { get; } = [];

        public override ImageAttachmentLimits ImageLimits { get; } = limits;

        public override Task ValidateImageAsync(SaveImageAttachment input)
        {
            Calls.Add($"validate:{input.Name}");
            if (input.Name == "reject")
            {
                throw new AttachmentException("rejected by fake store", AttachmentErrorCodes.InvalidImage);
            }

            return Task.CompletedTask;
        }

        public override Task<ImageAttachmentRef> SaveImageAsync(SaveImageAttachment input)
        {
            Calls.Add($"save:{input.Name}");
            return Task.FromResult(new ImageAttachmentRef(
                new AttachmentId("sha256:" + new string('c', 64)),
                input.MediaType,
                input.Data.LongLength,
                1,
                1,
                input.Name));
        }

        public override Task<StoredImageAttachment> ReadImageAsync(
            ImageAttachmentRef reference,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("read");
            return Task.FromResult(new StoredImageAttachment(reference, [1]));
        }
    }

    private static ImageAttachmentLimits Limits(
        int images = 4,
        long totalBytes = 1024,
        params ImageMediaType[] mediaTypes) =>
        new(
            512,
            images,
            totalBytes,
            1000,
            100,
            mediaTypes.Length == 0 ? [ImageMediaType.Png, ImageMediaType.Jpeg] : mediaTypes);

    [Fact]
    public async Task DefaultSaveImagesValidatesTheWholeBatchBeforeSavingAndPreservesOrder()
    {
        var store = new FakeStore(Limits());
        var refs = await store.SaveImagesAsync(
        [
            new SaveImageAttachment([1, 2], ImageMediaType.Png, "first"),
            new SaveImageAttachment([3], ImageMediaType.Jpeg, "second"),
        ]);

        Assert.Equal(
            ["validate:first", "validate:second", "save:first", "save:second"],
            store.Calls);
        Assert.Equal(["first", "second"], refs.Select(reference => reference.Name));

        var failing = new FakeStore(Limits());
        var error = await Assert.ThrowsAsync<AttachmentException>(() => failing.SaveImagesAsync(
        [
            new SaveImageAttachment([1], ImageMediaType.Png, "first"),
            new SaveImageAttachment([2], ImageMediaType.Png, "reject"),
        ]));
        Assert.Equal(AttachmentErrorCodes.InvalidImage, error.Code);
        Assert.Equal(["validate:first", "validate:reject"], failing.Calls);
    }

    [Fact]
    public async Task DefaultSaveImagesEnforcesCountAggregateBytesAndMediaTypes()
    {
        var tooMany = new FakeStore(Limits(images: 1));
        var countError = await Assert.ThrowsAsync<AttachmentException>(() => tooMany.SaveImagesAsync(
        [
            new SaveImageAttachment([1], ImageMediaType.Png, "a"),
            new SaveImageAttachment([2], ImageMediaType.Png, "b"),
        ]));
        Assert.Equal(AttachmentErrorCodes.TooManyImages, countError.Code);
        Assert.Equal("Image batch exceeds the configured image-count limit.", countError.Message);
        Assert.Empty(tooMany.Calls);

        var tooLarge = new FakeStore(Limits(totalBytes: 3));
        var bytesError = await Assert.ThrowsAsync<AttachmentException>(() => tooLarge.SaveImagesAsync(
        [
            new SaveImageAttachment([1, 2], ImageMediaType.Png, "a"),
            new SaveImageAttachment([3, 4], ImageMediaType.Png, "b"),
        ]));
        Assert.Equal(AttachmentErrorCodes.ImagesTooLarge, bytesError.Code);
        Assert.Equal("Image batch exceeds the configured aggregate image-byte limit.", bytesError.Message);
        Assert.Empty(tooLarge.Calls);

        var badType = new FakeStore(Limits(mediaTypes: [ImageMediaType.Png]));
        var typeError = await Assert.ThrowsAsync<AttachmentException>(() => badType.SaveImagesAsync(
        [
            new SaveImageAttachment([1], ImageMediaType.Jpeg, "a"),
        ]));
        Assert.Equal(AttachmentErrorCodes.UnsupportedImageType, typeError.Code);
        Assert.Equal("Image type image/jpeg is not accepted by this deployment.", typeError.Message);
        Assert.Empty(badType.Calls);
    }

    [Fact]
    public async Task DefaultVirtualSurfacesRejectFilesAndRequestImagesWithStableCodes()
    {
        var store = new FakeStore(Limits());
        var imageRef = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('d', 64)), ImageMediaType.Png, 1, 1, 1);
        var fileRef = new FileAttachmentRef(new AttachmentId("sha256:" + new string('e', 64)), "file.bin", 1);
        var target = new ImageRequestTarget(1, 1, 1024);

        Assert.Null(store.ImageHostPath(imageRef));
        var saveFile = await Assert.ThrowsAsync<AttachmentException>(
            () => store.SaveFileAsync(new SaveFileAttachment([1], "file.bin")));
        Assert.Equal(AttachmentErrorCodes.AttachmentFilesUnsupported, saveFile.Code);
        Assert.Equal("The mounted attachment provider cannot store verbatim files.", saveFile.Message);

        var saveStream = await Assert.ThrowsAsync<AttachmentException>(
            () => store.SaveFileStreamAsync(new SaveFileStreamAttachment(Empty(), Name: "file.bin")));
        Assert.Equal(AttachmentErrorCodes.AttachmentFilesUnsupported, saveStream.Code);
        Assert.Equal("The mounted attachment provider cannot stream verbatim files.", saveStream.Message);

        var readStream = await Assert.ThrowsAsync<AttachmentException>(async () =>
        {
            await foreach (var _ in store.ReadFileStream(fileRef))
            {
            }
        });
        Assert.Equal(AttachmentErrorCodes.AttachmentFilesUnsupported, readStream.Code);
        Assert.Equal("The mounted attachment provider cannot read verbatim files.", readStream.Message);

        var request = await Assert.ThrowsAsync<AttachmentException>(
            () => store.ReadImageRequestAsync(imageRef, target));
        Assert.Equal(AttachmentErrorCodes.AttachmentProjectionUnsupported, request.Code);
        Assert.Equal("The mounted attachment provider cannot derive model-request images.", request.Message);

        Assert.True(store.IsAttachmentError(new AttachmentException("x", AttachmentErrorCodes.AttachmentCorrupt)));
        Assert.False(store.IsAttachmentError(new InvalidOperationException("x")));
        Assert.True(store.IsImageAdmissionError(new AttachmentException("x", AttachmentErrorCodes.InvalidImage)));
        Assert.False(store.IsImageAdmissionError(new AttachmentException("x", AttachmentErrorCodes.AttachmentCorrupt)));
    }

    [Fact]
    public async Task HostPathPlaceholderKeepsPathRegistrationAndFailsLoudForBackendOperations()
    {
        var store = new HostPathAttachmentStore();
        var fileRef = new FileAttachmentRef(new AttachmentId("sha256:" + new string('f', 64)), "file.bin", 1);
        Assert.False(store.IsMounted);
        Assert.Null(store.FileHostPath(fileRef));
        store.Register(fileRef, "/host/file.bin");
        Assert.Equal("/host/file.bin", store.FileHostPath(fileRef));

        const string Message =
            "the attachments service is a host-path placeholder; mount a real attachment store backend";
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => store.ImageLimits).Message);
        Assert.Equal(Message, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.ValidateImageAsync(new SaveImageAttachment([1], ImageMediaType.Png)))).Message);
        Assert.Equal(Message, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SaveImageAsync(new SaveImageAttachment([1], ImageMediaType.Png)))).Message);
        Assert.Equal(Message, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.ReadImageAsync(new ImageAttachmentRef(
                new AttachmentId("sha256:" + new string('a', 64)), ImageMediaType.Png, 1, 1, 1)))).Message);
    }

    private static async IAsyncEnumerable<byte[]> Empty()
    {
        await Task.Yield();
        yield break;
    }
}
