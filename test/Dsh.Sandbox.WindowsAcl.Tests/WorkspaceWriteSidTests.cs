namespace Dsh.Sandbox.WindowsAcl.Tests;

using Dsh.Sandbox.WindowsAcl;

/// <summary>
/// 写身份 SID 推导的判据（上游 <c>sandbox-windows-acl/src/workspace-sid.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组要钉的是"同一路径永远同一 SID"这个承诺。</b> 上游注释：
/// *"Every confined execution of the same workspace … carries the SAME write SID"*。
/// 破坏它的后果不是"慢"——是**每会话都重新传播整棵树的 ACL**，而那是可观察的行为差异。
/// </para>
/// </remarks>
public sealed class WorkspaceWriteSidTests
{
    private const string Workspace = "C:\\work\\demo";
    private const string Temp = "C:\\temp\\x";

    [Fact]
    public void DerivesAStableSidFromThePath()
    {
        // ⚠️ 钉**具体值**（不是"两次结果相同"）。
        //    只断言自反性的话，把 sha256 换成随便一个哈希它也过——
        //    而那会让本仓的 SID 与上游对不上，只在同机双跑时才暴露。
        Assert.Equal("S-1-4-105015370-174601073", WorkspaceWriteSid.Derive(Workspace));
    }

    [Fact]
    public void DerivesATempSidWithTheExtraSubauthority()
    {
        Assert.Equal("S-1-4-107972737-452061204-1", WorkspaceWriteSid.DeriveTemp(Temp));
    }

    [Fact]
    public void IsDeterministicAcrossCalls()
    {
        // 与上一格互补：也钉"同一输入同一输出"这个直接性质。
        Assert.Equal(WorkspaceWriteSid.Derive(Workspace), WorkspaceWriteSid.Derive(Workspace));
        Assert.Equal(WorkspaceWriteSid.DeriveTemp(Temp), WorkspaceWriteSid.DeriveTemp(Temp));
    }

    [Fact]
    public void DifferentWorkspacesGetDifferentSids()
    {
        var a = WorkspaceWriteSid.Derive("C:\\work\\a");
        var b = WorkspaceWriteSid.Derive("C:\\work\\b");

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void CaseDifferencesAreNotNormalizedHere()
    {
        // ⚠️ 这是**刻意的**：上游把规范化交给调用方（`realpathSync.native`）。
        //    本类按给定字符串算，所以大小写不同 ⇒ 不同 SID。
        //    这一格钉的是"本类不做规范化"这个边界——若哪天有人给它加了 ToLower，
        //    它会红，而那正是需要重新审视的时候（可能与上游的规范化时机打架）。
        Assert.NotEqual(
            WorkspaceWriteSid.Derive("C:\\work\\demo"),
            WorkspaceWriteSid.Derive("c:\\work\\demo"));
    }

    [Fact]
    public void TempSidCarriesAFixedThirdSubauthority()
    {
        // ⚠️ 第三子权限固定为 1，做"域分隔"：让临时 SID 与任何两子权限的工作区 SID 形状不同。
        Assert.EndsWith("-1", WorkspaceWriteSid.DeriveTemp(Temp), StringComparison.Ordinal);
        // 工作区 SID 恰好四个破折号（S-1-4-x-y）。
        Assert.Equal(4, WorkspaceWriteSid.Derive(Workspace).Count(c => c == '-'));
        // 临时 SID 五个（S-1-4-x-y-1）。
        Assert.Equal(5, WorkspaceWriteSid.DeriveTemp(Temp).Count(c => c == '-'));
    }

    [Fact]
    public void ATempPathThatEqualsAWorkspacePathStillGetsADifferentSid()
    {
        // ⚠️ 本片最要紧的一格：**两层域分隔都要生效**。
        //    即使临时目录路径恰好等于某工作区路径，两者的 SID 也必须不同——
        //    否则 ACL 里无法区分"长期写权限"与"可撤销临时权限"，撤销会误伤。
        var asWorkspace = WorkspaceWriteSid.Derive(Workspace);
        var asTemp = WorkspaceWriteSid.DeriveTemp(Workspace);

        Assert.NotEqual(asWorkspace, asTemp);
        // 形状也不同（五个破折号 vs 四个）。
        Assert.Equal(5, asTemp.Count(c => c == '-'));
    }

    [Fact]
    public void EverySubauthorityIsNonZeroAndWithinThirtyBits()
    {
        // ⚠️ 子权限必须落在 [1, 2^30-1]。0 会被解读成"空/无"（SID 里的 0 有特殊含义），
        //    而超过 30 位会让它超出 ACE 层认识的形状。
        foreach (var path in new[] { Workspace, Temp, "C:\\a", "D:\\b\\c", "/" })
        {
            foreach (var sid in new[] { WorkspaceWriteSid.Derive(path), WorkspaceWriteSid.DeriveTemp(path) })
            {
                var parts = sid.Split('-');
                // S-1-4-x-y 或 S-1-4-x-y-1
                Assert.True(parts.Length is 5 or 6, $"unexpected SID shape: {sid}");
                foreach (var value in parts.Skip(3).Take(2))
                {
                    var parsed = uint.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                    Assert.True(parsed >= 1, $"subauthority must be non-zero in {sid}");
                    Assert.True(parsed <= WorkspaceWriteSid.SubauthorityModulus,
                        $"subauthority must fit 30 bits in {sid}");
                }
            }
        }
    }

    [Fact]
    public void RejectsANullPath()
    {
        Assert.Throws<ArgumentNullException>(() => WorkspaceWriteSid.Derive(null!));
        Assert.Throws<ArgumentNullException>(() => WorkspaceWriteSid.DeriveTemp(null!));
    }

    [Fact]
    public void AnEmptyPathStillProducesAWellFormedSid()
    {
        // 空路径不是"合法工作区"，但推导本身不该崩——校验是调用方的职责。
        var sid = WorkspaceWriteSid.Derive(string.Empty);

        Assert.StartsWith("S-1-4-", sid, StringComparison.Ordinal);
        Assert.Equal(4, sid.Count(c => c == '-'));
    }
}
