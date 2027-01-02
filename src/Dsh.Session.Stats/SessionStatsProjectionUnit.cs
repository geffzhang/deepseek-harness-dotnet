namespace Dsh.Session.Stats;

using System.Text.Json.Nodes;

using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>sessionStats</c> 投影单元：把步边界、流内嵌流、工具配对与装配助手消息折成
/// 全日志计数与墙钟（上游 <c>sessionStatsProjectionDefinition</c>，<c>stateVersion: 1</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>视图是状态的严格子集。</b> 上游 <c>wire</c> 只交出八格合计；<c>lastTurn</c>、<c>openStep</c>
/// 与 <c>pendingCalls</c> 是宿主内部字段，只活在本单元的状态与检查点里，客户端从投影快照
/// 读不到它们。
/// </para>
/// <para>
/// <b>没有状态时按空状态折。</b> 上游 <c>init()</c> 的产物是折叠起点；本仓 <see cref="Init"/>
/// 交出同一棵树。直接喂 <c>null</c> 给 <see cref="Apply"/> 时按空状态处理，
/// 而无关事件仍然把那个 <c>null</c> 原样返回（引用不变）。
/// </para>
/// </remarks>
public sealed class SessionStatsProjectionUnit : ProjectionUnit
{
    /// <summary>投影键（上游 <c>key: 'sessionStats'</c>）。</summary>
    public const string ProjectionKey = "sessionStats";

    /// <summary>上游 <c>stateVersion: 1</c>；序列化或折叠语义一变就要加一。</summary>
    public const int ProjectionStateVersion = 1;

    /// <summary>唯一实例；注册表按引用去重，两个调用方拿到的是同一个单元。</summary>
    public static SessionStatsProjectionUnit Instance { get; } = new();

    private SessionStatsProjectionUnit()
    {
    }

    /// <inheritdoc />
    public override string Key => ProjectionKey;

    /// <inheritdoc />
    public override IConfigSchema StateSchema => SessionStatsStateSchema.Instance;

    /// <inheritdoc />
    public override int StateVersion => ProjectionStateVersion;

    /// <summary>客户端视图＝状态里的八格合计（上游 <c>wire.view</c>）。</summary>
    public override ProjectionWire Wire { get; } = new(
        SessionStatsViewSchema.Instance,
        static state => SessionStatsStateCodec.View(state));

    /// <inheritdoc />
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        SessionStatsStateCodec.ToJson(SessionStatsState.Empty);

    /// <inheritdoc />
    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);

        var current = state is null ? SessionStatsState.Empty : SessionStatsStateCodec.FromJson(state);
        var next = SessionStatsFold.Apply(current, sessionEvent);
        return ReferenceEquals(next, current) ? state : SessionStatsStateCodec.ToJson(next);
    }
}
