namespace Dsh.SessionQuery;

using Dsh.Session;

/// <summary>一条逻辑会话记录（上游 <c>session-query/src/types.ts</c> 的 <c>SessionRecord</c>）。</summary>
/// <remarks>
/// <b>⚠️ 它不是会话本身，是"会话在某个时刻的可见性快照"。</b> 上游注释说得很清楚：
/// <c>live</c> 表示"当前在 <c>ctx.sessions</c> 里"，<c>persisted</c> 表示"持久化后端列出了它"。
/// 两者可以同时为真、也可以都假（一个刚创建但还没落盘的会话）。**过滤要能按这个区分**。
/// </remarks>
public interface SessionRecord
{
    /// <summary>会话头（id、创建时刻、工作目录、父会话）。</summary>
    SessionHeader Header { get; }

    /// <summary>这个 id 当前是否存在于活动会话集合里。</summary>
    bool Live { get; }

    /// <summary>持久化后端当前是否列出了这个 id。</summary>
    bool Persisted { get; }
}

/// <summary>来源可用性（上游 <c>SessionAvailability</c>）。</summary>
public enum SessionAvailability
{
    /// <summary>当前活着。</summary>
    Live,

    /// <summary>只在磁盘上。</summary>
    Persisted,
}

/// <summary>闭区间（上游 <c>SessionResultRange</c>）。</summary>
/// <param name="From">含下界；<see langword="null"/> 表示无下界。</param>
/// <param name="To">含上界；<see langword="null"/> 表示无上界。</param>
public readonly record struct SessionResultRange(long? From = null, long? To = null);

/// <summary>一个逻辑会话条件（上游 <c>SessionResultFilter</c> 的 union）。</summary>
/// <remarks>
/// <b>⚠️ 每个条件里的值是 OR，条件之间是 AND。</b> 见 <see cref="SessionFilters"/> 的说明。
/// </remarks>
public abstract record SessionResultFilter
{
    /// <summary>条件的线上判别标签。</summary>
    public abstract string Kind { get; }
}

/// <summary>按会话 id 过滤。</summary>
/// <param name="Values">接受的 id 集合（OR）。</param>
public sealed record SessionIdFilter(IReadOnlyList<SessionId> Values) : SessionResultFilter
{
    /// <inheritdoc />
    public override string Kind => "id";
}

/// <summary>按工作目录过滤。</summary>
/// <param name="Values">接受的工作目录集合（OR）；<see langword="null"/> 表示"没有工作目录"。</param>
public sealed record SessionCwdFilter(IReadOnlyList<string?> Values) : SessionResultFilter
{
    /// <inheritdoc />
    public override string Kind => "cwd";
}

/// <summary>按创建时刻过滤。</summary>
/// <param name="Range">闭区间。</param>
public sealed record SessionCreatedAtFilter(SessionResultRange Range) : SessionResultFilter
{
    /// <inheritdoc />
    public override string Kind => "created-at";
}

/// <summary>按父会话过滤。</summary>
/// <param name="Values">接受的父会话集合（OR）；<see langword="null"/> 表示"没有父会话"。</param>
public sealed record SessionParentFilter(IReadOnlyList<SessionId?> Values) : SessionResultFilter
{
    /// <inheritdoc />
    public override string Kind => "parent";
}

/// <summary>按来源可用性过滤。</summary>
/// <param name="Values">接受的可用性集合（OR）。</param>
public sealed record SessionAvailabilityFilter(IReadOnlyList<SessionAvailability> Values) : SessionResultFilter
{
    /// <inheritdoc />
    public override string Kind => "availability";
}

/// <summary>一份可搜索的语义文档（上游 <c>SessionEventSearchDocument</c>）。</summary>
/// <remarks>
/// <b>⚠️ 它是"从事件派生出来的文本"，不是事件本身。</b> 过滤只看它——所以文本过滤
/// 匹配的是**派生后的正文**，而不是原始事件里某个字段。
/// </remarks>
public interface SessionEventSearchDocument
{
    /// <summary>事件序号。</summary>
    long Seq { get; }

    /// <summary>事件时刻（非负安全整数 Unix 毫秒）。</summary>
    long Timestamp { get; }

    /// <summary>事件类型标签。</summary>
    string EventType { get; }

    /// <summary>事件在表面上的状态。</summary>
    SessionEventSurface Surface { get; }

    /// <summary>用于文本匹配的正文。</summary>
    string Text { get; }
}

/// <summary>事件在表面上的状态（上游 <c>SessionEventSurface</c>）。</summary>
public enum SessionEventSurface
{
    /// <summary>当前可见。</summary>
    Current,

    /// <summary>被压缩遮蔽。</summary>
    Shadowed,

    /// <summary>只在日志里，不在表面。</summary>
    LogOnly,
}

/// <summary>一个事件条件（上游 <c>SessionEventResultFilter</c> 的 union）。</summary>
public abstract record SessionEventResultFilter
{
    /// <summary>条件的线上判别标签。</summary>
    public abstract string Kind { get; }
}

/// <summary>按事件序号过滤。</summary>
/// <param name="Range">闭区间。</param>
public sealed record SessionSeqFilter(SessionResultRange Range) : SessionEventResultFilter
{
    /// <inheritdoc />
    public override string Kind => "seq";
}

/// <summary>按事件时刻过滤。</summary>
/// <param name="Range">闭区间。</param>
public sealed record SessionTimeFilter(SessionResultRange Range) : SessionEventResultFilter
{
    /// <inheritdoc />
    public override string Kind => "time";
}

/// <summary>按事件类型过滤。</summary>
/// <param name="Values">接受的事件类型集合（OR）。</param>
public sealed record SessionEventTypeFilter(IReadOnlyList<string> Values) : SessionEventResultFilter
{
    /// <inheritdoc />
    public override string Kind => "type";
}

/// <summary>按表面状态过滤。</summary>
/// <param name="Values">接受的状态集合（OR）。</param>
public sealed record SessionSurfaceFilter(IReadOnlyList<SessionEventSurface> Values) : SessionEventResultFilter
{
    /// <inheritdoc />
    public override string Kind => "surface";
}

/// <summary>按字面文本过滤（大小写不敏感、空白宽松）。</summary>
/// <param name="Text">字面文本。</param>
public sealed record SessionTextFilter(string Text) : SessionEventResultFilter
{
    /// <inheritdoc />
    public override string Kind => "text";
}
