using Dsh.Ai;

namespace Dsh.Tools;

/// <summary>
/// DeepSeek 视觉 token 计价：provider 公布的字面图像 token 计算器（api-docs.deepseek.com，
/// Token &amp; Token Usage）按其当前 <c>v41</c> 配置逐字移植（上游
/// <c>llm/llm-deepseek/src/image-tokens.ts</c>）。
/// </summary>
/// <remarks>
/// provider 把总像素低于 544×544 的图**先放大**，对齐到 14px patch 网格，每轴 3:1 降采样成
/// token 单元，并把一张图封顶 1024 tokens——做法是在预算内解出**保比例的最大网格**。
/// 这个计数是精确的：该配置没有对齐补齐（alignment pad），也没有宽高比夹取。实际用量仍是权威。
/// <para>
/// <b>⚠️ 为什么这是"逐字移植 provider 的参考实现"而不是自己推导。</b> 判据里 13 组数值直接抄自
/// provider 文档公布的参考值（100×100→184、1920×1080→968 等）。任何"看起来等价"的改写都要先
/// 过这 13 组，否则就是在猜。
/// </para>
/// <para>
/// <b>⚠️ 结果是迭代到不动点的，不是一遍算完。</b> 一次 scale-pad-project 之后，投影出的
/// <c>bestWidth/bestHeight</c> 再投影可能与第一次不同（跨越了 token 单元边界）；判据
/// <c>deepSeekImageTokens(12, 1123) === 380</c> 与 <c>(89, 2076) === 254</c> 钉的就是这一档。
/// </para>
/// <para>
/// <b>形状差：<c>ProjectedDimensions</c> 复用本仓既有类型。</b> 上游返回字面量 <c>{ width, height }</c>；
/// 本仓 <see cref="RequestImageProjection.LongEdgeDimensions"/> 返回
/// <see cref="ProjectedDimensions"/>（值语义 record struct），观察面一致。上游的
/// <c>Math.round</c>（.5 一律向上）与本仓的 <c>JsRound</c> 已在那一侧对齐，本片不重复。
/// </para>
/// </remarks>
public static class DeepSeekImageTokens
{
    /// <summary>视觉 patch 边长（像素）。</summary>
    private const int PatchSize = 14;

    /// <summary>每轴 patch 到 token 的降采样比。</summary>
    private const int DownsampleRatio = 3;

    /// <summary>provider 对单张请求图的 token 上限。</summary>
    private const int MaxImageTokens = 1024;

    /// <summary>总像素下限；更小的图先被放大再做网格投影。</summary>
    private const int MinPixels = 544 * 544;

    /// <summary>一个 token 单元在任一轴上覆盖的像素。</summary>
    private const int CellSize = PatchSize * DownsampleRatio;

    private static int IntDiv(int value, int divisor) => (int)Math.Floor((double)value / divisor);

    private static int CeilDiv(int value, int divisor) => (int)Math.Floor((double)(value + divisor - 1) / divisor);

    private readonly record struct GridResize(
        int GridHeight,
        int GridWidth,
        int BestHeight,
        int BestWidth,
        int NumTokens);

    /// <summary>一个网格的 token 数：每行都带一个分隔符，再加两个定界 token。</summary>
    private static int GridTokens(int gridHeight, int gridWidth) => gridHeight * (gridWidth + 1) + 2;

    /// <summary>一条补齐像素轴上的 token 单元数。</summary>
    private static int GridCells(int paddedLength) => CeilDiv(IntDiv(paddedLength, PatchSize), DownsampleRatio);

    /// <summary>在 <paramref name="budget"/> tokens 内解出保比例的最大网格。</summary>
    private static GridResize SolveResizeRatio(int height, int width, int budget)
    {
        var aspect = (double)height / width;
        var idealGridWidth = Math.Sqrt((double)(budget - 2) / aspect + 0.25) - 0.5;
        var idealGridHeight = idealGridWidth * aspect;
        int bestHeight;
        int bestWidth;
        if (idealGridWidth < 1)
        {
            const int solvedGridWidth = 1;
            var solvedGridHeight = IntDiv(budget - 2, solvedGridWidth + 1);
            bestWidth = solvedGridWidth * CellSize;
            bestHeight = solvedGridHeight * CellSize;
        }
        else if (idealGridHeight < 1)
        {
            const int solvedGridHeight = 1;
            var solvedGridWidth = IntDiv(budget - 2, solvedGridHeight) - 1;
            bestWidth = solvedGridWidth * CellSize;
            bestHeight = solvedGridHeight * CellSize;
        }
        else
        {
            var solvedGridWidth = (int)idealGridWidth;   // Math.trunc
            var solvedGridHeight = (int)idealGridHeight; // Math.trunc
            var scale = Math.Min(
                (double)(solvedGridWidth * CellSize) / width,
                (double)(solvedGridHeight * CellSize) / height);
            bestWidth = (int)(width * scale / PatchSize) * PatchSize;
            bestHeight = (int)(height * scale / PatchSize) * PatchSize;
        }

        var gridHeight = GridCells(bestHeight);
        var gridWidth = GridCells(bestWidth);
        return new GridResize(gridHeight, gridWidth, bestHeight, bestWidth, GridTokens(gridHeight, gridWidth));
    }

    /// <summary>把补齐像素尺寸投影到预算内最大的 token 网格。</summary>
    private static GridResize SafeResize(int height, int width, int paddedHeight, int paddedWidth)
    {
        var gridHeight = GridCells(paddedHeight);
        var gridWidth = GridCells(paddedWidth);
        var direct = new GridResize(gridHeight, gridWidth, paddedHeight, paddedWidth, GridTokens(gridHeight, gridWidth));
        if (direct.NumTokens <= MaxImageTokens) return direct;

        var solved = SolveResizeRatio(height, width, MaxImageTokens);
        if (solved.NumTokens > MaxImageTokens)
        {
            throw new InvalidOperationException(
                $"deepseek image tokens: no grid fits the token budget for {width}x{height}");
        }

        return solved;
    }

    /// <summary>一次 scale-pad-project；调用方迭代它到不动点。</summary>
    private static GridResize ResizeOnce(int width, int height)
    {
        var scaledWidth = width;
        var scaledHeight = height;
        var pixels = scaledWidth * scaledHeight;
        if (pixels < MinPixels && pixels > 0)
        {
            var scale = Math.Sqrt((double)MinPixels / pixels);
            scaledWidth = (int)(scaledWidth * scale);   // Math.trunc
            scaledHeight = (int)(scaledHeight * scale);
        }

        var paddedWidth = CeilDiv(scaledWidth, PatchSize) * PatchSize;
        var paddedHeight = CeilDiv(scaledHeight, PatchSize) * PatchSize;
        return SafeResize(scaledHeight, scaledWidth, paddedHeight, paddedWidth);
    }

    private static bool SameResize(GridResize a, GridResize b) =>
        a.GridHeight == b.GridHeight
        && a.GridWidth == b.GridWidth
        && a.BestHeight == b.BestHeight
        && a.BestWidth == b.BestWidth
        && a.NumTokens == b.NumTokens;

    /// <summary>
    /// harness 该发什么尺寸，才能让 provider 保留整张图：patch 补齐后的网格装得下 token 上限时
    /// 发原图，否则发"按原宽高比、取解出网格长边"的尺寸。provider 会在自己那边把短边补到整
    /// patch。小图永不被放大。
    /// </summary>
    /// <param name="width">源图宽（正整数像素）。</param>
    /// <param name="height">源图高（正整数像素）。</param>
    public static RequestImageProjection.ProjectedDimensions RequestImageDimensions(int width, int height)
    {
        var paddedWidth = CeilDiv(width, PatchSize) * PatchSize;
        var paddedHeight = CeilDiv(height, PatchSize) * PatchSize;
        if (GridTokens(GridCells(paddedHeight), GridCells(paddedWidth)) <= MaxImageTokens)
        {
            return new RequestImageProjection.ProjectedDimensions(width, height);
        }

        var solved = SolveResizeRatio(height, width, MaxImageTokens);
        return RequestImageProjection.LongEdgeDimensions(
            width,
            height,
            width >= height ? solved.BestWidth : solved.BestHeight);
    }

    /// <summary>DeepSeek 对给定尺寸的一张图收取的视觉 token 数。</summary>
    /// <param name="width">请求图宽（正整数像素）。</param>
    /// <param name="height">请求图高（正整数像素）。</param>
    /// <returns>provider 的视觉 token 价，至多 1024。</returns>
    public static int Count(int width, int height)
    {
        var result = ResizeOnce(width, height);
        for (var iteration = 1; iteration < 10; iteration += 1)
        {
            var next = ResizeOnce(result.BestWidth, result.BestHeight);
            if (SameResize(next, result)) return result.NumTokens;
            result = next;
        }

        throw new InvalidOperationException($"deepseek image tokens: resize did not converge for {width}x{height}");
    }
}
