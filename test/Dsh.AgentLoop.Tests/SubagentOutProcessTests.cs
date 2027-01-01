namespace Dsh.AgentLoop.Tests;

using Dsh.Tools;

/// <summary>
/// 跨进程后端纯校验辅助的判据（上游 <c>packages/subagent/subagent/src/out-of-process.ts</c> 的
/// <c>assertUsableCwd</c>＋<c>isEnterableDirectory</c> 与 <c>assertPositiveFinite</c>）。
/// </summary>
/// <remarks>
/// <b>收敛（§1212）后这一份是唯一的实现</b>：四个外部 provider（acp／claude-code／codex／dsh-sdk）
/// 的 <c>child cwd</c> 校验都从这里走，判据钉住两支文案与返回值。上游的搜索权限探测
/// （<c>accessSync(X_OK)</c>）在 Windows 无对应物，<see cref="System.IO.Directory.Exists"/>
/// 是本仓形态（形状差记 §1212）。
/// </remarks>
public sealed class SubagentOutProcessTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dsh-out-process-");

    public void Dispose() => _root.Delete(recursive: true);

    private string PathOf(string name) => System.IO.Path.Combine(_root.FullName, name);

    [Fact]
    public void T3322RejectsRelativeCwdsWithTheConsumerDiagnosticAndReturnsValidatedCwd()
    {
        // 相对路径被拒，prefix／label 逐字进诊断（四个消费方各自传自己的前缀）。
        var relative = Assert.Throws<ArgumentException>(
            () => SubagentOutProcess.AssertUsableCwd("subagent-acp", "child cwd", "relative"));
        Assert.Equal("subagent-acp: child cwd must be an absolute path: relative", relative.Message);

        // 校验通过时原样返回（cwd 兼作孩子的工作区身份，不能被悄悄改写）。
        var validated = SubagentOutProcess.AssertUsableCwd("subagent-dsh-sdk", "child cwd", _root.FullName);
        Assert.Equal(_root.FullName, validated);
    }

    [Fact]
    public void T3323RejectsNonEnterableDirectoriesBeforeTheProcessBoundary()
    {
        // 不存在的路径：在 spawn 之前响亮失败，而不是落成含混的 ENOENT。
        var missing = Assert.Throws<ArgumentException>(
            () => SubagentOutProcess.AssertUsableCwd("subagent-codex", "child cwd", PathOf("absent")));
        Assert.Equal(
            $"subagent-codex: child cwd is not an accessible directory: {PathOf("absent")}",
            missing.Message);

        // 文件不是目录（上游 isEnterableDirectory 的 isDirectory() 半边）。
        var filePath = PathOf("plain.txt");
        File.WriteAllText(filePath, "x");
        var notDirectory = Assert.Throws<ArgumentException>(
            () => SubagentOutProcess.AssertUsableCwd("subagent-claude-code", "child cwd", filePath));
        Assert.Equal(
            $"subagent-claude-code: child cwd is not an accessible directory: {filePath}",
            notDirectory.Message);
    }

    [Fact]
    public void T3324AssertsPositiveFiniteBoundsWithTheConsumerDiagnostic()
    {
        // 零会跳过等待、负数与 NaN 会卡住：三支都被拒，文案带消费方前缀与字段名。
        foreach (var value in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
        {
            var error = Assert.Throws<ArgumentException>(
                () => SubagentOutProcess.AssertPositiveFinite("subagent-codex", "shutdownTimeoutMs", value));
            Assert.Equal(
                "subagent-codex: shutdownTimeoutMs must be a positive finite number",
                error.Message);
        }

        // 正有限值通过（不抛）。
        SubagentOutProcess.AssertPositiveFinite("subagent-acp", "disposeGraceMs", 250.0);
    }
}
