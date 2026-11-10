namespace Dsh.Session.Tests;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// §357 —— <c>C026</c> 日志前缀哈希计算函数的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：`PrefixHash` 此前只作为 <c>SessionCacheKey</c> 的**字段**出现
/// （`SessionCacheKeyTests` / `CachedSessionCreationTests` 全用固定字符串
/// <c>"p1"</c> / <c>"p2-forked"</c> 手填），`src/` 里没有任何计算函数，
/// `Dsh.Session` 里也没有哈希等价物。本片第一次落生产侧计算。
/// </para>
/// <para>
/// ⚠️ 上游参照仓 <c>prefixHash</c> **零命中**，按 <c>C026.decision</c> 本仓语义
/// 落码；期望值用**独立 oracle**（测试里另算一次 SHA256），
/// 不抄被测实现的输出。
/// </para>
/// <para>
/// ⚠️ 三条按观察点拆开：T1 只钉算法形状（单行、独立 oracle、长度、十六进制）、
/// T2 只钉追加一行必须换哈希（前缀改写失效）、
/// T3 只钉行顺序参与摘要；每条配正对照。
/// </para>
/// </remarks>
public sealed class SessionPrefixHashTests
{
    private static string Oracle(params string[] lines)
    {
        var text = lines.Length == 0 ? string.Empty : string.Join("\n", lines) + "\n";
        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    [Fact]
    public void AStablePrefixYieldsTheDocumentedDigestShape()
    {
        var digest = SessionPrefixHash.Compute(["line-0"]);

        // 本条**只钉**算法形状：逐字等于独立 oracle，不是被测实现自己说了算。
        Assert.Equal(Oracle("line-0"), digest);
        Assert.Equal(16, digest.Length);
        Assert.All(digest, character =>
            Assert.Contains(character, "0123456789abcdef"));

        // 正对照：换一行文本，oracle 与实现一起变（不是恒定值蒙混过关）。
        Assert.Equal(Oracle("line-1"), SessionPrefixHash.Compute(["line-1"]));
        Assert.NotEqual(digest, SessionPrefixHash.Compute(["line-1"]));
    }

    [Fact]
    public void AnAppendedLineChangesTheDigest()
    {
        var shortPrefix = SessionPrefixHash.Compute(["a"]);
        var grownPrefix = SessionPrefixHash.Compute(["a", "b"]);

        // 本条**只钉**前缀改写失效：追加一行后必须换 key（不做尽力合并）。
        Assert.NotEqual(shortPrefix, grownPrefix);

        // 正对照：同一份前缀重算仍逐字相等（两次都真算了）。
        Assert.Equal(shortPrefix, SessionPrefixHash.Compute(["a"]));
    }

    [Fact]
    public void LineOrderIsPartOfTheDigest()
    {
        var forward = SessionPrefixHash.Compute(["a", "b"]);
        var reversed = SessionPrefixHash.Compute(["b", "a"]);

        // 本条**只钉**位置：同一批行换个顺序就是不同的日志前缀。
        Assert.NotEqual(forward, reversed);

        // 正对照：两条都真算了（不是一条空、一条非空造成的假不等）。
        Assert.False(string.IsNullOrEmpty(forward));
        Assert.False(string.IsNullOrEmpty(reversed));
    }
}
