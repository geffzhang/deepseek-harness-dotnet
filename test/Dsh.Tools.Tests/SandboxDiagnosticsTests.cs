using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// 一比一 <c>sandbox/tests/diagnostics.spec.ts</c> 的 11 条判据（含 <c>it.each</c> 各趟）。
/// </summary>
public class SandboxDiagnosticsTests
{
    private static string NewTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static RunnerSpawnError SpawnError(object? code, object? syscall, object? path)
        => new(code, path, syscall);

    // ── isRunnerSpawnFailure ──────────────────────────────────────────────────

    /// <summary>T568：两个已证明的 spawn 码归到 argv[0]（上游 it.each 两趟）。</summary>
    [Theory]
    [InlineData("EACCES")]
    [InlineData("ENOENT")]
    public void AttributesProvenExecutableSpawnCodeToArgv0(string code)
    {
        var dir = NewTempDir("dsh-diag-attr-");
        try
        {
            var runner = Path.Combine(dir, "runner");
            var error = SpawnError(code, $"spawn {runner}", runner);

            Assert.True(SandboxDiagnostics.IsRunnerSpawnFailure(error, runner, dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>T569：三个未证明的码即使字段齐全也不归因（上游 it.each 三趟）。</summary>
    [Theory]
    [InlineData("ENOEXEC")]
    [InlineData("ENOTDIR")]
    [InlineData("EPERM")]
    public void KeepsUnprovenExecutableCodeOrdinary(string code)
    {
        var dir = NewTempDir("dsh-diag-unproven-");
        try
        {
            var runner = Path.Combine(dir, "runner");
            var error = SpawnError(code, $"spawn {runner}", runner);

            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error, runner, dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// T570：cwd 必须先可用——绝对路径、裸命令、相对路径三种 runner 形式一概不归因。
    /// </summary>
    /// <remarks>
    /// 上游 <c>RUNNER_FORMS</c> 三趟在同一个 <c>it</c> 里，各造同一个观察点：cwd 不可用 ⇒ false。
    /// 另加「cwd 是文件」一档，钉住「存在但不是目录」也要拒绝。
    /// </remarks>
    [Fact]
    public void RequiresAUsableCallerCwd()
    {
        var dir = NewTempDir("dsh-diag-cwd-");
        try
        {
            var missingWorkdir = Path.Combine(dir, "missing-workdir");
            string[] runners = [Path.Combine(dir, "absolute"), "node", "./runner"];
            foreach (var runner in runners)
            {
                var error = SpawnError("ENOENT", $"spawn {runner}", runner);
                Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error, runner, missingWorkdir));
            }

            var fileWorkdir = Path.Combine(dir, "not-a-workdir");
            File.WriteAllText(fileWorkdir, "");
            var fileError = SpawnError("ENOTDIR", "spawn node", "node");
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(fileError, "node", fileWorkdir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// T571：资源不足、非 spawn、程序不符、字段类型不对、 unstructured 一概拒绝。
    /// </summary>
    /// <remarks>
    /// 一个 <c>it</c> 里的多个断言是**同一格**：「证据不足 ⇒ 不归因」。
    /// 但要逐位覆盖上游造的每一种不合格形态，不能只判第一档。
    /// </remarks>
    [Fact]
    public void RejectsResourceNonSpawnMismatchedAndUnstructuredFailures()
    {
        var dir = NewTempDir("dsh-diag-reject-");
        try
        {
            var missingRunner = Path.Combine(dir, "definitely-missing-runner");
            var error = (object? code, object? syscall = null, object? path = null) =>
                SpawnError(code, syscall ?? $"spawn {missingRunner}", path ?? missingRunner);

            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("EMFILE"), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("ENOMEM"), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error(2), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("ENOENT", "open"), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("ENOENT", 1), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(
                error("ENOENT", "spawn", Path.Combine(dir, "other")), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("ENOENT", "spawn", 1), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("ENOENT", "spawn", ""), missingRunner, dir));

            // 没有 path 字段时，只有完整的 `spawn <program>` 能指名。
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(
                SpawnError("ENOENT", "spawn", null), missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(
                SpawnError("ENOENT", "spawn other-runner", null), missingRunner, dir));

            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(null, missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure("not an error object", missingRunner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("ENOENT"), null, dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>T572：只认恰好指名 runner 的 syscall 与 error path（含带空格的路径）。</summary>
    [Fact]
    public void AcceptsOnlyFactsThatIdentifyTheExactRunner()
    {
        var dir = NewTempDir("dsh-diag-exact-");
        try
        {
            var runner = Path.Combine(dir, "runner with spaces");
            var error = (string syscall, object? path) => SpawnError("ENOENT", syscall, path);

            Assert.True(SandboxDiagnostics.IsRunnerSpawnFailure(error("spawn", runner), runner, dir));
            Assert.True(SandboxDiagnostics.IsRunnerSpawnFailure(error($"spawn {runner}", runner), runner, dir));
            Assert.True(SandboxDiagnostics.IsRunnerSpawnFailure(error($"spawn {runner}", null), runner, dir));
            Assert.False(SandboxDiagnostics.IsRunnerSpawnFailure(error("spawn other-runner", runner), runner, dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ── classifyRunnerFailure ─────────────────────────────────────────────────

    /// <summary>T573：空白签名不算证据——不能把退出码本身或无害通知当成致命行。</summary>
    [Fact]
    public void IgnoresEmptyAndWhitespaceOnlyFatalSignatures()
    {
        const string notice = "landlock-run: partial enforcement (older Landlock ABI)";
        var emptyRule = new[]
        {
            new RunnerFailureRule([125], ["", " ", "\t"]),
        };

        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(125, "", emptyRule));
        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(125, notice, emptyRule));
    }

    /// <summary>T574：丢掉空白签名时，旁边那条有效签名仍然生效。</summary>
    [Fact]
    public void KeepsValidFatalSignaturesActiveBesideAnIgnoredEmptyEntry()
    {
        const string notice = "landlock-run: partial enforcement (older Landlock ABI)";
        const string fatal = "landlock-run: ruleset creation failed";
        var rules = new[]
        {
            new RunnerFailureRule([125], ["", " ", "landlock-run: "], [notice]),
        };

        var match = SandboxDiagnostics.ClassifyRunnerFailure(125, $"{notice}\nchild diagnostic\n{fatal}", rules);

        Assert.NotNull(match);
        Assert.Equal(fatal, match.Detail);
    }

    /// <summary>T575：退出码闸门 + 整行信息行排除 + 返回**原始**致命行。</summary>
    [Fact]
    public void RequiresExit125PlusANonNoticeFatalLineAndReturnsTheOriginalLine()
    {
        const string notice = "landlock-run: partial enforcement (older Landlock ABI)";
        var rules = new[] { new RunnerFailureRule([125], ["landlock-run: "], [notice]) };

        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(1, notice, rules));
        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(2, notice, rules));
        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(125, notice, rules));
        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(125, notice.ToUpperInvariant(), rules));

        // 信息行后面追加了内容 ⇒ 不再是整行相等，必须按致命行处理。
        var extended = $"{notice}: extra detail";
        Assert.Equal(extended, SandboxDiagnostics.ClassifyRunnerFailure(125, extended, rules)?.Detail);

        var fatal = "landlock-run: exec failed: No such file or directory";
        Assert.Equal(fatal, SandboxDiagnostics.ClassifyRunnerFailure(125, $"{notice}\n{fatal}", rules)?.Detail);
    }

    /// <summary>T576：已知与未来的 Landlock 致命诊断一律 fail-closed（上游 it.each 七趟）。</summary>
    [Theory]
    [InlineData("landlock-run: usage error: missing `-- <argv>...` command")]
    [InlineData("landlock-run: landlock is not enforced by this kernel (ABI unsupported or disabled)")]
    [InlineData("landlock-run: cannot open rule path: /gone: No such file or directory")]
    [InlineData("landlock-run: landlock ruleset error: Invalid argument")]
    [InlineData("landlock-run: exec failed: Permission denied")]
    [InlineData("landlock-run: out of memory")]
    [InlineData("landlock-run: future fatal diagnostic")]
    public void KeepsKnownAndFutureFatalDiagnosticsFailClosed(string fatal)
    {
        var rules = new[]
        {
            new RunnerFailureRule(
                [125],
                ["landlock-run: "],
                ["landlock-run: partial enforcement (older Landlock ABI)"]),
        };

        Assert.Equal(fatal, SandboxDiagnostics.ClassifyRunnerFailure(125, fatal, rules)?.Detail);
    }

    // ── 共享状态与匹配规则 ────────────────────────────────────────────────────

    /// <summary>T577：干净退出／信号退出不算，无退出码闸门的规则照样要匹配致命签名。</summary>
    [Fact]
    public void IgnoresCleanOrSignalExitsAndAcceptsAnUngatedRule()
    {
        var rules = new[] { new RunnerFailureRule(null, ["runner failed"]) };

        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(0, "runner failed", rules));
        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(null, "runner failed", rules));
        Assert.Null(SandboxDiagnostics.ClassifyRunnerFailure(1, "ordinary text", rules));
        Assert.Equal("RUNNER FAILED: detail",
            SandboxDiagnostics.ClassifyRunnerFailure(1, "RUNNER FAILED: detail", rules)?.Detail);
    }

    /// <summary>T578：共享 denial 签名只在失败退出上匹配（上游 it.each 四趟）。</summary>
    [Theory]
    [InlineData(null, "Permission denied", false)]
    [InlineData(0, "Permission denied", false)]
    [InlineData(1, "PERMISSION DENIED", true)]
    [InlineData(1, "ordinary output", false)]
    public void MatchesDenialSignaturesOnlyOnFailedExits(int? code, string stderr, bool expected)
    {
        Assert.Equal(expected, SandboxDiagnostics.MatchesSignature(code, stderr, ["permission denied"]));
    }
}
