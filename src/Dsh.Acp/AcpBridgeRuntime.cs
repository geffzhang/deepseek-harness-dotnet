namespace Dsh.Acp;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是类名，模式匹配里用别名消歧（与 SdkEventBridge 同款）。
using SessionEntity = Dsh.Session.Session;

/// <summary>
/// ACP 桥的**生产装配层**：把 Cordis 上下文里的真实服务接到 <see cref="AcpBridgeHost"/>，
/// 让此前零生产消费者的投影与两个 drainer 走真实路径（上游 <c>index.ts::apply</c> 的装配位）。
/// </summary>
/// <remarks>
/// <para>
/// 三件真实接线：
/// ① <c>session/event</c> → <see cref="AcpSessionOwnership.Dispatch"/> 所有权门 →
///    <see cref="AcpOutputTail"/>（内部真实调用 <see cref="AcpUpdates"/> 与
///    <see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/>，image 走真实 readImage）；
/// ② <c>deliveryDrainer</c> = <see cref="AcpOutputTail.DrainAsync"/>（等在途投递真实排空）；
/// ③ <c>descendantDrainer</c> = <see cref="AgentRegistry.DrainDescendantsAsync"/>（按 owned
///    session 取回真实 <see cref="IAgent"/> 再排空子代理森林）。
/// </para>
/// <para>
/// <b>⚠️ 依赖倒置而非硬造：</b> 上游桥注释在 cordis 注入作用域内直接 <c>ctx.get</c>；本仓
/// <see cref="Dsh.Acp"/> 不引用 <see cref="Dsh.Sdk"/>（依赖方向），且会话/代理注册表是宿主
/// 装配时才知道的真对象。于是用三个显式委托接缝交给宿主提供真实现，判据用可记录的替身钉
/// "装配是否真接上"，不靠空引用或假成功。
/// </para>
/// <para>
/// <b>⚠️ 边界：</b> 这是装配层，不是进程入口；真正的 stdio 字节流由宿主的
/// <see cref="IJsonRpcInput"/>／<see cref="IJsonRpcOutput"/> 提供。本类负责把 Context 上的
/// 事件与注册表适配成桥所需的委托，并持有可卸载的订阅句柄。
/// </para>
/// </remarks>
public sealed class AcpBridgeRuntime : IDisposable, IAsyncDisposable
{
    private readonly IEffectHandle _eventSubscription;
    private readonly AcpOutputTail _outputTail;
    private readonly AcpBridgeHost _host;
    private bool _disposed;

    /// <summary>装配一座带真实事件与排空接缝的 ACP 桥。</summary>
    /// <param name="context">宿主 Cordis 上下文；<c>session/event</c> 由它发出。</param>
    /// <param name="input">宿主提供的 JSON-RPC 输入。</param>
    /// <param name="output">宿主提供的 JSON-RPC 输出。</param>
    /// <param name="sessionUpdateSink">真正的 wire 出口（前两个参数之外再给一份，桥与 runtime 共用）。</param>
    /// <param name="resolveOwner">按 sessionId 取回登记的真 <see cref="SessionEntity"/>；未登记返回 null。</param>
    /// <param name="agentOf">按 sessionId 取回活 <see cref="IAgent"/>；无代理返回 null。</param>
    /// <param name="drainDescendants">排空给定父代理的子代理森林；无此服务时可传 null。</param>
    /// <param name="imageStore">真实图片读回目录；缺席时 image 投递报 internal。</param>
    /// <param name="usageFacts">用量事实工厂；缺席时不报 usage_update。</param>
    /// <param name="promptExecutor">宿主提供的 prompt 执行器；缺席时 <c>session/prompt</c> fail loud。</param>
    /// <param name="imagePromptEnabled">acp-app 的 provider/model 配置经部署事实算出的图片输入能力位。</param>
    /// <param name="sessionListPageSize">acp-app 配置的 session/list 每页条数。</param>
    /// <param name="personaRenderer">acp-app 的 persona 模板渲染器；没有路由时不产出块。</param>
    /// <param name="modelControlFactory">按会话取路由控制器的宿主接缝；缺席时无人渲染 persona。</param>
    /// <param name="configOptionsFactory">session/new 的标准配置选项来源；缺席时回空数组。</param>
    /// <param name="loggedRequestHeader">session/resume 读已落盘请求头的宿主接缝；缺席时沿用旧的内存快照。</param>
    /// <param name="cancelAutonomousWork">无活跃 prompt 时取消会话自主工作的宿主接缝；缺席时无人取消。</param>
    public AcpBridgeRuntime(
        Context context,
        IJsonRpcInput input,
        IJsonRpcOutput output,
        Action<string, JsonObject> sessionUpdateSink,
        Func<SessionId, SessionEntity?> resolveOwner,
        Func<SessionId, IAgent?> agentOf,
        Func<IReadOnlyList<IAgent>, Task>? drainDescendants = null,
        AcpDirectoryImageStore? imageStore = null,
        Func<AcpUsageFacts?>? usageFacts = null,
        AcpPromptExecutor? promptExecutor = null,
        bool imagePromptEnabled = false,
        int sessionListPageSize = AcpSessionList.DefaultPageSize,
        Func<ModelSelection, string?>? personaRenderer = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, EpochHeader?>? loggedRequestHeader = null,
        Action<string>? cancelAutonomousWork = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessionUpdateSink);
        ArgumentNullException.ThrowIfNull(resolveOwner);
        ArgumentNullException.ThrowIfNull(agentOf);

        _outputTail = new AcpOutputTail(
            sessionUpdateSink,
            imageStore is null ? null : new AcpDeliveryServices(true, imageStore.ReadImage),
            usageFacts);

        // ② 在途投递排空接 outputTail；③ 后代排空接真实 AgentRegistry 适配器。
        // ⚠️ 桥自己的 sessionUpdateSink 是内部建的（写 output 的 prompt 响应帧）；
        //    outputTail 的出口是宿主给的 session/event 投影帧——两条不同来源，不传参给桥。
        _host = new AcpBridgeHost(
            input, output,
            imagePromptEnabled: imagePromptEnabled,
            configOptionsFactory: configOptionsFactory,
            promptExecutor: promptExecutor,
            deliveryDrainer: _outputTail.DrainAsync,
            descendantDrainer: drainDescendants is null
                ? null
                : owned => DrainOwnedAgents(owned, agentOf, drainDescendants),
            sessionListPageSize: sessionListPageSize,
            personaRenderer: personaRenderer,
            modelControlFactory: modelControlFactory,
            loggedRequestHeader: loggedRequestHeader,
            idleCancellation: cancelAutonomousWork);

        // ① c.on('session/event') → 所有权门 → 输出尾（上游 index.ts:135-138）。
        _eventSubscription = context.On(
            SessionStore.EventEvent,
            args => OnSessionEvent(args, resolveOwner));
    }

    /// <summary>这座 runtime 装配的桥（宿主用它驱动 handler 与卸载）。</summary>
    public AcpBridgeHost Host => _host;

    /// <summary>输出尾（判据可直接观察排在途投递、验证串行与失败归因）。</summary>
    public AcpOutputTail OutputTail => _outputTail;

    private object? OnSessionEvent(
        object?[] args,
        Func<SessionId, SessionEntity?> resolveOwner)
    {
        if (args.Length < 2
            || args[0] is not SessionEntity session
            || args[1] is not SessionEvent @event)
        {
            return null;
        }

        // 上游 gate：sessions.get(id)?.ownsSession(session) === true 才投影；同 id 不同引用挡掉。
        if (!AcpSessionOwnership.Dispatch(session, resolveOwner, _ => DispatchProjected(session, @event)))
        {
            return null;
        }

        return null;
    }

    private void DispatchProjected(SessionEntity session, SessionEvent @event)
    {
        var sessionId = session.Id.ToString();
        switch (@event)
        {
            case AssistantMessageEvent assistant:
                _ = _outputTail.DeliverAsync(sessionId, assistant);
                break;
            case ToolResultEvent toolResult:
                _ = _outputTail.DeliverToolResultAsync(sessionId, toolResult);
                break;
            default:
                // tool/call 等其余事件本仓无对应 wire 投影，保持静默（与 §432 边界一致）。
                break;
        }
    }

    private static async Task DrainOwnedAgents(
        IReadOnlyList<string> owned,
        Func<SessionId, IAgent?> agentOf,
        Func<IReadOnlyList<IAgent>, Task> drainDescendants)
    {
        var parents = new List<IAgent>(owned.Count);
        foreach (var id in owned)
        {
            var agent = agentOf(new SessionId(id));
            if (agent is not null)
            {
                parents.Add(agent);
            }
        }

        if (parents.Count > 0)
        {
            await drainDescendants(parents).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _eventSubscription.Dispose();
        _host.Dispose();
        _disposed = true;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _eventSubscription.Dispose();
        await _host.DisposeAsync().ConfigureAwait(false);
        _disposed = true;
    }
}
