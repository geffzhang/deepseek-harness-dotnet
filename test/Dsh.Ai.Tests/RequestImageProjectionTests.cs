namespace Dsh.Ai.Tests;

/// <summary>
/// 图片请求投影的纯几何（上游
/// <c>packages/attachment/attachment/src/request-projection.ts</c>；
/// 判据 <c>packages/attachment/attachment/tests/request-projection.spec.ts</c> 5 条 <c>it</c>，
/// 其中 4 档是 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §445 尾主推荐先量 <c>token-meter</c> 剩下的 7 个文件，
/// <c>route-pricing.ts</c> 是最接近的一格，但它依赖 <c>surface-fold</c> 的
/// <c>MeterSurfaceNode</c>，而 9 条判据全经 <c>meter.measure()</c>（要整个服务）
/// ⇒ <b>没有直接判据</b>，落了是孤岛。换族到 <c>dsh-attachment</c>：
/// <c>request-projection.ts</c> 62 行 2 个纯函数，输入只有三个正整数、
/// 输出两个整数 ⇒ **零新增依赖**，且有 5 条直接判据（逐档精确尺寸 ＋ 像素上限断言）
/// ⇒ 落它。消费者（<c>attachment-local</c> 归一化的像素预算、<c>llm-deepseek</c> 的
/// 请求定价与视觉 token）本仓都未移植，如实留后。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>RequestImageDimensions</c>／<c>LongEdgeDimensions</c>／
/// <c>ProjectedDimensions</c>／<c>MaxPixels</c> 零引用；
/// <c>ContentProjections.ProjectImagesForTextModel</c> 是「图片块换占位文本」的请求投影，
/// 不改尺寸，不是同一观察点。
/// </para>
/// <para>
/// <b>⚠️ <c>Math.round</c> ≠ <c>Math.Round</c>：</b> JS 的 <c>.5</c> 一律向上，
/// .NET 默认是银行家舍入 ⇒ <see cref="RequestImageProjection"/> 显式实现
/// 「加 0.5 后向下取整」。本文件的期望值全部逐字抄上游，不去推算。
/// </para>
/// </remarks>
public sealed class RequestImageProjectionTests
{
    /// <summary>
    /// 一比一 <c>request-projection.spec.ts:6</c> 的 <c>it.each</c> 四档：
    /// 在 640,000 像素预算下的精确投影。
    /// </summary>
    [Fact]
    public void ProjectsSourcesUnderThePixelBudget()
    {
        (int Width, int Height, int ExpectedWidth, int ExpectedHeight)[] cases =
        [
            (4096, 4096, 800, 800),
            (4096, 2048, 1130, 565),
            (3840, 2160, 1066, 600),
            (320, 240, 320, 240),
        ];

        foreach (var (width, height, expectedWidth, expectedHeight) in cases)
        {
            var projected = RequestImageProjection.RequestImageDimensions(width, height, 640_000);

            // 尺寸逐位对齐上游字面量。
            Assert.Equal(expectedWidth, projected.Width);
            Assert.Equal(expectedHeight, projected.Height);

            // 并且真的落在预算里（上游同一档还断言了这一条）。
            Assert.True(
                (long)projected.Width * projected.Height <= 640_000,
                $"{width}x{height} projected to {projected.Width}x{projected.Height} exceeds 640000");
        }
    }

    /// <summary>
    /// 一比一 <c>request-projection.spec.ts:23</c>：竖图在同一预算下的投影。
    /// </summary>
    [Fact]
    public void ProjectsAPortraitWithinTheSameBudget()
    {
        var projected = RequestImageProjection.RequestImageDimensions(2160, 3840, 640_000);

        Assert.Equal(600, projected.Width);
        Assert.Equal(1066, projected.Height);
        Assert.True((long)projected.Width * projected.Height <= 640_000);
    }

    /// <summary>
    /// 一比一 <c>request-projection.spec.ts:31</c>：整数比例舍入把乘积顶出上限时向内回退。
    /// </summary>
    [Fact]
    public void RoundsAPortraitInwardWhenIntegerRoundingCrossesTheCap()
    {
        var projected = RequestImageProjection.RequestImageDimensions(2, 4, 5);

        Assert.Equal(1, projected.Width);
        Assert.Equal(2, projected.Height);
        Assert.True((long)projected.Width * projected.Height <= 5);
    }

    /// <summary>
    /// 一比一 <c>request-projection.spec.ts:37</c>：长边精确、短边四舍五入。
    /// </summary>
    [Fact]
    public void KeepsTheLongEdgeExactAndRoundsTheShortEdge()
    {
        (int Width, int Height, int LongEdge, int ExpectedWidth, int ExpectedHeight)[] cases =
        [
            (8000, 40, 4096, 4096, 20),
            (10000, 100, 4096, 4096, 41),
            (1080, 2400, 1862, 838, 1862),
            (1, 9000, 4096, 1, 4096),
        ];

        foreach (var (width, height, longEdge, expectedWidth, expectedHeight) in cases)
        {
            var projected = RequestImageProjection.LongEdgeDimensions(width, height, longEdge);

            Assert.Equal(expectedWidth, projected.Width);
            Assert.Equal(expectedHeight, projected.Height);
        }
    }

    /// <summary>
    /// 一比一 <c>request-projection.spec.ts:45</c>：源图长边不大于目标时**不放大**。
    /// </summary>
    [Fact]
    public void NeverEnlargesASourceAtOrBelowTheLongEdge()
    {
        // 恰好等于长边：原样返回（这条也挡住「>= 写成 >」）。
        var equal = RequestImageProjection.LongEdgeDimensions(320, 240, 320);
        Assert.Equal(320, equal.Width);
        Assert.Equal(240, equal.Height);

        // 目标远大于源：同样原样返回。
        var larger = RequestImageProjection.LongEdgeDimensions(320, 240, 4096);
        Assert.Equal(320, larger.Width);
        Assert.Equal(240, larger.Height);
    }
}
