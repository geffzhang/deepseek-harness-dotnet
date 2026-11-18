namespace Dsh.Tools.Tests;

using Dsh.Tools;
using Xunit;

/// <summary>
/// <c>packages/shell/shell/tests/render.spec.ts</c> 的 <c>parseExitStatus</c> 一族（4 条）。
/// </summary>
/// <remarks>
/// 这些判据钉的是**标记识别的边界**：必须「前导换行 ＋ 串尾」才算标记。
/// 放宽一点，命令自己打印的那行 <c>[exit code: 5]</c> 就会被读成失败、
/// 而且从 body 里消失——那是真实的静默数据损坏。
/// </remarks>
public sealed class ShellRenderTests
{
    /// <summary>一比一 <c>:16</c>：无标记时恢复干净退出 0，body 逐字保留（含末尾空行）。</summary>
    [Fact]
    public void RecoversACleanExitZeroWithTheBodyVerbatim()
    {
        var first = ShellRender.ParseExitStatus("hi\n\n");
        Assert.Equal("hi\n\n", first.Body);
        Assert.Equal(0, first.ExitCode);
        Assert.Null(first.Signal);

        var empty = ShellRender.ParseExitStatus(string.Empty);
        Assert.Equal(string.Empty, empty.Body);
        Assert.Equal(0, empty.ExitCode);
    }

    /// <summary>一比一 <c>:22</c>：非零退出只剥掉它自己的标记。</summary>
    [Fact]
    public void RecoversANonZeroExitAndStripsOnlyItsMarker()
    {
        var marked = ShellRender.ParseExitStatus("oops\n[exit code: 3]");
        Assert.Equal("oops", marked.Body);
        Assert.Equal(3, marked.ExitCode);
        Assert.Null(marked.Signal);

        // ⚠️ 标记需要「前导换行 ＋ 串尾」：一段**以标记样子结尾**的干净结果
        // 不能被读成失败，文本必须留在 body 里。
        var literal = ShellRender.ParseExitStatus("[exit code: 5]");
        Assert.Equal("[exit code: 5]", literal.Body);
        Assert.Equal(0, literal.ExitCode);
        Assert.Null(literal.Signal);
    }

    /// <summary>一比一 <c>:33</c>：信号杀死优先于任何非零退出标记。</summary>
    [Fact]
    public void RecoversASignalKillAheadOfANonZeroExit()
    {
        var killed = ShellRender.ParseExitStatus("gone\n[killed by signal: SIGKILL]");
        Assert.Equal("gone", killed.Body);
        Assert.Equal("SIGKILL", killed.Signal);
        Assert.Null(killed.ExitCode);
        Assert.True(killed.HasSignal);

        // 没有前导换行的假信号标记是输出，不是被杀。
        var literal = ShellRender.ParseExitStatus("[killed by signal: SIGKILL]");
        Assert.Equal("[killed by signal: SIGKILL]", literal.Body);
        Assert.Equal(0, literal.ExitCode);
        Assert.Null(literal.Signal);
    }

    /// <summary>
    /// 丙：标记必须**锚定串尾**——标记后面还有内容就不是标记。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条补的是上游判据的覆盖缺口。</b> 上游的输入都让标记恰在串尾，
    /// 去掉 <c>$</c> 也不影响匹配（§477 的变异 M2 实测无判据变红）。
    /// 真实的输出里完全可能是「先打印一行看着像标记的文本、再打印别的东西」——
    /// 那种行不该被吃掉。
    /// </remarks>
    [Fact]
    public void RequiresTheMarkerToAnchorAtTheEndOfTheString()
    {
        // 前导换行有了，但后面还有内容 ⇒ 不是串尾标记，不该被吃掉。
        var notAMarker = ShellRender.ParseExitStatus("out\n[exit code: 3]\nmore output");
        Assert.Equal("out\n[exit code: 3]\nmore output", notAMarker.Body);
        Assert.Equal(0, notAMarker.ExitCode);

        var signalNotAMarker = ShellRender.ParseExitStatus("out\n[killed by signal: SIGKILL]\nmore output");
        Assert.Equal("out\n[killed by signal: SIGKILL]\nmore output", signalNotAMarker.Body);
        Assert.Equal(0, signalNotAMarker.ExitCode);
        Assert.Null(signalNotAMarker.Signal);
    }

    /// <summary>
    /// 一比一 <c>:44</c>：药丸不显示的超时标记留在 body 里，只剥退出码标记。
    /// </summary>
    [Fact]
    public void KeepsMarkersNoPillShowsInTheBody()
    {
        var parsed = ShellRender.ParseExitStatus("slow\n[timed out after 100ms]\n[exit code: 143]");

        // 超时标记**留在 body**（没有药丸显示它），退出码标记被剥掉。
        Assert.Equal("slow\n[timed out after 100ms]", parsed.Body);
        Assert.Equal(143, parsed.ExitCode);
        Assert.Null(parsed.Signal);
    }
}
