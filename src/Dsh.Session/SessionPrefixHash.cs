namespace Dsh.Session;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// <c>C026</c>：算 dsh 日志前缀的哈希，给 <c>Dsh.Agent.Maf.SessionCacheKey</c>
/// 当 <c>PrefixHash</c> 用。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **上游 <c>prefixHash</c> 零命中**（指的是上游 TS 仓里没有这个符号；本仓
/// <c>Dsh.Agent.Maf</c> 里同名的 <c>prefixHash</c> 是 JSON 字段名字符串，不是重复实现）：
/// dsh 参照仓里没有这个名字，
/// 也没有直接对应的缓存键实现；它是本仓 <c>C026.decision</c> 的设计概念
/// （「dsh 日志前缀哈希 ＋ MAF 包版本 ＋ schema 版本」）。
/// 本类型按该决策落地，不假装逐字复刻一个读不到的上游实现。
/// </para>
/// <para>
/// ⚠️ **输入是宿主给的日志行文本**：`SessionCacheKey.cs` 的注释写明
/// 「<c>prefixHash</c> 由 <c>Dsh.Session</c> 侧算好后传入」，而外壳刻意
/// 不引用 <c>Dsh.Session</c>。本片只落「文本 → 哈希」这一段，
/// **不自动接线到 <c>SessionCacheKey</c>**（接线属宿主职责，按 §356
/// 「接线前先数输入」不硬接）。
/// </para>
/// <para>
/// ⚠️ **行界也是输入的一部分**：每行后写一个 <c>\n</c> 分隔符，
/// 于是 <c>["ab","c"]</c> 与 <c>["a","bc"]</c> 不会撞；
/// 顺序、追加、改写、迁移任一变化都会换哈希 ——
/// 这正是「前缀被改写即丢弃重建、不做尽力合并」的可机检后果。
/// </para>
/// <para>
/// 形状沿用本仓 <c>AtomicFile.cs</c> 的 <c>SHA256</c> ＋
/// <c>Convert.ToHexStringLower(...)[..16]</c>，不引入新依赖。
/// </para>
/// </remarks>
public static class SessionPrefixHash
{
    private static readonly byte[] LineSeparator = [(byte)'\n'];

    /// <summary>把日志前缀逐行折成稳定的 16 位十六进制摘要。</summary>
    /// <param name="logLines">日志前缀的逐行文本，按落盘顺序。</param>
    public static string Compute(IReadOnlyList<string> logLines)
    {
        ArgumentNullException.ThrowIfNull(logLines);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var line in logLines)
        {
            ArgumentNullException.ThrowIfNull(line);
            hash.AppendData(Encoding.UTF8.GetBytes(line));
            hash.AppendData(LineSeparator);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }
}
