namespace Dsh.Session;

/// <summary>一条已提交的插件记录：带 <c>ignorable</c> 标记、类型在 <c>plugin:</c> 命名空间下的事件。</summary>
/// <param name="Type">记录类型名（例如 <c>plugin:acme/state</c>）。</param>
/// <param name="Seq">它进日志时的序号。</param>
/// <param name="Time">它进日志时的时刻。</param>
/// <param name="Data">插件自有的载荷，核心不解释它的形状。</param>
/// <remarks>
/// <b>它不是 <see cref="UnknownSessionEvent"/>。</b> 后者装的是"进了上游
/// <c>SessionEventMap</c>、而本仓没有对应子类"的那一批（例如 <c>llm/retry</c>）；
/// 插件记录是**另一套**命名空间：类型必须以 <c>plugin:</c> 开头，不进已发布的事件 schema，
/// 认不出它的读一方按 <see cref="SessionEvent.Ignorable"/> 跳过并保留。
/// </remarks>
public sealed record PluginRecord(string Type, SessionSeq Seq, long Time, object? Data);

/// <summary>插件记录的类型文法、写入与读回（上游 <c>PLUGIN_RECORD_TYPE</c> / <c>appendPluginRecord</c> / <c>pluginRecordOf</c>）。</summary>
/// <remarks>
/// <para>
/// 文法：<c>plugin:</c> 后面跟若干以 <c>/</c> 分段的名字，每段只含小写字母、数字、
/// <c>.</c>、<c>_</c>、<c>-</c>，且**以字母或数字开头**。于是
/// <c>plugin:acme/state</c> 合法，<c>plugin:Acme</c>、<c>plugin:acme//state</c>、
/// <c>plugin:-x</c> 都不合法。
/// </para>
/// <para>
/// <b>手写扫描而不是正则。</b> 上游用正则，本仓用一遍扫描：文法只有"前缀 + 分段"两层，
/// 而正则在本仓要多一份源生成器配置，还要在 AOT 下确认 <c>GeneratedRegex</c> 的裁剪行为。
/// 逐字符扫描既不用配置也不用确认，代价是二十行。
/// </para>
/// <para>
/// <b>写入方只该是实验性包。</b> 上游有一条校验门（<c>verify-plugin-record-callers</c>）
/// 拒绝 <c>packages/experimental/</c> 之外的生产调用者。本仓没有对应机制：
/// 生产代码里出现 <see cref="Append"/> 需要靠评审挡，这条记进技术债。
/// </para>
/// </remarks>
public static class PluginRecords
{
    private const string Prefix = "plugin:";

    /// <summary>一个类型名是否遵循插件记录文法。</summary>
    /// <param name="type">事件类型名。</param>
    /// <returns>是否是一条插件记录的类型。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> 为 <see langword="null"/>。</exception>
    public static bool IsPluginRecordType(string type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (!type.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var index = Prefix.Length;
        if (index >= type.Length)
        {
            return false;
        }

        while (true)
        {
            if (!IsSegmentStart(type[index]))
            {
                return false;
            }

            index++;
            while (index < type.Length && type[index] != '/')
            {
                if (!IsSegmentBody(type[index]))
                {
                    return false;
                }

                index++;
            }

            if (index >= type.Length)
            {
                return true;
            }

            // 跳过 '/'；下一轮必须是一个新的段首，于是尾随 '/' 与空段都被拒。
            index++;
            if (index >= type.Length)
            {
                return false;
            }
        }
    }

    /// <summary>追加一条实验性插件记录。</summary>
    /// <param name="session">接收这条记录的会话。</param>
    /// <param name="type">记录类型名，须遵循插件记录文法。</param>
    /// <param name="data">载荷，在进日志之前快照。</param>
    /// <returns>已提交记录的序号。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 类型不在文法内，或这次调用重入了另一次 append 的发布边界；被拒的记录不改变日志。
    /// </exception>
    /// <remarks>
    /// 记录与普通事件的差别只在两点：带 <see cref="SessionEvent.Ignorable"/> 标记，
    /// 且**不进**模型可见的表面（它不是 <see cref="SurfaceSessionEvent"/>，没有表面操作可写）。
    /// </remarks>
    public static SessionSeq Append(Session session, string type, object? data)
    {
        ArgumentNullException.ThrowIfNull(session);

        return session.AppendRecord(type, data);
    }

    /// <summary>把一条已提交的事件读成插件记录。</summary>
    /// <param name="evt">任何已提交的会话事件，活的或恢复来的。</param>
    /// <returns>记录；这条事件不是"带标记且类型在文法内"时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    public static PluginRecord? Of(SessionEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        if (!evt.Ignorable || !IsPluginRecordType(evt.Type))
        {
            return null;
        }

        return new PluginRecord(evt.Type, evt.Seq, evt.Time, (evt as UnknownSessionEvent)?.Data);
    }

    /// <summary>段首：小写字母或数字。</summary>
    private static bool IsSegmentStart(char value) => value is >= 'a' and <= 'z' or >= '0' and <= '9';

    /// <summary>段体：段首字符再加 <c>.</c>、<c>_</c>、<c>-</c>。</summary>
    private static bool IsSegmentBody(char value) => IsSegmentStart(value) || value is '.' or '_' or '-';
}
