namespace Dsh.Sdk.Tests;

using System.Buffers.Binary;
using System.Security.Cryptography;
using Dsh.Ai;

/// <summary>
/// SDK 服务端图片存储：真落字节、内容寻址、去重与 fail-loud 边界。
/// </summary>
public sealed class SdkDirectoryImageStoreTests
{
    [Fact]
    public async Task T2537APngIsStoredAtItsSha256Address()
    {
        using var dir = new TempDir();
        var png = Png(2, 3, 11);
        var store = new SdkDirectoryImageStore(dir.Path);

        var refs = await store.SaveImagesAsync(
            [new SdkImageSaveInput(png, "image/png", "a.png", NamePresent: true)]);

        var reference = Assert.Single(refs);
        var digest = Convert.ToHexStringLower(SHA256.HashData(png));
        Assert.Equal("sha256:" + digest, reference.AttachmentId.Value);
        Assert.Equal(ImageMediaType.Png, reference.MediaType);
        Assert.Equal(2, reference.Width);
        Assert.Equal(3, reference.Height);
        Assert.Equal(png.LongLength, reference.Bytes);
        Assert.Equal("a.png", reference.Name);
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(dir.Path, digest + ".png")));
    }

    [Fact]
    public async Task T2538TheSameBytesPublishOnlyOneObject()
    {
        using var dir = new TempDir();
        var png = Png(1, 1, 7);
        var store = new SdkDirectoryImageStore(dir.Path);
        var input = new SdkImageSaveInput(png, "image/png", null, NamePresent: false);

        var first = Assert.Single(await store.SaveImagesAsync([input]));
        var second = Assert.Single(await store.SaveImagesAsync([input]));

        Assert.Equal(first.AttachmentId, second.AttachmentId);
        Assert.Single(Directory.EnumerateFiles(dir.Path));
    }

    [Fact]
    public async Task T2539ADifferentObjectAtTheSameAddressFailsLoud()
    {
        using var dir = new TempDir();
        var png = Png(1, 1, 9);
        var digest = Convert.ToHexStringLower(SHA256.HashData(png));
        Directory.CreateDirectory(dir.Path);
        await File.WriteAllBytesAsync(Path.Combine(dir.Path, digest + ".png"), [1, 2, 3]);
        var store = new SdkDirectoryImageStore(dir.Path);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveImagesAsync(
            [new SdkImageSaveInput(png, "image/png", null, NamePresent: false)]));
    }

    [Fact]
    public async Task T2540AnUnsupportedMediaTypeIsRejectedByName()
    {
        using var dir = new TempDir();
        var store = new SdkDirectoryImageStore(dir.Path);

        var failure = await Assert.ThrowsAsync<NotSupportedException>(() => store.SaveImagesAsync(
            [new SdkImageSaveInput([1, 2, 3], "image/jpeg", null, NamePresent: false)]));
        Assert.Contains("image/jpeg", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T2541AMalformedPngIsRejected()
    {
        using var dir = new TempDir();
        var store = new SdkDirectoryImageStore(dir.Path);

        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveImagesAsync(
            [new SdkImageSaveInput([1, 2, 3, 4], "image/png", null, NamePresent: false)]));
        Assert.Empty(Directory.EnumerateFiles(dir.Path));
    }

    [Theory]
    [InlineData(8193, 1, 0, 1, "IMAGE_DIMENSION_TOO_LARGE")]
    [InlineData(8000, 8001, 0, 1, "IMAGE_TOO_MANY_PIXELS")]
    [InlineData(1, 1, 20971521, 1, "IMAGE_TOO_LARGE")]
    [InlineData(1, 1, 20971520, 11, "IMAGES_TOO_LARGE")]
    public async Task RejectsOversizedInputBeforePublication(int width, int height, int bytes, int count, string reason)
    {
        using var dir = new TempDir();
        var data = Png(width, height, 1);
        if (bytes > 0) Array.Resize(ref data, bytes);
        var batch = Enumerable.Repeat(new SdkImageSaveInput(data, "image/png", null, false), count)
            .Prepend(new(Png(1, 1, 1), "image/png", null, false)).ToArray();
        var error = await Assert.ThrowsAsync<SdkAttachmentException>(() => new SdkDirectoryImageStore(dir.Path).SaveImagesAsync(batch));
        Assert.Equal(reason, error.Code);
        Assert.Empty(Directory.EnumerateFiles(dir.Path));
    }

    private static byte[] Png(int width, int height, byte payload)
    {
        var bytes = new byte[24 + 4];
        byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10];
        signature.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(bytes.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20, 4), (uint)height);
        bytes[24] = payload;
        return bytes;
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir() => Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "dsh-sdk-image-" + Guid.NewGuid().ToString("N"));

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
