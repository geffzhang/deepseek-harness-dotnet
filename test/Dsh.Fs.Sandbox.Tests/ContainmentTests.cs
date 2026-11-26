namespace Dsh.Fs.Sandbox.Tests;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 沙箱后端的两件纯判定（上游 <c>fs-sandbox/tests/containment.spec.ts</c> 的 5 条，可移植的 3 条
/// ＋ <c>roots.ts</c> 的 2 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 5 条里有 2 条本仓落不了，理由都是同一个（`C390`）：文件系统身份回退。</b>
/// ① "按文件系统身份认出别名等价的根"要用 <c>(dev, ino)</c>；② "祖先里有普通文件时不算包含"
/// 要沿祖先逐级 <c>stat</c>。两者在 .NET 里都得 P/Invoke（<c>GetFileInformationByHandle</c>），
/// 与本仓 AOT＋零 unsafe 的取舍冲突，而收益只覆盖 Windows 的 8.3 别名这一档。
/// <b>如实不移植，不写假的通过。</b>
/// </para>
/// <para>
/// <b>判据一律显式给 <c>caseSensitive</c>。</b> 缺省值跟着宿主平台走，而判据要能在两个平台上
/// 给出同一个结论——靠"我这台机器是 Windows"来定的判据，到了 CI 就是另一回事。
/// </para>
/// </remarks>
public sealed class ContainmentTests
{
    private static readonly string Sep = Path.DirectorySeparatorChar.ToString();

    /// <summary>把 POSIX 写法的路径换成平台写法（判据里的字面量照抄上游，拼的时候再换）。</summary>
    /// <param name="posix">用 <c>/</c> 分隔的写法。</param>
    /// <returns>平台写法。</returns>
    private static string P(string posix) => posix.Replace("/", Sep);

    [Fact]
    public void T2310AcceptsEqualPathsDescendantsAndTheFilesystemRootBoundary()
    {
        // 相等算包含（根自己当然可写）。
        Assert.True(PathContainment.IsPathUnder(P("/a/b"), P("/a/b"), caseSensitive: true));

        // 后代算包含。
        Assert.True(PathContainment.IsPathUnder(P("/a/b/c/d.txt"), P("/a/b"), caseSensitive: true));

        // 文件系统根：任何绝对路径都在它下面（前缀已经是分隔符，不该拼出 "//"）。
        Assert.True(PathContainment.IsPathUnder(P("/a/b"), P("/"), caseSensitive: true));
        Assert.True(PathContainment.IsPathUnder(P("/"), P("/"), caseSensitive: true));
    }

    [Fact]
    public void T2311ComparesCaseInsensitivelyWhenAskedTo()
    {
        // Windows 语义：同一目录的不同大小写写法是同一个目录。
        Assert.True(PathContainment.IsPathUnder(P("/A/B/C.TXT"), P("/a/b"), caseSensitive: false));
        Assert.True(PathContainment.IsPathUnder(P("/a/b"), P("/A/B"), caseSensitive: false));

        // 正对照：显式要求区分大小写时，它们**不是**同一个。
        Assert.False(PathContainment.IsPathUnder(P("/A/B/C.TXT"), P("/a/b"), caseSensitive: true));
    }

    [Fact]
    public void T2312DeniesUnrelatedAndSiblingPrefixPaths()
    {
        Assert.False(PathContainment.IsPathUnder(P("/other/x"), P("/a/b"), caseSensitive: true));

        // ⚠️ **相邻目录不算子目录**：裸 StartsWith 会让 "/a/bc" 落在 "/a/b" 里。
        //    那是越界写的入口，也是这条判据存在的主要理由。
        Assert.False(PathContainment.IsPathUnder(P("/a/bc/d.txt"), P("/a/b"), caseSensitive: true));

        // 前缀同段但短一截（根比目标长）也不在下面。
        Assert.False(PathContainment.IsPathUnder(P("/a"), P("/a/b"), caseSensitive: true));
    }

    [Fact]
    public void T2313WritableRootsExistOnlyInWorkspaceWriteMode()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "ws-" + Guid.NewGuid().ToString("N"));
        var readOnly = SandboxWritableRoots.WritableRoots(new SandboxExecutionPolicy(SandboxMode.ReadOnly, workspace));
        var fullAccess = SandboxWritableRoots.WritableRoots(new SandboxExecutionPolicy(SandboxMode.DangerFullAccess, workspace));

        // ⚠️ 非 workspace-write 模式给**空集**而不是"什么都能写"：
        //    漏判的调用方会因此失败关闭，而不是全盘可写。
        Assert.Empty(readOnly);
        Assert.Empty(fullAccess);

        var writable = SandboxWritableRoots.WritableRoots(new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, workspace));

        Assert.Contains(Path.GetFullPath(workspace), writable);
        Assert.Contains(Path.GetFullPath(Path.GetTempPath()), writable);

        // 每个根都必须是绝对且已归一的（否则后面的包含判定会出现"看起来相同但串不同"的假否定）。
        Assert.All(writable, root => Assert.True(Path.IsPathFullyQualified(root), root));
    }

    [Fact]
    public void T2314WritableRootsAreCanonicalizedAndDeduplicated()
    {
        // 工作区根恰好就是平台临时目录时，不该出现两份（归一后去重）。
        var temp = Path.GetTempPath();
        var writable = SandboxWritableRoots.WritableRoots(
            new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, temp + Sep + "." + Sep));

        Assert.Equal(1, writable.Count(root => string.Equals(root, Path.GetFullPath(temp), StringComparison.Ordinal)));
        Assert.Equal(writable.Count, writable.Distinct(StringComparer.Ordinal).Count());
    }
}
