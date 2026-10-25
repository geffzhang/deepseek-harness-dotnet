namespace Dsh.Ai;

/// <summary>适配器发给模型的图片尺寸与字节目标。</summary>
/// <param name="Width">目标宽度（像素）；目标大于源时按源宽度。</param>
/// <param name="Height">目标高度（像素）；目标大于源时按源高度。</param>
/// <param name="MaxBytes">
/// base64 展开或 Files API 上传**之前**的编码字节目标；没有任何一档质量装得下时保留质量阶梯的最小输出。
/// </param>
/// <remarks>
/// 上游定义在 <c>@deepseek-ai/dsh-attachment</c>。默认实现是"原样保留归一化后的图片"
/// （<see cref="LlmAdapter.ImageRequestTarget"/> 的缺省实现），只有会缩放的适配器才覆盖它。
/// </remarks>
public sealed record ImageRequestTarget(int Width, int Height, long MaxBytes);

/// <summary>一次图片出现位置在一次请求投影下的价格。</summary>
/// <param name="VisualTokens">保留下来的请求图片占用的 provider 视觉 token；只有文本代表这次出现时为 0。</param>
/// <param name="Text">为这次出现发给模型的文本，交给调用方自己的文本估算器计价。</param>
/// <remarks>
/// <b>为什么要拆成两半：</b>provider 只知道自己怎么给视觉 token 计价，不知道文本怎么分词。
/// 合成一个总数会让文本估算口径被某个 provider 的计价方式固定下来。
/// </remarks>
public sealed record LlmImageRequestPrice(long VisualTokens, string Text);

/// <summary>一条精确模型路由的 provider 侧请求图片计价。</summary>
/// <remarks>
/// <b>实现必须同步、不做 I/O</b>：token 计量器在每次测量时同步解析它。
/// </remarks>
public interface ILlmImageRequestPricing
{
    /// <summary>给一次请求投影里的每个图片出现位置定价。</summary>
    /// <param name="images">按请求顺序排列的图片块，每次出现一项；已卸载的块按其占位文本计价。</param>
    /// <returns>每次出现一个价格，下标与 <paramref name="images"/> 对齐。</returns>
    IReadOnlyList<LlmImageRequestPrice> PriceImages(IReadOnlyList<ImageBlock> images);
}
