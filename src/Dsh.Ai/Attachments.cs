namespace Dsh.Ai;

/// <summary>附件引用的形状（上游 <c>@deepseek-ai/dsh-attachment/src/types.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么把它们放在 <see cref="Dsh.Ai"/> 里而不是单开一个项目：</b>
/// 上游 <c>dsh-llm</c> 确实 <em>依赖</em> <c>dsh-attachment</c>——但依赖的只有两个
/// 接口（<see cref="ImageAttachmentRef"/> / <see cref="FileAttachmentRef"/>），原因是
/// <c>ImageBlock</c> 与 <c>FileBlock</c> 必须能引用它们。<b>内容块是模型词汇</b>，
/// 而模型词汇归本层；存储、规范化、上传准入、字节读取全都不在这里。
/// </para>
/// <para>
/// B6 引入 <c>Dsh.Attachment</c> 时，这两个记录会搬过去，<see cref="Dsh.Ai"/> 改成引用那个项目。
/// 那时 <c>AttachmentStore</c>（<c>imageHostPath</c> 之类）才有第一个消费者。
/// 现在搬过去只是把一个零消费者的项目先造出来——账上已登记
/// （<c>C068</c>），不是忘了。
/// </para>
/// </remarks>
public enum ImageMediaType
{
    /// <summary><c>image/png</c>。</summary>
    Png,

    /// <summary><c>image/jpeg</c>。</summary>
    Jpeg,

    /// <summary><c>image/webp</c>。</summary>
    Webp,

    /// <summary><c>image/gif</c>。</summary>
    Gif,
}

/// <summary><see cref="ImageMediaType"/> 的 wire 拼写与文件扩展名。</summary>
/// <remarks>
/// 上游这两处映射分别出现在 <c>types.ts</c>（字符串联合的字面量）与
/// <c>content.ts::extension</c>（<c>assertNever</c> 穷尽）。本仓用枚举把"穷尽"
/// 从"人肉检查"升级成"编译器检查"：新增一个媒体类型而忘了给扩展名，
/// <c>switch</c> 的 <c>_</c> 分支会当场抛，而不是写出一个空扩展名。
/// </remarks>
public static class ImageMediaTypes
{
    /// <summary>转成 <c>Content-Type</c> 拼写。</summary>
    /// <param name="mediaType">媒体类型。</param>
    /// <returns>形如 <c>image/png</c> 的字符串。</returns>
    /// <remarks>
    /// 上游是把联合值直接插进文本（<c>${ref.mediaType}</c>），所以这个映射的产物
    /// **是模型能读到的文本的一部分**，改一个字就是行为变化。
    /// </remarks>
    public static string ToWire(this ImageMediaType mediaType) => mediaType switch
    {
        ImageMediaType.Png => "image/png",
        ImageMediaType.Jpeg => "image/jpeg",
        ImageMediaType.Webp => "image/webp",
        ImageMediaType.Gif => "image/gif",
        _ => throw new ArgumentOutOfRangeException(nameof(mediaType), mediaType, "unknown image media type"),
    };

    /// <summary>对应的文件扩展名（含点）。</summary>
    /// <param name="mediaType">媒体类型。</param>
    /// <returns><c>.png</c> / <c>.jpg</c> / <c>.webp</c> / <c>.gif</c>。</returns>
    public static string Extension(this ImageMediaType mediaType) => mediaType switch
    {
        ImageMediaType.Png => ".png",
        ImageMediaType.Jpeg => ".jpg",
        ImageMediaType.Webp => ".webp",
        ImageMediaType.Gif => ".gif",
        _ => throw new ArgumentOutOfRangeException(nameof(mediaType), mediaType, "unknown image media type"),
    };
}

/// <summary>一张不可变规范化位图的持久引用。</summary>
/// <param name="AttachmentId">存储标识；永远不是文件系统路径或带凭据的 URL。</param>
/// <param name="MediaType">从存储字节验证出来的媒体类型。</param>
/// <param name="Bytes">精确的已编码字节数。</param>
/// <param name="Width">已编码的内在宽度（像素）。</param>
/// <param name="Height">已编码的编码内在高度（像素）。</param>
/// <param name="Name">去掉本地路径信息的展示名。</param>
/// <param name="OriginalDimensions">规范化**缩小过**时，EXIF 纠正后、缩放前的输入尺寸。</param>
public sealed record ImageAttachmentRef(
    AttachmentId AttachmentId,
    ImageMediaType MediaType,
    long Bytes,
    int Width,
    int Height,
    string? Name = null,
    ImageDimensions? OriginalDimensions = null);

/// <summary>一对像素尺寸。</summary>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
public readonly record struct ImageDimensions(int Width, int Height);

/// <summary>一份逐字节保存的文件（不做任何规范化）的持久引用。</summary>
/// <param name="AttachmentId">内容寻址的存储标识，即这些字节的 sha256。</param>
/// <param name="Name">净化过的展示文件名，也是存储对象的叶子名。</param>
/// <param name="Bytes">精确字节数。</param>
public sealed record FileAttachmentRef(AttachmentId AttachmentId, string Name, long Bytes);

/// <summary>某个工具执行世界里可读的一张规范化附件。</summary>
/// <param name="ReadonlyPath">不可变规范化字节的绝对路径；调用方必须当只读用。</param>
public sealed record ImageAttachmentAccess(string ReadonlyPath);
