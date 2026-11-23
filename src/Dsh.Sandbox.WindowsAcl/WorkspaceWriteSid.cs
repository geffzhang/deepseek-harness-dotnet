namespace Dsh.Sandbox.WindowsAcl;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// 每个工作区的写身份 SID 的确定性推导（上游 <c>sandbox-windows-acl/src/workspace-sid.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这套推导存在的理由是"同一工作区跨会话拿到同一身份"。</b> 上游注释：
/// *"Every confined execution of the same workspace — across sessions, server restarts, and calls —
/// carries the SAME write SID, so the workspace-root ACE materializes once per workspace per machine …
/// instead of once per session."*
/// </para>
/// <para>
/// <b>⚠️ 换成随机 SID 会让每会话都重新传播整棵树的 ACL。</b> 那不是"慢一点"：
/// 一个有几千个文件的工作区，每次会话都要遍历改一遍 DACL，而**这是可观察的行为差异**，
/// 不只是性能。所以确定性是功能，不是优化。
/// </para>
/// <para>
/// <b>⚠️ 输入必须是规范化后的路径。</b> 上游注释：*"canonicalization converges case/alias spellings,
/// so two spellings of one workspace derive one SID; an as-spelled fallback path would mint a second
/// identity for the same directory"*。**本类不做规范化**——它按给定字符串算；
/// 规范化是调用方（沙箱策略的 `resolveWorkspaceRoot`）的职责。
/// </para>
/// </remarks>
public static class WorkspaceWriteSid
{
    /// <summary>子权限的数量上限（上游用 <c>2**30 - 1</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 30 位而不是 32 位。</b> 上游注释：*"subauthorities 30-bit, matching the workspace-capability
    /// shape the token and ACE layers carry"*。**这是与 ACE 层的形状约定**——换成 32 位会让
    /// 生成的 SID 落在 ACE 层不认识的范围里。
    /// </remarks>
    public const uint SubauthorityModulus = (1u << 30) - 1u;

    /// <summary>
    /// 推导工作区的写 SID（SDDL 字符串形式，形如 <c>S-1-4-x-y</c>）。
    /// </summary>
    /// <param name="workspaceRoot">规范化后的工作区路径。</param>
    /// <returns>SID 的 SDDL 形式。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 两个子权限都来自 sha256 前 8 字节的两个 <c>uint32</c>，各自取模后 +1。</b>
    /// <c>+1</c> 保证结果非零——SID 里的 0 有特殊含义（表示"空/无"），一个恰好算出 0 的
    /// 子权限会被解读成缺省值。取模让结果落在 30 位内。
    /// </para>
    /// <para>
    /// <b>⚠️ SID 字符串本身不是秘密。</b> 上游注释：*"the SID's power is defined solely by the ACEs
    /// that name it … the SID string itself is not a secret"*。所以用非密钥的 sha256 即可，
    /// 不必加盐——**它的作用是"同一个路径映射到同一个字符串"，不是"别人猜不到"**。
    /// 真正的权限来自 ACL 里那些指名它的 ACE。
    /// </para>
    /// </remarks>
    public static string Derive(string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(workspaceRoot);

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(workspaceRoot));
        var first = Subauthority(digest, 0);
        var second = Subauthority(digest, 4);
        return $"S-1-4-{first}-{second}";
    }

    /// <summary>
    /// 推导一个私有临时目录的写 SID（形如 <c>S-1-4-x-y-1</c>）。
    /// </summary>
    /// <param name="tempDir">临时目录的绝对路径。</param>
    /// <returns>SID 的 SDDL 形式。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 多一个固定的第三子权限 <c>1</c>，用来做"域分隔"。</b> 上游注释：
    /// *"a fixed third subauthority domain-separates the result from every two-subauthority
    /// workspace SID"*。没有它，一个临时目录的 SID 可能与某个工作区的 SID **撞上同形**
    /// （都是 <c>S-1-4-x-y</c>），那时 ACL 里无法区分两种能力。
    /// </para>
    /// <para>
    /// <b>⚠️ 哈希输入加了 <c>"temp\0"</c> 前缀。</b> 这是第二层域分隔：即使某个临时目录路径
    /// 恰好等于某个工作区路径，两者的 sha256 输入也不同
    /// （<c>"temp\0" + path</c> vs <c>path</c>），算出的子权限不会相同。
    /// **两层分隔都要有**——第三子权限管"形状不像"，前缀管"内容不同"。
    /// </para>
    /// <para>
    /// <b>⚠️ 为什么临时目录要用独立身份而不是共用工作区身份。</b> 上游注释：
    /// *"sharing the workspace identity with temp would let sibling sessions write one another's
    /// temp trees"*。共用会让"兄弟会话能写彼此的临时目录"，而那正是临时目录要隔离的东西。
    /// </para>
    /// </remarks>
    public static string DeriveTemp(string tempDir)
    {
        ArgumentNullException.ThrowIfNull(tempDir);

        // ⚠️ `\0` 是分隔符：它不可能出现在路径里，所以 "temp\0" + path 与 path 永不相等。
        var payload = Encoding.UTF8.GetBytes("temp\0" + tempDir);
        var digest = SHA256.HashData(payload);
        var first = Subauthority(digest, 0);
        var second = Subauthority(digest, 4);
        return $"S-1-4-{first}-{second}-1";
    }

    /// <summary>从摘要的指定偏移取一个小端 <c>uint32</c>，映射到 30 位非零子权限。</summary>
    /// <param name="digest">sha256 摘要（32 字节）。</param>
    /// <param name="offset">字节偏移（0 或 4）。</param>
    /// <returns>落在 <c>[1, 2^30-1]</c> 的子权限值。</returns>
    /// <remarks>
    /// <b>⚠️ 读的是**小端**序。</b> 上游用 <c>digest.readUInt32LE</c>。这不是可自由选择的——
    /// 换成大端会给同一个路径算出**不同的 SID**，于是本仓的 SID 与上游对不上，
    /// 而那种不一致只有在同一台机器上两边都跑时才会暴露。
    /// </remarks>
    private static uint Subauthority(byte[] digest, int offset)
    {
        var raw = (uint)(digest[offset]
            | (digest[offset + 1] << 8)
            | (digest[offset + 2] << 16)
            | (digest[offset + 3] << 24));
        return (raw % SubauthorityModulus) + 1u;
    }
}
