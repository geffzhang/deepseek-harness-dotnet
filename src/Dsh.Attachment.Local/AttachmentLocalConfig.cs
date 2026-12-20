namespace Dsh.Attachment.Local;

/// <summary>上游 <c>attachment-local/src/index.ts</c> 的默认常量。</summary>
public static class AttachmentLocalDefaults
{
    /// <summary>单张提交图片的默认最大编码字节数。</summary>
    public const long MaxImageBytes = 20L * 1024 * 1024;
    /// <summary>单条消息默认最多图片数。</summary>
    public const int MaxImagesPerMessage = 20;
    /// <summary>单条消息图片默认总字节上限。</summary>
    public const long MaxMessageImageBytes = 200L * 1024 * 1024;
    /// <summary>单张提交图片默认最大内在像素数。</summary>
    public const long MaxImagePixels = 64_000_000;
    /// <summary>单张提交图片默认单边上限。</summary>
    public const int MaxImageDimension = 8192;
    /// <summary>持久规范化图片默认总像素预算。</summary>
    public const long NormalizedImageMaxPixels = 2048L * 2048;
    /// <summary>持久规范化图片默认单边上限。</summary>
    public const int NormalizedImageMaxDimension = 8192;
    /// <summary>持久规范化图片默认编码字节目标。</summary>
    public const long NormalizedImageMaxBytes = 4L * 1024 * 1024;
    /// <summary>默认每实例并发的原生图像变换数。</summary>
    public const int ImageCompressionConcurrency = 2;
    /// <summary>可配置的最大并发数。</summary>
    public const int MaxImageCompressionConcurrency = 8;
}

/// <summary>本地附件后端配置（上游 <c>index.ts::Config</c>）。</summary>
public sealed record AttachmentLocalConfig
{
    /// <summary>显式 harness 根；省略时依次走 <c>DSH_HOME</c>、<c>~/.dsh</c>。</summary>
    public string? DshHome { get; init; }
    /// <summary>单张提交图片的最大编码字节数。</summary>
    public long? MaxImageBytes { get; init; }
    /// <summary>单条消息最多图片数。</summary>
    public int? MaxImagesPerMessage { get; init; }
    /// <summary>单条消息图片总字节上限。</summary>
    public long? MaxMessageImageBytes { get; init; }
    /// <summary>单张提交图片最大像素数。</summary>
    public long? MaxImagePixels { get; init; }
    /// <summary>单张提交图片单边像素上限。</summary>
    public int? MaxImageDimension { get; init; }
    /// <summary>持久规范化图片总像素预算。</summary>
    public long? NormalizedImageMaxPixels { get; init; }
    /// <summary>持久规范化图片单边上限。</summary>
    public int? NormalizedImageMaxDimension { get; init; }
    /// <summary>持久规范化图片编码字节目标。</summary>
    public long? NormalizedImageMaxBytes { get; init; }
    /// <summary>本实例并发的规范化/请求变换上限。</summary>
    /// <remarks>上游类型是 number 并显式拒绝 1.5 等小数；C# 用 <see cref="int"/> 让小数在类型上就不可能。</remarks>
    public int? ImageCompressionConcurrency { get; init; }
}
