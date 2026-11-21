namespace Dsh.Tools.Tests;

/// <summary>
/// DeepSeek 视觉 token 计价判据（上游 <c>llm/llm-deepseek/tests/image-tokens.spec.ts</c> 9 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 第一组数值逐字抄自 provider 文档公布的参考值</b>（api-docs.deepseek.com，
/// Token &amp; Token Usage，v41 配置）。这不是作者自证的形状，而是对外口径——
/// 任何"看起来等价"的改写都必须先过这 13 组。
/// </remarks>
public sealed class DeepSeekImageTokensTests
{
    [Theory]
    // Reference values from the provider's published image token calculator (v41).
    [InlineData(100, 100, 184)]
    [InlineData(544, 544, 184)]
    [InlineData(640, 480, 206)]
    [InlineData(800, 800, 422)]
    [InlineData(1024, 768, 496)]
    [InlineData(1066, 600, 407)]
    [InlineData(1300, 1300, 994)]
    [InlineData(1920, 1080, 968)]
    [InlineData(2000, 2000, 994)]
    [InlineData(5000, 5000, 994)]
    [InlineData(300, 50, 200)]
    [InlineData(8192, 100, 593)]
    [InlineData(16, 8192, 590)]
    public void PricesTheProvidersPublishedReferenceValues(int width, int height, int expected)
    {
        Assert.Equal(expected, DeepSeekImageTokens.Count(width, height));
    }

    [Theory]
    [InlineData(2000, 2000)]
    [InlineData(5000, 5000)]
    [InlineData(8192, 8192)]
    [InlineData(16, 8192)]
    [InlineData(9000, 1)]
    [InlineData(1, 9000)]
    public void CapsEveryImageAt1024TokensRegardlessOfSourceSize(int width, int height)
    {
        Assert.True(DeepSeekImageTokens.Count(width, height) <= 1024, $"{width}x{height}");
    }

    [Fact]
    public void PricesSmallImagesAtTheDocumentedScaleUpFloor()
    {
        // 总像素低于约 544×544 时 provider 先放大，所以极小的方图与 544×544 同价。
        Assert.Equal(DeepSeekImageTokens.Count(544, 544), DeepSeekImageTokens.Count(100, 100));
    }

    [Fact]
    public void SolvesAOneRowGridForAnExtremelyWideImage()
    {
        Assert.Equal(1024, DeepSeekImageTokens.Count(9000, 1));
    }

    [Fact]
    public void SolvesAOneColumnGridForAnExtremelyTallImage()
    {
        Assert.Equal(1024, DeepSeekImageTokens.Count(1, 9000));
    }

    [Fact]
    public void ConvergesThroughRepeatedProjectionPassesWhenTheFirstIsNotAFixpoint()
    {
        Assert.Equal(380, DeepSeekImageTokens.Count(12, 1123));
        Assert.Equal(254, DeepSeekImageTokens.Count(89, 2076));
    }

    [Fact]
    public void CanCrossATokenCellBoundaryWhenPreservingTheSourceAspectRatio()
    {
        var sent = DeepSeekImageTokens.RequestImageDimensions(1224, 1429);
        Assert.Equal(1187, sent.Width);
        Assert.Equal(1386, sent.Height);
        Assert.Equal(959, DeepSeekImageTokens.Count(1224, 1429));
        Assert.Equal(992, DeepSeekImageTokens.Count(sent.Width, sent.Height));
    }

    [Theory]
    [InlineData(800, 800, 800, 800)]
    [InlineData(1302, 1302, 1302, 1302)]
    [InlineData(8192, 78, 8192, 78)]
    [InlineData(1, 9000, 1, 9000)]
    public void SendsUnchangedBecauseItsPaddedGridFitsTheCap(int width, int height, int expectedWidth, int expectedHeight)
    {
        var sent = DeepSeekImageTokens.RequestImageDimensions(width, height);
        Assert.Equal(expectedWidth, sent.Width);
        Assert.Equal(expectedHeight, sent.Height);
    }

    [Theory]
    [InlineData(1303, 1303, 1302, 1302)]
    [InlineData(2048, 2048, 1302, 1302)]
    [InlineData(2048, 1024, 1848, 924)]
    [InlineData(3840, 2160, 1708, 961)]
    [InlineData(1080, 2400, 838, 1862)]
    public void DownscalesAtTheSolvedLongEdge(int width, int height, int expectedWidth, int expectedHeight)
    {
        var sent = DeepSeekImageTokens.RequestImageDimensions(width, height);
        Assert.Equal(expectedWidth, sent.Width);
        Assert.Equal(expectedHeight, sent.Height);
        // 发出去的尺寸与源图的 token 价一致（判据的上游断言）。
        Assert.Equal(DeepSeekImageTokens.Count(width, height), DeepSeekImageTokens.Count(sent.Width, sent.Height));
    }
}
