namespace Dsh.Sdk;

using System.Buffers.Binary;
using System.Security.Cryptography;
using Dsh.Ai;

/// <summary>
/// 把 SDK 内联图片真落到目录里的 <see cref="ISdkImageStore"/>（当前只支持 PNG）。
/// </summary>
/// <remarks>
/// <b>只收 PNG，其他 mediaType 显式拒绝。</b> 上游会规范化 png/jpeg/webp/gif 并读出真实尺寸；
/// 本仓没有图像解码器，拿不到 jpeg/webp/gif 的真实 width/height 就不返回一个编出来的引用——
/// 那会让模型看到一张尺寸造假的图。形状差见 N016。
/// <para>
/// <b>内容寻址，不覆盖已发布对象。</b> 摘要作文件名，先写临时文件 + Flush(true)，
/// 再 Move 到最终名；撞名时读回逐字节比较，同字节视为去重，不同字节 fail-loud。
/// </para>
/// </remarks>
public sealed class SdkDirectoryImageStore : ISdkImageStore
{
    /// <summary>Context 服务名；`SdkServer.CreateHandlers` 没有显式 store 时读这一格。</summary>
    public const string ServiceName = "sdk/imageStore";

    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly string _root;

    /// <summary>绑定一个目录并立即建好它；生产服务不能在第一次图片到达时才建目录。</summary>
    public SdkDirectoryImageStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(
        IReadOnlyList<SdkImageSaveInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        Directory.CreateDirectory(_root);
        var result = new List<ImageAttachmentRef>(inputs.Count);
        foreach (var input in inputs)
        {
            if (!string.Equals(input.MediaType, "image/png", StringComparison.Ordinal))
            {
                throw new NotSupportedException(
                    $"SDK image store does not decode \"{input.MediaType}\"; only image/png is supported");
            }

            var (width, height) = ReadPngDimensions(input.Data);
            var digest = Convert.ToHexStringLower(SHA256.HashData(input.Data));
            var final = Path.Combine(_root, digest + ".png");
            await PublishAsync(final, input.Data).ConfigureAwait(false);

            result.Add(new ImageAttachmentRef(
                new AttachmentId("sha256:" + digest),
                ImageMediaType.Png,
                input.Data.LongLength,
                width,
                height,
                input.Name));
        }

        return result;
    }

    private static (int Width, int Height) ReadPngDimensions(byte[] data)
    {
        if (data.Length < 24
            || !data.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature)
            || !BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4)).Equals(13)
            || !data.AsSpan(12, 4).SequenceEqual("IHDR"u8))
        {
            throw new ArgumentException("SDK image store requires a PNG with an IHDR chunk");
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4));
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
        {
            throw new ArgumentException("SDK image store rejected PNG dimensions");
        }

        return ((int)width, (int)height);
    }

    private static async Task PublishAsync(string target, byte[] bytes)
    {
        if (File.Exists(target))
        {
            var existing = await File.ReadAllBytesAsync(target).ConfigureAwait(false);
            if (!existing.AsSpan().SequenceEqual(bytes))
            {
                throw new InvalidOperationException(
                    "SDK image store found a different object at the content-addressed path: " + target);
            }

            return;
        }

        var staged = Path.Combine(
            Path.GetDirectoryName(target)!,
            "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(
                staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(bytes).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(true);
            }

            try
            {
                File.Move(staged, target);
            }
            catch (IOException) when (File.Exists(target))
            {
                var existing = await File.ReadAllBytesAsync(target).ConfigureAwait(false);
            if (!existing.AsSpan().SequenceEqual(bytes))
                {
                    throw new InvalidOperationException(
                        "SDK image store found a different object at the content-addressed path: " + target);
                }
            }
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }
}
