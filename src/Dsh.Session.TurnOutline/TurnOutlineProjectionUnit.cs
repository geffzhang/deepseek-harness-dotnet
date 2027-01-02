namespace Dsh.Session.TurnOutline;

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>turnOutline</c> 投影单元：把回合边界、首条人类提示与最终助手回复折成全日志的
/// 回合纲目（上游 <c>turnOutlineProjectionDefinition</c>，<c>stateVersion: 2</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>视图只交出 <c>turns</c> 数组。</b> <c>draft</c> 是宿主内部字段，只活在状态与检查点里。
/// </para>
/// <para>
/// <b>草稿变化时视图必须复用同一份原始视图引用。</b> 上游 <c>apply</c> 在只改草稿时复用
/// <c>turns</c> 数组引用，<c>view: state =&gt; state.turns</c> 于是给出同一引用、活驱动的
/// 引用闸门把通知压掉（每回合至多三次推送）。本仓状态是 JSON 树，每次 <see cref="Apply"/>
/// 都重建一棵新树；为了保住视图引用，只改草稿的转移把<b>上一个状态的视图节点</b>记到新状态
/// 根上（弱表），于是它不会因为树新建而换身份。
/// </para>
/// <para>
/// <b>没有状态时按空状态折。</b> 无关事件把那个 <see langword="null"/> 原样返回（引用不变）。
/// </para>
/// </remarks>
public sealed class TurnOutlineProjectionUnit : ProjectionUnit
{
    /// <summary>投影键（上游 <c>key: 'turnOutline'</c>）。</summary>
    public const string ProjectionKey = "turnOutline";

    /// <summary>上游 <c>stateVersion: 2</c>；序列化或折叠语义一变就要加一。</summary>
    public const int ProjectionStateVersion = 2;

    /// <summary>唯一实例；注册表按引用去重，两个调用方拿到的是同一个单元。</summary>
    public static TurnOutlineProjectionUnit Instance { get; } = new();

    private readonly ConditionalWeakTable<JsonNode, JsonNode> _views = [];

    private TurnOutlineProjectionUnit()
    {
        Wire = new ProjectionWire(TurnOutlineEntriesSchema.Instance, ViewOf);
    }

    /// <inheritdoc />
    public override string Key => ProjectionKey;

    /// <inheritdoc />
    public override IConfigSchema StateSchema => TurnOutlineStateSchema.Instance;

    /// <inheritdoc />
    public override int StateVersion => ProjectionStateVersion;

    /// <summary>客户端视图＝状态里的 <c>turns</c> 数组（上游 <c>wire.view</c>）。</summary>
    public override ProjectionWire Wire { get; }

    /// <inheritdoc />
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        TurnOutlineStateCodec.ToJson(TurnOutlineState.Empty);

    /// <inheritdoc />
    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);

        var current = state is null ? TurnOutlineState.Empty : TurnOutlineStateCodec.FromJson(state);
        var next = TurnOutlineFold.Apply(current, sessionEvent);
        if (ReferenceEquals(next, current))
        {
            return state;
        }

        var nextNode = TurnOutlineStateCodec.ToJson(next);
        if (state is not null && ReferenceEquals(next.Turns, current.Turns))
        {
            var view = ViewOf(state);
            if (view is not null)
            {
                _views.Add(nextNode, view);
            }
        }

        return nextNode;
    }

    private JsonNode? ViewOf(JsonNode? state)
    {
        if (state is null)
        {
            return null;
        }

        if (_views.TryGetValue(state, out var cached))
        {
            return cached;
        }

        return state is JsonObject root && root.TryGetPropertyValue("turns", out var turns) ? turns : null;
    }
}
