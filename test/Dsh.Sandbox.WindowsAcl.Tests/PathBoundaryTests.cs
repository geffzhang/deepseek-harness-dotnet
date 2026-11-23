namespace Dsh.Sandbox.WindowsAcl.Tests;

using Dsh.Sandbox.WindowsAcl;

/// <summary>
/// 目录边界判定的判据（上游 <c>sandbox-windows-acl/src/path-boundary.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这两条断言防的是"能力泄漏"：</b> 工作区写权限与临时目录写权限一旦重叠，
/// 两种能力就合并成一种——而合并之后**撤销不再生效**。
/// </para>
/// <para>
/// <b>⚠️ 因此每一条"该抛"都必须配一条"不该抛"。</b> 一个永远抛的断言看起来"很安全"，
/// 但它会让所有合法配置都起不来——那是另一种失效。
/// </para>
/// </remarks>
public sealed class PathBoundaryTests
{
    private const string Workspace = "C:\\work\\demo";
    private const string Outside = "C:\\temp\\private";

    [Fact]
    public void AcceptsATempRootOutsideTheWorkspace()
    {
        // 正对照：合法配置不该抛。
        PathBoundary.AssertTempRootOutsideWorkspace(Workspace, Outside);
    }

    [Fact]
    public void RejectsATempRootInsideTheWorkspace()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => PathBoundary.AssertTempRootOutsideWorkspace(Workspace, "C:\\work\\demo\\temp"));

        Assert.Contains("must be outside the workspace", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsATempRootEqualToTheWorkspace()
    {
        // ⚠️ 相等也算"在里面"——一个目录当然在它自己里面。
        Assert.Throws<ArgumentException>(
            () => PathBoundary.AssertTempRootOutsideWorkspace(Workspace, Workspace));
    }

    [Fact]
    public void RejectsATempRootReachedThroughDotDot()
    {
        // ⚠️ 规范化是前提：`C:\work\demo\..\demo\temp` 字面上与工作区不同，
        //    但它确实在工作区里。不规范化会让这条判据失效。
        Assert.Throws<ArgumentException>(
            () => PathBoundary.AssertTempRootOutsideWorkspace(Workspace, "C:\\work\\demo\\..\\demo\\temp"));
    }

    [Fact]
    public void AcceptsASiblingWithASharedPrefix()
    {
        // ⚠️ 关键的"不该抛"：`C:\work\demo2` 与 `C:\work\demo` **只是字符串前缀相同**，
        //    目录上并不包含。按字符串 startsWith 判会误报——而这会拒绝一个完全合法的配置。
        PathBoundary.AssertTempRootOutsideWorkspace(Workspace, "C:\\work\\demo2");
    }

    [Fact]
    public void AcceptsADifferentVolume()
    {
        // 跨卷不属于任何包含关系。
        PathBoundary.AssertTempRootOutsideWorkspace(Workspace, "D:\\temp\\private");
    }

    [Fact]
    public void AcceptsADisjointPrivateTemp()
    {
        PathBoundary.AssertPrivateTempDisjoint([Workspace], Outside);
    }

    [Fact]
    public void RejectsWhenAWritableDirectoryContainsTheTemp()
    {
        // 方向一：可写目录包含临时目录 ⇒ 临时继承了工作区 ACE ⇒ 撤销后仍可写。
        var ex = Assert.Throws<ArgumentException>(
            () => PathBoundary.AssertPrivateTempDisjoint([Workspace], "C:\\work\\demo\\tmp"));

        Assert.Contains("must be disjoint", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsWhenTheTempContainsAWritableDirectory()
    {
        // ⚠️ 方向二（最容易被漏掉的那个）：临时目录包含可写目录 ⇒
        //    可写目录继承了临时 ACE ⇒ **它随临时权限一起被撤销**，
        //    工作区写能力被意外拿掉。
        Assert.Throws<ArgumentException>(
            () => PathBoundary.AssertPrivateTempDisjoint(["C:\\temp\\private\\ws"], "C:\\temp\\private"));
    }

    [Fact]
    public void RejectsOnTheFirstOverlappingWritableDirectory()
    {
        // 多个可写目录里有一个重叠就要抛——不能因为前面的不重叠就放过。
        Assert.Throws<ArgumentException>(
            () => PathBoundary.AssertPrivateTempDisjoint(
                ["C:\\a", Workspace, "C:\\b"],
                "C:\\work\\demo\\tmp"));
    }

    [Fact]
    public void AcceptsAnEmptyWritableList()
    {
        // 没有可写目录 ⇒ 无从重叠。
        PathBoundary.AssertPrivateTempDisjoint([], Outside);
    }

    [Fact]
    public void ContainsDirectoryRecognisesTheSameDirectory()
    {
        Assert.True(PathBoundary.ContainsDirectory(Workspace, Workspace));
        // 规范化后相等也算同一目录。
        Assert.True(PathBoundary.ContainsDirectory(Workspace, "C:\\work\\demo\\."));
    }

    [Fact]
    public void ContainsDirectoryDoesNotConfuseAStringPrefix()
    {
        // ⚠️ 本片最容易写错的一格：`demo2` 与 `demo` 只差一个字符，
        //    按字符串前缀判会得出"包含"，而目录上它们是兄弟。
        Assert.False(PathBoundary.ContainsDirectory(Workspace, "C:\\work\\demo2"));
        Assert.False(PathBoundary.ContainsDirectory(Workspace, "C:\\work\\demolition"));
    }

    [Fact]
    public void ContainsDirectoryRejectsAParent()
    {
        // 反方向：工作区在 `C:\work` 里，但 `C:\work` 不在工作区里。
        Assert.False(PathBoundary.ContainsDirectory(Workspace, "C:\\work"));
        Assert.False(PathBoundary.ContainsDirectory(Workspace, "C:\\"));
    }

    [Fact]
    public void ContainsDirectoryRejectsADifferentVolume()
    {
        // ⚠️ 跨卷时 GetRelativePath 返回绝对路径。只判"不以 .. 开头"会把
        //    "另一个盘上的任意目录"判成"在根里"。
        Assert.False(PathBoundary.ContainsDirectory(Workspace, "D:\\other"));
    }

    [Fact]
    public void RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(
            () => PathBoundary.AssertTempRootOutsideWorkspace(null!, Outside));
        Assert.Throws<ArgumentNullException>(
            () => PathBoundary.AssertTempRootOutsideWorkspace(Workspace, null!));
        Assert.Throws<ArgumentNullException>(
            () => PathBoundary.AssertPrivateTempDisjoint(null!, Outside));
        Assert.Throws<ArgumentNullException>(
            () => PathBoundary.AssertPrivateTempDisjoint([], null!));
    }
}
