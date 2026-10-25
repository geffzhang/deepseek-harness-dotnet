namespace Dsh.Session;

/// <summary>会话头的校验与快照（上游 <c>validateSessionHeader</c> / <c>validateRestoredSessionHeader</c> / <c>snapshotSessionHeader</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游九条判据里，只有四条在本仓可达。</b> 这不是漏做，是"把判据搬进类型"的必然结果
/// （与 `C113` 同一手法）：
/// </para>
/// <list type="number">
/// <item><c>seedLength</c> 必须缺席——v0 的物理字段。本仓 <see cref="SessionHeader"/>
/// 没有这个属性，写不进去。</item>
/// <item><c>version</c> 必须等于 4——<see cref="SessionHeader.Version"/> 是只读计算属性，
/// 没有 setter。</item>
/// <item><c>id</c> 必须等于会话 id——**可达**（头可以带着别人的 id 被传进来）。</item>
/// <item><c>createdAt</c> 非负安全整数——**可达**。注意上界是 <c>2^53-1</c>，
/// 不是 <see cref="long.MaxValue"/>：超界的时刻落盘后在 JS 侧已经不等于自己。</item>
/// <item><c>cwd</c> 必须是绝对路径——**可达**，且判据是 Node 的（见 <see cref="NodePaths"/>）。</item>
/// <item><c>parentSession</c> 必须是字符串——本仓是 <see cref="SessionId"/>?，类型即判据。</item>
/// <item><c>isSeeded</c> 必须是布尔——本仓是 <see cref="bool"/>。</item>
/// <item><c>origin</c> 只能是 <c>"subagent"</c>——本仓是 <see cref="SessionHeader.IsSubagentOrigin"/>，
/// 两态。</item>
/// <item><c>delegationDepth</c> 非负安全整数——**可达**。</item>
/// <item><c>agentPreset</c> 必须是字符串——本仓是 <see cref="string"/>?。</item>
/// </list>
/// <para>
/// <b><c>restored</c> 与普通校验的差别在本仓消失了。</b> 上游多出的那一条是
/// "<c>prototype</c> 必须是 <c>Object.prototype</c> 或 <c>null</c>"——它防的是"从 JSON
/// 读进来一个带自定义原型的对象，然后 <c>spread</c> 把原型擦掉"。本仓的
/// <see cref="SessionHeader"/> 是 <c>sealed record</c>，构造出来就带着正确类型，
/// 这条判据搬到 JSON 读取器（`C115`）。
/// </para>
/// </remarks>
public static class SessionHeaderRules
{
    /// <summary>校验并快照一份借来的会话头；缺席时合成一份最小的当前版本头。</summary>
    /// <param name="id">会话 id；头里的 id 必须与它相同。</param>
    /// <param name="source">借来的存储元数据；<see langword="null"/> 表示合成。</param>
    /// <returns>与调用方脱钩的头。</returns>
    /// <exception cref="InvalidOperationException">字段越界或与 <paramref name="id"/> 不符。</exception>
    /// <remarks>
    /// <b>合成的那份带 <c>createdAt = 现在</c>，而 <c>isSeeded</c> 是 <see langword="false"/>。</b>
    /// 这一点很重要：一个裸建的会话不是 fork 出来的，说它是 seeded 会让构造函数接着要求
    /// 一个继承前缀长度，而那个前缀不存在。
    /// </remarks>
    public static SessionHeader Snapshot(SessionId id, SessionHeader? source = null)
    {
        var header = source is null
            ? new SessionHeader { Id = id, CreatedAt = Now(), IsSeeded = false }
            : source with { };

        return Validate(id, header);
    }

    /// <summary>校验一份会话头，并返回与输入脱钩的副本。</summary>
    /// <param name="id">会话 id；头里的 id 必须与它相同。</param>
    /// <param name="header">待校验的头。</param>
    /// <returns>脱钩的副本。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="header"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">字段越界或与 <paramref name="id"/> 不符。</exception>
    /// <remarks>
    /// 副本用 <c>with { }</c> 而不是原样返回：头是 <c>sealed record</c>，字段全是标量与
    /// 不可变结构，浅拷贝就是完全脱钩。上游那句 <c>deepFreeze</c> 在本仓没有对应物——
    /// 记录本身就是只读的。
    /// </remarks>
    public static SessionHeader Validate(SessionId id, SessionHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        if (!header.Id.Equals(id))
        {
            throw new InvalidOperationException(
                $"session header id \"{header.Id}\" does not match session id \"{id}\"");
        }

        if (header.CreatedAt < 0 || header.CreatedAt > SessionPositions.MaxSafeInteger)
        {
            throw new InvalidOperationException(
                "session header createdAt must be a non-negative safe integer");
        }

        if (header.Cwd is not null && !NodePaths.IsAbsolute(header.Cwd))
        {
            throw new InvalidOperationException(
                $"session header cwd must be an absolute path, got \"{header.Cwd}\"");
        }

        if (header.DelegationDepth is { } depth
            && (depth < 0 || depth > SessionPositions.MaxSafeInteger))
        {
            throw new InvalidOperationException(
                "session header delegationDepth must be a non-negative safe integer");
        }

        return header with { };
    }

    /// <summary>当前时刻的 Unix 毫秒；合成头用。</summary>
    internal static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
