namespace Dsh.Tools.Tests;

/// <summary>
/// 环块增量渲染判据（上游 <c>shell/tool-bash/tests/background.spec.ts</c> 的 <c>ringDelta</c> 1 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么这条判据只有 3 个断言却值得单独落一片。</b> 它钉的是"前台交出的输出"与之后
/// <c>job_output</c> 读到的形状**逐字一致**；上游另有一处同语义实现
/// （<c>jobs/tool-jobs/src/render.ts</c> 的 <c>renderModelDelta</c>），两份写法独立，
/// 任何一处漏掉"只在 stdout 不以换行结尾时补分隔"都会让两处输出分岔。
/// </remarks>
public sealed class RingDeltaTests
{
    [Fact]
    public void RendersStdoutChunksInOrderAndEveryStderrChunkInOneTrailingSection()
    {
        Assert.Equal(string.Empty, RingDelta.Render([]));

        Assert.Equal(
            "a\nb\n[stderr]\nwarn\n",
            RingDelta.Render(
            [
                new JobChunk(0, "a\n", JobChannel.Stdout),
                new JobChunk(2, "warn\n", JobChannel.Stderr),
                new JobChunk(7, "b", JobChannel.Stdout),
            ]));

        // 只有 stderr：不留前导空行
        Assert.Equal(
            "[stderr]\nonly\n",
            RingDelta.Render([new JobChunk(0, "only\n", JobChannel.Stderr)]));
    }

    [Fact]
    public void TreatsAMissingChannelAsStdout()
    {
        Assert.Equal("plain", RingDelta.Render([new JobChunk(0, "plain")]));
    }

    [Fact]
    public void DoesNotDoubleTheSeparatorWhenStdoutAlreadyEndsWithANewline()
    {
        Assert.Equal(
            "x\n[stderr]\ne",
            RingDelta.Render(
            [
                new JobChunk(0, "x\n", JobChannel.Stdout),
                new JobChunk(2, "e", JobChannel.Stderr),
            ]));
    }
}
