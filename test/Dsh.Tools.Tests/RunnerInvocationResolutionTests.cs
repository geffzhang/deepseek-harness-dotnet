using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="RunnerInvocationResolution"/> 的判据（上游 <c>spawn-runner.spec.ts</c> 的
/// <c>resolves the source runner entry and checks concrete paths without executing it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游那条判据要真 <c>process.execPath</c> 与 <c>import.meta.resolve('tsx/esm')</c>。</b>
/// 本仓把四个事实做成入参（§504 实测证明两条嵌入路都不通：LibNode 只有 C++ 入口、
/// NodeApi 的 <c>execPath</c> 返回 <c>dotnet.exe</c>），所以判据只能钉
/// <strong>分支选择与产物形状</strong>——那恰好是上游那条判据里与运行时无关的全部内容。
/// </para>
/// <para>
/// <b>⚠️ 一条不可省的测试：三支的优先级。</b> 打包标记一旦存在，即使 <c>SelfEntryIsTypeScript</c>
/// 为真也只出 <c>[execPath]</c>——上游那个 <c>if ('pkg' in process)</c> 在最前面。顺序错了会在
/// 单文件打包里多塞两个参数，而多余的 <c>--import</c> 会让 Node 去找一个不存在的 tsx。
/// </para>
/// </remarks>
public sealed class RunnerInvocationResolutionTests
{
    private const string ExecPath = "/usr/local/bin/node";
    private const string SelfEntry = "/repo/src/bin.ts";
    private const string BuiltEntry = "/repo/dist/runner.js";
    private const string TsxEntry = "file:///repo/node_modules/tsx/dist/esm/index.mjs";

    private static RunnerEntryFacts Facts(
        bool packaged = false,
        bool source = true) =>
        new(ExecPath, packaged, source, SelfEntry, BuiltEntry, TsxEntry);

    // ── ① 打包形态 ─────────────────────────────────────────────────────

    [Fact]
    public void ThePackagedFormUsesOnlyTheExecutable()
    {
        var invocation = RunnerInvocationResolution.Resolve(Facts(packaged: true));

        Assert.Equal(ExecPath, invocation.Program);
        Assert.Empty(invocation.Arguments);
    }

    /// <summary>
    /// 打包标记优先于其余两支：即使源码形态也成立，也只出可执行文件。
    /// </summary>
    [Fact]
    public void ThePackagedFormWinsOverTheOtherTwoBranches()
    {
        var invocation = RunnerInvocationResolution.Resolve(Facts(packaged: true, source: true));

        Assert.Empty(invocation.Arguments);
    }

    // ── ② 构建产物形态 ─────────────────────────────────────────────────

    [Fact]
    public void TheBuiltFormPassesTheBuiltEntryAfterTheExecutable()
    {
        var invocation = RunnerInvocationResolution.Resolve(Facts(source: false));

        Assert.Equal(ExecPath, invocation.Program);
        Assert.Equal([BuiltEntry], invocation.Arguments);
    }

    /// <summary>构建产物形态<strong>不</strong>带 <c>--import</c>（不需要 tsx）。</summary>
    [Fact]
    public void TheBuiltFormNeverPassesTheImportFlag()
    {
        var invocation = RunnerInvocationResolution.Resolve(Facts(source: false));

        Assert.DoesNotContain(RunnerInvocationResolution.ImportFlag, invocation.Arguments);
        Assert.DoesNotContain(TsxEntry, invocation.Arguments);
    }

    // ── ③ 源码形态 ─────────────────────────────────────────────────────

    [Fact]
    public void TheSourceFormImportsTsxThenRunsTheBinEntry()
    {
        var invocation = RunnerInvocationResolution.Resolve(Facts());

        Assert.Equal(ExecPath, invocation.Program);
        Assert.Equal([RunnerInvocationResolution.ImportFlag, TsxEntry, SelfEntry], invocation.Arguments);
    }

    /// <summary>
    /// <c>--import</c> 必须在 tsx 之前、tsx 必须在 bin 之前——顺序是契约。
    /// </summary>
    [Fact]
    public void TheSourceFormArgumentOrderIsImportThenTsxThenBin()
    {
        var arguments = RunnerInvocationResolution.Resolve(Facts()).Arguments;

        Assert.Equal(3, arguments.Count);
        Assert.Equal("--import", arguments[0]);
        Assert.Equal(TsxEntry, arguments[1]);
        Assert.Equal(SelfEntry, arguments[2]);
    }

    /// <summary>
    /// 源码形态<strong>不</strong>带构建产物入口——两支互斥，不能都塞。
    /// </summary>
    [Fact]
    public void TheSourceFormNeverPassesTheBuiltEntry()
    {
        var invocation = RunnerInvocationResolution.Resolve(Facts());

        Assert.DoesNotContain(BuiltEntry, invocation.Arguments);
    }

    // ── 那个必须忠实的不对称 ───────────────────────────────────────────

    /// <summary>
    /// tsx 入口<strong>保持 file URL 原样</strong>传下去（上游没有对它做 <c>fileURLToPath</c>），
    /// 而构建产物入口是路径。两者形状不同，不能统一。
    /// </summary>
    [Fact]
    public void TheTsxEntryKeepsItsFileUrlWhileTheBuiltEntryIsAPath()
    {
        var source = RunnerInvocationResolution.Resolve(Facts()).Arguments[1];
        var built = RunnerInvocationResolution.Resolve(Facts(source: false)).Arguments[0];

        Assert.StartsWith("file://", source, StringComparison.Ordinal);
        Assert.False(built.StartsWith("file://", StringComparison.Ordinal));
    }

    // ── 边界 ───────────────────────────────────────────────────────────

    [Fact]
    public void ResolveRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => RunnerInvocationResolution.Resolve(null!));
    }
}
