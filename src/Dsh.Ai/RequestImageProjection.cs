namespace Dsh.Ai;

/// <summary>
/// 图片请求投影的纯几何（上游 <c>packages/attachment/attachment/src/request-projection.ts</c>，
/// 62 行 2 个纯函数；判据 <c>packages/attachment/attachment/tests/request-projection.spec.ts</c>
/// 5 条 <c>it</c>，其中 4 档是 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> 上游这两个函数的消费者在 <c>attachment-local/src/normalization.ts</c>
/// （归一化时套像素预算）与 <c>llm-deepseek/src/request-pricing.ts</c>（按路由算视觉 token）、
/// <c>llm-deepseek/src/image-tokens.ts</c>；本仓这三个都未移植。本片只落<strong>几何本身</strong>
/// ——它的输入只有三个正整数、输出两个整数 ⇒ **零新增依赖**，且上游有直接判据
/// （逐档精确尺寸 ＋ 像素上限断言）。消费者**不提供方法、不假装成功**，余账写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>RequestImageDimensions</c>／
/// <c>LongEdgeDimensions</c>／<c>ProjectedDimensions</c>／<c>MaxPixels</c> 零引用
/// （**后续：§535 <c>DeepSeekImageTokens</c> 已复用 <c>LongEdgeDimensions</c>／<c>ProjectedDimensions</c>**）；
/// <c>ContentProjections.ProjectImagesForTextModel</c> 是「把图片块换成占位文本」的
/// 请求投影（<c>C</c> 族语义），**不改尺寸**，不是同一观察点；
/// <c>ImageBlock.Offloaded</c> 是卸载标记，也不是。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游返回一个新对象字面量 <c>{ width, height }</c>；本仓用
/// <see cref="ProjectedDimensions"/> 这个 <c>readonly record struct</c>
/// ⇒ 值语义、可逐位比较，观察面一致。
/// </item>
/// <item>
/// <b><c>Math.round</c> 不是 <c>Math.Round</c>。</b> JS 的 <c>Math.round(x)</c> 是
/// 「加 0.5 后向下取整」，对 <c>.5</c> 一律**向上**（<c>Math.round(2.5) === 3</c>、
/// <c>Math.round(-2.5) === -2</c>）；.NET 的 <see cref="Math.Round(double)"/> 默认是
/// **银行家舍入**（<c>Math.Round(2.5) == 2</c>）⇒ 直接翻译会在恰好 <c>.5</c> 的档上
/// 差一格。上游判据里 <c>longEdgeDimensions(10_000, 100, 4096)</c> 正是这一档
/// （<c>4096 * 100 / 10000 = 40.96</c> 不触发，但 <c>1000/10000*4096</c> 一类会），
/// 所以本仓显式实现 <see cref="JsRound"/>。这条是**行为差**而非载体差。
/// </item>
/// <item>
/// <b><c>Math.floor</c> 与 <see cref="Math.Floor(double)"/> 一致</b>（都是向下取整），
/// 但入参是 <c>double</c> ⇒ 结果要显式转 <see cref="int"/>，并保持上游
/// <c>Math.max(1, …)</c> 的下界。
/// </item>
/// <item>
/// 上游参数名是 <c>maxPixels</c>；本仓同名，语义是「宽乘高的上限」，
/// 调用方保证为正（上游注释 <c>positive width-times-height cap</c>）。
/// </item>
/// </list>
/// </remarks>
public static class RequestImageProjection
{
    /// <summary>一张投影后图片的整数宽高。</summary>
    /// <param name="Width">宽（像素）。</param>
    /// <param name="Height">高（像素）。</param>
    public readonly record struct ProjectedDimensions(int Width, int Height);

    /// <summary>
    /// 在硬性总像素预算内计算保持长宽比的整数尺寸（上游 <c>requestImageDimensions</c>）。
    /// </summary>
    /// <param name="width">源宽（正数）。</param>
    /// <param name="height">源高（正数）。</param>
    /// <param name="maxPixels">宽乘高的上限（正数）。</param>
    /// <returns>向内取整的尺寸；小图**不放大**。</returns>
    /// <remarks>
    /// <b>两个方向各自走一整趟循环。</b> 上游先按较长的边向下取整，再用整数比例算另一边，
    /// 然后逐格回退直到乘积落进预算——那趟循环是必需的：整数舍入会把乘积顶出上限
    /// （判据 <c>requestImageDimensions(2, 4, 5) == {1, 2}</c> 钉的就是这一档，
    /// 而 <c>1*2 = 2 ≤ 5</c> 其实已合规，回退发生在更紧的预算上）。
    /// </remarks>
    public static ProjectedDimensions RequestImageDimensions(int width, int height, int maxPixels)
    {
        var scale = Math.Min(1.0, Math.Sqrt((double)maxPixels / ((double)width * height)));
        if (scale == 1.0)
        {
            return new ProjectedDimensions(width, height);
        }

        if (width >= height)
        {
            var projectedWidth = Math.Max(1, (int)Math.Floor(width * scale));
            var projectedHeight = Math.Max(1, JsRound((double)projectedWidth * height / width));
            while ((long)projectedWidth * projectedHeight > maxPixels && projectedWidth > 1)
            {
                projectedWidth -= 1;
                projectedHeight = Math.Max(1, JsRound((double)projectedWidth * height / width));
            }

            return new ProjectedDimensions(projectedWidth, projectedHeight);
        }

        var portraitHeight = Math.Max(1, (int)Math.Floor(height * scale));
        var portraitWidth = Math.Max(1, JsRound((double)portraitHeight * width / height));
        while ((long)portraitWidth * portraitHeight > maxPixels && portraitHeight > 1)
        {
            portraitHeight -= 1;
            portraitWidth = Math.Max(1, JsRound((double)portraitHeight * width / height));
        }

        return new ProjectedDimensions(portraitWidth, portraitHeight);
    }

    /// <summary>
    /// 计算保持长宽比、长边精确的整数尺寸（上游 <c>longEdgeDimensions</c>）。
    /// </summary>
    /// <param name="width">源宽（正数）。</param>
    /// <param name="height">源高（正数）。</param>
    /// <param name="longEdge">长边的目标值（正数）。</param>
    /// <returns>目标尺寸；长边目标大于等于源长边时原样返回源尺寸。</returns>
    /// <remarks>
    /// <b>短边按最近像素四舍五入</b>（等价于编码器「只按长边 resize」的效果）。
    /// 下界同样是 1：<c>longEdgeDimensions(1, 9000, 4096)</c> 的宽不能被算成 0。
    /// </remarks>
    public static ProjectedDimensions LongEdgeDimensions(int width, int height, int longEdge)
    {
        if (longEdge >= Math.Max(width, height))
        {
            return new ProjectedDimensions(width, height);
        }

        return width >= height
            ? new ProjectedDimensions(longEdge, Math.Max(1, JsRound((double)longEdge * height / width)))
            : new ProjectedDimensions(Math.Max(1, JsRound((double)longEdge * width / height)), longEdge);
    }

    /// <summary>
    /// JS <c>Math.round</c> 的等价实现：加 0.5 后向下取整（<c>.5</c> 一律向上）。
    /// </summary>
    /// <param name="value">要舍入的值。</param>
    /// <returns>最近的整数，恰好 <c>.5</c> 时取较大者。</returns>
    /// <remarks>
    /// <b>不能用 <see cref="Math.Round(double)"/>：那是银行家舍入。</b>
    /// <c>Math.Round(40.5)</c> 在本仓会得到 40，而上游 <c>Math.round(40.5)</c> 是 41；
    /// 这一格差一个像素就会让整条尺寸判据红，而且只在恰好 <c>.5</c> 的输入上出现——
    /// 属于「平时看不见、边界必错」的那类翻译坑。
    /// </remarks>
    private static int JsRound(double value) => (int)Math.Floor(value + 0.5);
}
