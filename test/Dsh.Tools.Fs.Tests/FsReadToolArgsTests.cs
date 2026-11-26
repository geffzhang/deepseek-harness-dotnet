namespace Dsh.Tools.Fs.Tests;

/// <summary>
/// `read` 的参数校验与上限（上游 <c>read.ts</c> 的 <c>parseReadArgs</c> ＋ <c>ReadToolCaps</c>）。
/// </summary>
/// <remarks>
/// <b>第三条约束最容易被漏</b>：schema 能说"是个数"，说不了"不许超过配置里那个上限"。
/// 而它恰恰是唯一一档会**多读**的错——一个 `limit: 100000` 的调用会把整份大文件读进模型上下文。
/// </remarks>
public sealed class FsReadToolArgsTests
{
    private const int MaxLimit = FsReadToolArgs.DefaultLimit;

    [Fact]
    public void T2349TheDefaultsAreOneBasedAndUseTheDeploymentLimit()
    {
        var (path, offset, limit) = FsReadToolArgs.Parse("a.txt", offset: null, limit: null, MaxLimit);

        Assert.Equal("a.txt", path);
        // ⚠️ offset 是 **1 基**：与行号一致，免得每次续读都要自己减一。
        Assert.Equal(1, offset);
        Assert.Equal(MaxLimit, limit);
    }

    [Fact]
    public void T2350ThePathIsNotTrimmed()
    {
        // 与 write/edit 同一条：POSIX 上带前后空格的路径是另一个文件。
        Assert.Equal(" a.txt ", FsReadToolArgs.Parse(" a.txt ", null, null, MaxLimit).FilePath);
    }

    [Fact]
    public void T2351BlankPathsAndNonPositiveNumbersAreRejected()
    {
        _ = Assert.Throws<ArgumentException>(() => FsReadToolArgs.Parse("  ", null, null, MaxLimit));
        _ = Assert.Throws<ArgumentException>(() => FsReadToolArgs.Parse("a.txt", offset: 0, limit: null, MaxLimit));
        _ = Assert.Throws<ArgumentException>(() => FsReadToolArgs.Parse("a.txt", offset: -1, limit: null, MaxLimit));
        _ = Assert.Throws<ArgumentException>(() => FsReadToolArgs.Parse("a.txt", offset: null, limit: 0, MaxLimit));
    }

    [Fact]
    public void T2352ALimitAboveTheDeploymentCapIsRejectedNotClamped()
    {
        // ⚠️ **拒绝而不是夹到上限**：静默 clamp 会让模型以为它要的 100000 行都在，
        //    而实际只给了 2000 行——它不会去续读，因为响应里没有任何迹象。
        var error = Assert.Throws<ArgumentException>(
            () => FsReadToolArgs.Parse("a.txt", null, MaxLimit + 1, MaxLimit));
        Assert.Contains($"less than or equal to {MaxLimit}", error.Message, StringComparison.Ordinal);

        // 正对照：正好等于上限是允许的。
        Assert.Equal(MaxLimit, FsReadToolArgs.Parse("a.txt", null, MaxLimit, MaxLimit).Limit);
    }
}
