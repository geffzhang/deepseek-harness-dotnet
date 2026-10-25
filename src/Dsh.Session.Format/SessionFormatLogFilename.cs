namespace Dsh.Session.Format;

using System.Globalization;
using System.Text.RegularExpressions;
using Dsh.Cosmokit;

/// <summary>按世代寻址的原始 JSONL 日志文件名（上游 <c>filename.ts</c>）。</summary>
/// <remarks>
/// <para>
/// 版本 0 保留历史名字 <c>session.jsonl</c>；之后每一代都带一个**小写数字**的
/// <c>.vN</c> 段落。这条规则之所以要单独成一个类型，是因为它同时出现在写入方
/// （决定新文件叫什么）与恢复方（决定目录里哪些文件算日志），两处一旦不一致，
/// 症状是"刚写下的会话下次打开就没了"。
/// </para>
/// <para>
/// <b>不是规范名的那些必须被拒，而不是被猜。</b> <c>session.v0.jsonl</c>、<c>session.v01.jsonl</c>、
/// <c>session.V1.jsonl</c>、<c>session.v1.backup.jsonl</c>、<c>session.migration.deadbeef.tmp.jsonl</c>、
/// <c>session.v1.jsonl.zstd</c> 全都不是——它们分别代表"把第 0 代写成带段落的名字"、
/// "前导零"、"大小写不同"、"备份"、"迁移中间态"、"压缩后缀"。猜错一个，
/// 读取方就会把一份**半成品**当成正式日志读进来。
/// </para>
/// </remarks>
public static partial class SessionFormatLogFilename
{
    /// <summary>某一代的规范日志文件名。</summary>
    /// <param name="version">非负安全整数版本号。</param>
    /// <returns>不含任何压缩后缀的规范文件名。</returns>
    /// <exception cref="SessionFormatException">版本号不是非负安全整数。</exception>
    public static string For(long version)
    {
        var generation = SessionFormatJson.Count(
            SessionJsonNumber.Of(version),
            "Session log generation version");
        return generation == 0 ? "session.jsonl" : $"session.v{generation.ToString(CultureInfo.InvariantCulture)}.jsonl";
    }

    /// <summary>从规范日志文件名读回世代版本号。</summary>
    /// <param name="filename">会话目录或归档里的一个基名。</param>
    /// <returns>版本号；名字不规范时为空。</returns>
    /// <remarks>
    /// <b>数字按 JS 的 <c>Number(...)</c> 解析，不按 <see cref="long"/>。</b>
    /// <c>session.v9007199254740992.jsonl</c> 有 16 位数字，<see cref="long"/> 装得下，
    /// 但 JS 的 <c>Number</c> 拿到的是 2<sup>53</sup>，而 <c>Number.isSafeInteger</c> 为假。
    /// 上游正是靠这个把"超出了可寻址范围"的世代名判成不规范，本仓照做。
    /// </remarks>
    public static Optional<long> Parse(string filename)
    {
        ArgumentNullException.ThrowIfNull(filename);
        var match = Canonical().Match(filename);
        if (!match.Success)
        {
            return Optional<long>.Unset;
        }

        var digits = match.Groups[1];
        if (!digits.Success)
        {
            return Optional<long>.Of(0);
        }

        if (!double.TryParse(digits.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            || !double.IsFinite(version)
            || version > SessionFormatJson.MaxSafeInteger)
        {
            return Optional<long>.Unset;
        }

        return Optional<long>.Of((long)version);
    }

    /// <remarks>
    /// <c>\A…\z</c> 而不是 <c>^…$</c>：.NET 的 <c>$</c> 默认允许**末尾一个换行**，
    /// 于是 <c>"session.jsonl\n"</c> 会被判成规范名，而 JS 的 <c>$</c>（无 <c>m</c> 标志）
    /// 不接受它。这种差别只会在"文件名里混进了换行"时暴露，而那正是我们最不想
    /// 当成正常输入的情况。
    /// </remarks>
    [GeneratedRegex(@"\Asession(?:\.v([1-9][0-9]*))?\.jsonl\z", RegexOptions.CultureInvariant)]
    private static partial Regex Canonical();
}
