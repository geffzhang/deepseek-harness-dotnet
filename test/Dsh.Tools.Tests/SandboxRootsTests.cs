namespace Dsh.Tools.Tests;

using Dsh.Sandbox;
using Dsh.Session;
using Dsh.Tools;
using Xunit;

/// <summary>
/// <c>packages/sandbox/sandbox/tests/roots.spec.ts</c> 的 <c>canonicalPath</c>／<c>writableRoots</c>（4 条）。
/// </summary>
/// <remarks>
/// 这两条语义钉的是「模式到允许名单」的那一步：它是 fs 栅栏与 Seatbelt 档案**共同的**推导，
/// 所以在这里钉一次，两边的对称性就有了根据。
/// </remarks>
public sealed class SandboxRootsTests
{
    private static readonly List<string> Created = [];

    private static string NewTempDir(string prefix)
    {
        var path = Path.Join(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..12]);
        _ = Directory.CreateDirectory(path);
        Created.Add(path);
        return path;
    }

    private static void Cleanup()
    {
        foreach (var path in Created)
        {
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (IOException)
            {
                // 尽力而为：判据的清理不该让判据自己失败。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        Created.Clear();
    }

    /// <summary>一比一 <c>:20</c>：存在的路径被解析成它的真实拼写。</summary>
    [Fact]
    public void ResolvesAnExistingPathToItsRealSpelling()
    {
        var dir = NewTempDir("dsh-roots-");
        try
        {
            // 规范化两次必须稳定（幂等），且等于全路径。
            var once = SandboxRoots.CanonicalPath(dir);
            Assert.Equal(Path.GetFullPath(dir), once);
            Assert.Equal(once, SandboxRoots.CanonicalPath(once));
        }
        finally
        {
            Cleanup();
        }
    }

    /// <summary>一比一 <c>:26</c>：解析不了时**原样返回拼写**（保守——它存在之前匹配不了任何东西）。</summary>
    [Fact]
    public void ReturnsTheSpellingAsIsWhenThePathCannotBeResolved()
    {
        var missing = Path.Join(Path.GetTempPath(), "does-not-exist-anywhere-xyz-" + Guid.NewGuid().ToString("N")[..8]);

        // ⚠️ 不编后备值：返回的就是传进来的那条拼写。
        var canonical = SandboxRoots.CanonicalPath(missing);
        Assert.Equal(Path.GetFullPath(missing), canonical);
        Assert.False(Directory.Exists(missing));
    }

    /// <summary>一比一 <c>:32</c>：<c>read-only</c> 什么都不授予。</summary>
    [Fact]
    public void ReadOnlyGrantsNothing()
        => Assert.Empty(SandboxRoots.WritableRoots(
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, Environment.CurrentDirectory)));

    /// <summary>
    /// 乙：工作区根**就是**平台临时区时，仍然只出现一次。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条补的是上游判据的覆盖缺口。</b> 上游只在一个「三个候选互不相同」的
    /// 环境里跑那条去重断言（在 Linux／macOS 上 <c>/tmp</c> 与 <c>os.tmpdir()</c> 常常同指一处，
    /// 但在 Windows 上 <c>/tmp</c> 解析成盘符根下的 <c>\tmp</c>、而 <c>GetTempPath()</c> 在用户目录，
    /// 于是三者互异 ⇒ 去掉去重也不红，§480 的变异 M3 实测如此）。
    /// 这里把**工作区根本身设成平台临时区**，重复就必然发生，去重才可观测。
    /// </remarks>
    [Fact]
    public void DeduplicatesWhenTheWorkspaceRootIsItselfATempArea()
    {
        var workspace = NewTempDir("dsh-ws-same-");
        try
        {
            // 工作区根 ＝ 平台临时区时，规范化后必然撞车。
            var writable = SandboxRoots.WritableRoots(
                new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, Path.GetTempPath()));

            Assert.Equal(writable.Count, writable.Distinct(StringComparer.Ordinal).Count());

            // 再把工作区根设成那个临时目录本身，同样不能出现两次。
            var second = SandboxRoots.WritableRoots(
                new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, workspace));
            Assert.Equal(second.Count, second.Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            Cleanup();
        }
    }

    /// <summary>
    /// §1185：链接解析失败时仍保留词法归一的绝对路径，不退回原始 "/tmp" 拼写。
    /// </summary>
    [Fact]
    public void T2999KeepsFullyQualifiedRootWhenLinkResolutionFails()
    {
        // Windows 上 /tmp 词法归一成当前盘符根 \tmp；该目录不存在时 ResolveLinkTarget 抛 IOException。
        // 退回原始 "/tmp" 会让允许名单混进非绝对串，导致包含判定出现假否定（T2313）。
        var canonical = SandboxRoots.CanonicalPath("/tmp");
        Assert.True(Path.IsPathFullyQualified(canonical), canonical);
        Assert.Equal(Path.GetFullPath("/tmp"), canonical);
        Assert.Equal(canonical, SandboxRoots.CanonicalPath(canonical));
    }

    /// <summary>§1185：<c>workspace-write</c> 允许名单的每条根都是绝对且去重的。</summary>
    [Fact]
    public void T3000WritableRootsStayAbsoluteAndDeduplicatedWhenHostTmpIsAbsent()
    {
        var workspace = NewTempDir("dsh-ws-abs-");
        try
        {
            var writable = SandboxRoots.WritableRoots(
                new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, workspace));

            Assert.Contains(Path.GetFullPath(workspace), writable);
            Assert.Contains(SandboxRoots.CanonicalPath("/tmp"), writable);
            Assert.All(writable, root => Assert.True(Path.IsPathFullyQualified(root), root));
            Assert.Equal(writable.Count, writable.Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            Cleanup();
        }
    }

    /// <summary>§1185：任何链接解析失败的候选根都不把未归一的拼写泄漏进允许名单。</summary>
    [Theory]
    [InlineData("/tmp")]
    [InlineData("relative/../missing-root")]
    public void T3001LexicallyNormalizesRootsThatCannotBeResolved(string candidate)
    {
        var canonical = SandboxRoots.CanonicalPath(candidate);
        Assert.True(Path.IsPathFullyQualified(canonical), canonical);
        Assert.Equal(Path.GetFullPath(candidate), canonical);
    }

    /// <summary>
    /// 一比一 <c>:36</c>：<c>workspace-write</c> 授予工作区根＋平台临时区，规范化且去重。
    /// </summary>
    [Fact]
    public void WorkspaceWriteGrantsTheRootPlusPlatformTempAreasCanonicalAndDeduplicated()
    {
        var workspace = NewTempDir("dsh-ws-");
        try
        {
            var writable = SandboxRoots.WritableRoots(
                new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, workspace));

            Assert.Contains(Path.GetFullPath(workspace), writable);
            Assert.Contains(SandboxRoots.CanonicalPath("/tmp"), writable);
            Assert.Contains(SandboxRoots.CanonicalPath(Path.GetTempPath()), writable);

            // 规范化**之后**去重（/tmp 与平台临时目录可能指同一个地方）。
            Assert.Equal(writable.Count, writable.Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            Cleanup();
        }
    }
}
