using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="ShellActivityState"/> 的判据（上游 <c>shell-activity-files.spec.ts</c> 第一条
/// <c>accepts only fresh complete records from the original shell and advances revisions on input</c>）。
/// </summary>
/// <remarks>
/// <b>零文件系统：状态机只通过 <see cref="IPosixFileSystem.ReadText"/> 读一个文件。</b> 于是把「那个文件
/// 此刻是什么内容」做成一个可改的假实现，就能把上游那条判据的完整序列（9 步）逐位复现，不需要
/// 真目录、不需要 WSL。真 POSIX 那一半在 <c>ShellActivityPreparationTests</c> 里走真 WSL 验。
/// </remarks>
public sealed class ShellActivityStateTests
{
    /// <summary>「state 文件此刻的内容」——判据改它，状态机读它。</summary>
    private sealed class FakePosixFileSystem : IPosixFileSystem
    {
        public string StateContents { get; set; } = string.Empty;
        public List<string> RemovedTrees { get; } = [];

        public string MakeTempDirectory(string prefix) => "/tmp/fake/" + prefix;

        public void WriteFileExclusive(string path, string contents) => StateContents = contents;

        public string ReadText(string path) =>
            path.EndsWith("/state", StringComparison.Ordinal) ? StateContents : string.Empty;

        public void RemoveTree(string path) => RemovedTrees.Add(path);
    }

    [Fact]
    public void AcceptsOnlyFreshCompleteRecordsFromTheOriginalShell()
    {
        var fs = new FakePosixFileSystem();
        var activity = new ShellActivityState("/tmp/private", fs);

        // ① 什么都没写 ⇒ unknown。
        Assert.Equal(TerminalActivityState.Unknown, activity.Inspect(123).State);

        fs.StateContents = "123:1:idle\n";
        var idle = activity.Inspect(123);
        Assert.Equal(TerminalActivityState.Idle, idle.State);

        // ② 内容没变 ⇒ revision 不涨（上游比的是字符串）。
        Assert.Equal(idle, activity.Inspect(123));

        // ③ invalidate ⇒ unknown，且 revision +1。
        activity.Invalidate();
        Assert.Equal(
            new SubprocessTerminalActivity(TerminalActivityState.Unknown, idle.Revision + 1),
            activity.Inspect(123));

        // ④ 新内容 ⇒ busy。
        fs.StateContents = "123:2:busy";
        Assert.Equal(TerminalActivityState.Busy, activity.Inspect(123).State);

        // ⑤ pid 对不上 ⇒ unknown（那个 shell 已经不是这个 shell）。
        fs.StateContents = "999:2:idle\n";
        Assert.Equal(TerminalActivityState.Unknown, activity.Inspect(123).State);

        // ⑥ 半条记录 ⇒ unknown（正则整串锚定）。
        fs.StateContents = "123:3:id";
        Assert.Equal(TerminalActivityState.Unknown, activity.Inspect(123).State);

        // ⑦ dispose 之后读不到 ⇒ unknown。
        activity.Dispose();
        fs.StateContents = string.Empty;
        Assert.Equal(TerminalActivityState.Unknown, activity.Inspect(123).State);
        Assert.Equal(["/tmp/private"], fs.RemovedTrees);
    }

    [Fact]
    public void AStaleRecordSnapshotIsNeverTreatedAsEvidence()
    {
        var fs = new FakePosixFileSystem { StateContents = "123:1:idle\n" };
        var activity = new ShellActivityState("/tmp/private", fs);

        // 先读到 idle（有证据）。
        Assert.Equal(TerminalActivityState.Idle, activity.Inspect(123).State);

        // 作废后再读同一份内容 ⇒ 仍是 unknown，因为那是输入之前的老证据。
        activity.Invalidate();
        Assert.Equal(TerminalActivityState.Unknown, activity.Inspect(123).State);
    }

    [Theory]
    [InlineData("123:1:idle", TerminalActivityState.Idle)]   // 无行尾换行也接受
    [InlineData("123:1:busy\n", TerminalActivityState.Busy)]
    [InlineData("123:1:unknown\n", TerminalActivityState.Unknown)] // 记录里不该出现 unknown
    [InlineData("123:1:idle\r\n", TerminalActivityState.Unknown)]  // \r 不在正则里
    [InlineData(" 123:1:idle\n", TerminalActivityState.Unknown)]   // 前导空格
    [InlineData("123:1:idle \n", TerminalActivityState.Unknown)]   // 尾随空格
    [InlineData("123::idle\n", TerminalActivityState.Unknown)]     // 空序号
    [InlineData("abc:1:idle\n", TerminalActivityState.Unknown)]    // pid 非数字
    public void OnlyTheExactRecordShapeYieldsAPositiveEvidenceWord(string record, TerminalActivityState expected)
    {
        var fs = new FakePosixFileSystem { StateContents = record };
        var activity = new ShellActivityState("/tmp/private", fs);

        Assert.Equal(expected, activity.Inspect(123).State);
    }

    [Fact]
    public void RevisionAdvancesOnEveryContentChangeAndOnInvalidate()
    {
        var fs = new FakePosixFileSystem();
        var activity = new ShellActivityState("/tmp/private", fs);

        Assert.Equal(0, activity.Revision);
        fs.StateContents = "1:1:idle\n";
        activity.Inspect(1);                       // 内容从 '' 变 ⇒ +1
        Assert.Equal(1, activity.Revision);
        activity.Inspect(1);                       // 没变 ⇒ 不涨
        Assert.Equal(1, activity.Revision);
        activity.Invalidate();                     // 无条件 +1
        Assert.Equal(2, activity.Revision);
        fs.StateContents = "1:2:idle\n";
        activity.Inspect(1);                       // 变了 ⇒ +1
        Assert.Equal(3, activity.Revision);
    }
}
