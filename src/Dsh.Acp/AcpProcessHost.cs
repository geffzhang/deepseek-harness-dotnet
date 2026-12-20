namespace Dsh.Acp;

using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// ACP 的进程级装配根：把真实 stdio、宿主上下文里的 <c>sessions</c>/<c>agents</c>
/// 服务和宿主给的 prompt 执行器接到 <see cref="AcpBridgeRuntime"/>。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>packages/bundle/acp-app/src/index.ts</c> 只做两件事：接受这次进程调用并绑定 stdin EOF；
/// <c>packages/acp/acp/src/index.ts::apply</c> 才用 <c>process.stdin/stdout</c> 建连接。
/// 本类对应第二件的宿主装配位：两端由调用方给 <see cref="Stream"/>（生产走
/// <see cref="AcpStandardStreams.Create"/>，判据走内存流），服务从 <see cref="Context"/> 实取。
/// </para>
/// <para>
/// <b>⚠️ 这里不替宿主造业务能力。</b> prompt 执行器、图片目录与用量事实都显式注入；
/// 唯一从上下文服务回退的是持久化（§1077/§1078）与 <c>llm</c> 模型目录（§1091，上游
/// <c>ctx.get('llm')</c> 的等价物）；缺执行器时桥自身的 <c>session/prompt</c> 仍 fail loud。
/// 两个必需服务缺席时本类直接失败，
/// 因为上游 <c>inject = ['agents', ..., 'sessions']</c> 的语义不是"没有就空转"。
/// </para>
/// <para>
/// <b>⚠️ EOF 监听必须先于输入启动。</b> <see cref="AcpBridgeHost"/> 在构造里就会调用
/// <see cref="IStartableJsonRpcInput.Start"/>；因此本类在构造 runtime 之前挂 EOF/error 监听，
/// 让"客户端写完即关"这种短输入也能被 <see cref="WaitForExitAsync"/> 观察到。
/// </para>
/// </remarks>
public sealed class AcpProcessHost : IAsyncDisposable
{
    // 与帧层一致：JSON.stringify 不转义非 ASCII，STJ 默认会转成 \uXXXX。
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IStartableJsonRpcInput _input;
    private readonly TaskCompletionSource<Exception?> _exit =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AcpBridgeRuntime _runtime;
    private bool _disposed;

    /// <summary>创建一座进程级 ACP 桥；构造完成时输入读循环已经启动。</summary>
    /// <param name="context">挂着真实 <c>sessions</c> 与 <c>agents</c> 服务的宿主上下文。</param>
    /// <param name="input">进程输入字节流；由调用方拥有。</param>
    /// <param name="output">进程输出字节流；由调用方拥有。</param>
    /// <param name="options">宿主业务接缝；省略时不装 prompt 执行器与图片读回。</param>
    public AcpProcessHost(
        Context context,
        Stream input,
        Stream output,
        AcpProcessHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        var sessions = context.Get<SessionStore>(SessionStore.ServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "acp process host requires the sessions service; upstream inject declares it");
        var agents = context.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "acp process host requires the agents service; upstream inject declares it");

        options ??= new AcpProcessHostOptions();
        var llmService = context.Get<LlmRuntime>(LlmRuntime.ServiceName, strict: false);
        // §1093：只有真后端算「attachments 在场」；LlmRuntime 放的 HostPathAttachmentStore
        // 占位不算（上游服务缺席时 ctx.get('attachments') 是 undefined）。
        var attachmentStore = context.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false)
            is { IsMounted: true } mounted
            ? mounted
            : null;
        var profile = options.ProfileConfig ?? AcpProfileConfig.UpstreamAcpApp;
        // 上游 AcpSession.create 的 setup 从 agent.session.requestHeader() 恢复已选路由；
        // 这份头只能由 sessions 服务给出真会话，进程宿主直接把它接到 resume 的控制器选择。
        // 上游 initialize 用 config.provider/model + 两个注入服务算图片能力位；
        // 本仓把两个服务的事实收成一份显式夹具，缺夹具时一律不广告（不靠配置造假）。
        var imagePromptFacts = options.ImagePromptFacts
            ?? CreateImagePromptFacts(attachmentStore, llmService);
        var imagePromptEnabled = AcpContent.SupportsAcpImagePrompts(
            imagePromptFacts, profile.Provider, profile.Model);
        // §1071：上游 agentOptions(config) 的同一份投影，既喂 modelControl 初始路由，
        // 也在 session/new·resume 交给宿主 agent 工厂调用点。
        var profileAgentOptions = profile.AgentOptions;

        // 上游 AcpSession.create 同时把 config.provider/model 投影成 agentOptions 与
        // fallbackSelection；本仓宿主给了目录却没给控制器时，先走 agentOptions 这份
        // “给了才写键”的投影，再用同一对值取默认路由造控制器。宿主工厂永远优先。
        // §1091：宿主上下文挂了真 llm 服务（上游 apply 的 ctx.get('llm')）且未显式给目录时，
        // 回退到该服务构造目录；显式 ModelCatalog / ModelControlFactory 仍优先。
        // 空壳 LlmRuntime（一个 provider 都没注册）按「目录不可用」处理，不回退。
        var modelCatalog = options.ModelCatalog
            ?? (llmService is { } llm && llm.ListProviders().Count > 0
                ? AcpModelCatalog.FromLlmRuntime(llm)
                : null);
        var modelControlFactory = options.ModelControlFactory;
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null;
        if (modelControlFactory is null && modelCatalog is not null)
        {
            var catalog = modelCatalog;
            var initial = AcpDeploymentRouting.InitialSelection(
                profileAgentOptions.Provider, profileAgentOptions.Model);
            // §1075：上游每个 AcpSession 持有自己的 modelControl；本仓默认工厂按 sessionId
            // 缓存同一实例，使 set_config_option 写入的选择、resume 恢复的选择与下一回合
            // prompt 装配/请求改写读到的是同一份控制器（不再每次调用都 new 一个）。
            var controls = new ConcurrentDictionary<string, AcpModelControl>(StringComparer.Ordinal);
            modelControlFactory = sessionId =>
                controls.GetOrAdd(sessionId, _ => new AcpModelControl(catalog, initial));
        }

        if (configOptionsFactory is null && modelControlFactory is not null)
        {
            configOptionsFactory = sessionId =>
                modelControlFactory(sessionId).OptionsAsync().AsTask();
        }

        // §1076：上游 AcpSession.close 先 ctx.sessions.flush(session) 再 disposeAgent；
        // 这里把 session/close 的耐久屏障接到 SessionStore.FlushAsync（再写向 JSONL 后端）。
        async Task FlushSessionAsync(string id)
        {
            if (sessions.Get(new SessionId(id)) is { } live)
            {
                await sessions.FlushAsync(live).ConfigureAwait(false);
            }
        }

        // §1077：上游 session/resume 入口门先 persistence.stat 取盘上头；本仓在装过 JSONL
        // 后端（installAgentFactory 路径）时把同一个点 stat 接到桥的 persistedHeaderStat，
        // 冷进程（新 Context、空注册表）里盘上的可恢复头因此能过门。
        var persistence = context.Get<SessionPersistence>(
            SessionPersistence.ServiceName, strict: false);
        var persistedHeaderStat = options.PersistedHeaderStat;
        if (persistedHeaderStat is null && persistence is not null)
        {
            persistedHeaderStat = (id, cancellationToken) =>
                StatPersistedHeaderAsync(persistence, id, cancellationToken);
        }

        // §1078：上游 session/list 每次向 persistence.list 取全量头再过滤分页；本仓把同一格
        // 接到桥的 persistedHeaderList，冷进程（新 Context、空注册表）因此能列出盘上已关闭会话。
        var persistedHeaderList = options.PersistedHeaderList;
        if (persistedHeaderList is null && persistence is not null)
        {
            persistedHeaderList = cancellationToken =>
                ListPersistedHeadersAsync(persistence, cancellationToken);
        }

        // §1093：宿主上下文挂了真附件存储后，投影助手图片、准入保存与持久化读回默认接它；
        // 显式选项（DeliveryServices／ImageStore／AdmissionServices）仍优先。
        var deliveryServices = options.DeliveryServices
            ?? (options.ImageStore is { } imageStore
                ? new AcpDeliveryServices(true, imageStore.ReadImage)
                : CreateDeliveryServices(attachmentStore));
        var admissionServices = options.AdmissionServices
            ?? CreateAdmissionServices(attachmentStore, llmService);

        _input = new AcpStreamJsonRpcInput(input);
        var rpcOutput = new AcpStreamJsonRpcOutput(output);
        _input.End += OnInputEnd;
        _input.Error += OnInputError;

        Action<string, JsonObject> sessionUpdateSink = (sessionId, update) =>
        {
            var frame = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "session/update",
                ["params"] = new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["update"] = update,
                },
            };
            rpcOutput.Write(frame.ToJsonString(WireOptions) + "\n");
        };

        _runtime = new AcpBridgeRuntime(
            context,
            _input,
            rpcOutput,
            sessionUpdateSink,
            id => sessions.Get(id),
            id => agents.Get(id),
            options.DrainDescendants ?? agents.DrainDescendantsAsync,
            options.ImageStore,
            options.UsageFacts,
            options.PromptExecutor,
            imagePromptEnabled,
            profile.SessionListPageSize,
            profile.RenderPersona,
            modelControlFactory,
            configOptionsFactory,
            loggedRequestHeader: options.LoggedRequestHeader
                ?? (id => sessions.Get(new SessionId(id))?.RequestHeader()),
            cancelAutonomousWork: id =>
                agents.Get(new SessionId(id))?.Cancel(new UserAgentCancel()),
            agentIdle: id => agents.Get(new SessionId(id))?.Status == AgentStatus.Idle,
            deliveryServices: deliveryServices,
            admissionServices: admissionServices,
            settleDrainer: options.SettleDrainer,
            waitForChildren: options.WaitForChildren,
            isCancelled: options.IsCancelled,
            cancellationDone: options.CancellationDone,
            agentCreator: options.AgentCreator,
            agentResumer: options.AgentResumer,
            agentOptions: profileAgentOptions,
            closeFlusher: FlushSessionAsync,
            // §1079：上游 listSessions / resumeSession 都判 `ctx.sessions.get(id) !== undefined`；
            // 本仓直接读上下文真 SessionStore（含别的桥/前端持有的活会话）。
            isLiveElsewhere: id => sessions.Get(new SessionId(id)) is not null,
            persistedHeaderStat: persistedHeaderStat,
            persistedHeaderList: persistedHeaderList);
    }

    /// <summary>这座进程桥的装配结果；宿主用它驱动 handler、观察输出尾与卸载。</summary>
    public AcpBridgeRuntime Runtime => _runtime;

    /// <summary>等输入 EOF；读失败时把原异常交给等待方。</summary>
    public Task WaitForExitAsync() => _exit.Task;

    /// <summary>§1093：从真附件存储与 <c>llm</c> 目录装配 initialize 图片能力事实；缺一即缺席。</summary>
    private static AcpImagePromptFacts? CreateImagePromptFacts(AttachmentStore? store, LlmRuntime? llm)
    {
        if (store is null || llm is null)
        {
            return null;
        }

        var mediaTypes = store.ImageLimits.MediaTypes
            .Select(static mediaType => mediaType.ToWire())
            .ToArray();
        return new AcpImagePromptFacts(
            true,
            mediaTypes,
            true,
            (provider, model) => provider is null || model is null
                ? null
                : llm.ResolveModelInfoAsync(provider, model).GetAwaiter().GetResult());
    }

    /// <summary>§1093：投影助手图片的附件服务默认接真存储的 <c>readImage</c>。</summary>
    private static AcpDeliveryServices? CreateDeliveryServices(AttachmentStore? store)
    {
        if (store is null)
        {
            return null;
        }

        return new AcpDeliveryServices(
            true,
            async reference =>
            {
                var stored = await store.ReadImageAsync(reference).ConfigureAwait(false);
                return new AcpStoredImage(stored.Ref, stored.Data);
            });
    }

    /// <summary>§1093：prompt 图片准入的保存与路由查询默认接真存储与 <c>llm</c> 目录。</summary>
    private static AcpAdmissionServices? CreateAdmissionServices(AttachmentStore? store, LlmRuntime? llm)
    {
        if (store is null || llm is null)
        {
            return null;
        }

        return new AcpAdmissionServices(
            true,
            (images, cancellationToken) => SaveAdmissionImagesAsync(store, images, cancellationToken),
            true,
            async (provider, model, cancellationToken) =>
                await llm.ResolveModelInfoAsync(provider, model, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>把 ACP 已解码图片映射成附件存储入参并提交有序批次。</summary>
    private static async ValueTask<IReadOnlyList<ImageAttachmentRef>> SaveAdmissionImagesAsync(
        AttachmentStore store,
        IReadOnlyList<AcpSavedImage> images,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputs = new SaveImageAttachment[images.Count];
        for (var index = 0; index < images.Count; index += 1)
        {
            inputs[index] = new SaveImageAttachment(
                images[index].Data,
                ParseMediaType(images[index].MediaType));
        }

        return await store.SaveImagesAsync(inputs).ConfigureAwait(false);
    }

    /// <summary>wire <c>mimeType</c> 映射到存储词汇；未知类型按上游错误码拒绝。</summary>
    private static ImageMediaType ParseMediaType(string wire) => wire switch
    {
        "image/png" => ImageMediaType.Png,
        "image/jpeg" => ImageMediaType.Jpeg,
        "image/webp" => ImageMediaType.Webp,
        "image/gif" => ImageMediaType.Gif,
        _ => throw new AttachmentException(
            $"Image type {wire} is not accepted by this deployment.",
            AttachmentErrorCodes.UnsupportedImageType),
    };

    /// <summary>§1077：把持久化后端的点 stat 映射成桥认识的 <see cref="AcpPersistedHeader"/>。</summary>
    /// <param name="persistence">进程上下文里的持久化服务。</param>
    /// <param name="sessionId">要观察的会话 id。</param>
    /// <param name="cancellationToken">取消（透传给 <c>stat</c>）。</param>
    /// <returns>盘上会话头；不存在时为 <see langword="null"/>。</returns>
    private static async Task<AcpPersistedHeader?> StatPersistedHeaderAsync(
        SessionPersistence persistence,
        string sessionId,
        CancellationToken cancellationToken)
    {
        var snapshot = await persistence
            .StatAsync(new SessionId(sessionId), cancellationToken).ConfigureAwait(false);
        return snapshot is null ? null : ToPersistedHeader(snapshot.Header);
    }

    /// <summary>§1078：把持久化后端列出的每个会话头映射成桥认识的 <see cref="AcpPersistedHeader"/>。</summary>
    /// <param name="persistence">进程上下文里的持久化服务。</param>
    /// <param name="cancellationToken">取消（透传给 <c>list</c>）。</param>
    /// <returns>盘上会话头；没有已存会话时为空列表。</returns>
    private static async Task<IReadOnlyList<AcpPersistedHeader>> ListPersistedHeadersAsync(
        SessionPersistence persistence,
        CancellationToken cancellationToken)
    {
        var snapshots = await persistence.ListAsync(cancellationToken).ConfigureAwait(false);
        var headers = new List<AcpPersistedHeader>(snapshots.Count);
        foreach (var snapshot in snapshots)
        {
            headers.Add(ToPersistedHeader(snapshot.Header));
        }

        return headers;
    }

    /// <summary>§1077/§1078：会话头到桥侧投影（resume 点 stat 与 list 全量共用同一份映射）。</summary>
    private static AcpPersistedHeader ToPersistedHeader(SessionHeader header) =>
        new(
            header.Id.ToString(),
            header.Cwd,
            header.CreatedAt,
            header.IsSubagentOrigin ? "subagent" : null,
            header.ParentSession is { } parent ? parent.ToString() : null);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _runtime.DisposeAsync().ConfigureAwait(false);
        _exit.TrySetResult(null);
    }

    private void OnInputEnd() => _exit.TrySetResult(null);

    private void OnInputError(Exception error) => _exit.TrySetException(error);
}

/// <summary>进程级装配所需的宿主业务接缝。</summary>
/// <param name="PromptExecutor">宿主提供的 prompt 执行器；缺席时 keep fail-loud。</param>
/// <param name="ImageStore">真实图片读回目录；缺席时 image 投递报 internal。</param>
/// <param name="UsageFacts">用量事实工厂；缺席时不报 usage_update。</param>
/// <param name="ProfileConfig">acp-app 补丁层的已落地配置；省略时用上游默认值。</param>
/// <param name="ModelControlFactory">按会话取路由控制器的宿主接缝；永远优先于 profile 默认路由。</param>
/// <param name="ImagePromptFacts">initialize 图片能力门的部署事实；缺席时不广告图片输入。</param>
/// <param name="ModelCatalog">宿主 LLM 目录；缺席时从上下文取 <c>llm</c> 服务（§1091），仍缺席且无 ModelControlFactory 时不造默认控制器（§1075）。</param>
/// <param name="DeliveryServices">投影助手图片的附件服务；优先于 ImageStore，缺席时从 ImageStore 造。</param>
/// <param name="SettleDrainer">结算前按 sessionId join 子代理并排空在途输出的接缝；缺席时用运行时的默认排空。</param>
/// <param name="DrainDescendants">结算前 join 当前代理子代理森林的接缝；缺席时用 AgentRegistry 的真实现。</param>
/// <param name="WaitForChildren">结算前 waitForChildren 的 children 布尔接缝；缺席时从上下文取 subagents 服务，仍缺席则返回 false。</param>
/// <param name="IsCancelled">上游 isCancelled()：取消是否已发出；缺席时读取消完成门的 AdmissionAborted。</param>
/// <param name="CancellationDone">上游 cancellationDone.promise：取消完成信号；缺席时读取消完成门的 Done。</param>
/// <param name="AgentCreator">§1071 新建会话时接收 profile agentOptions 的宿主工厂接缝；缺席时跳过。</param>
/// <param name="AgentResumer">§1071 恢复会话时接收同一份 agentOptions 的宿主工厂接缝；缺席时跳过。</param>
/// <param name="McpPlugin">§1074 组合期把声明的 MCP 服务挂到 agent 作用域的宿主端点；缺席时只做声明校验。</param>
/// <param name="PersistedHeaderStat">§1077 resume 入口门的持久化点 stat 接缝；缺席时从上下文取 <c>sessionPersistence</c>，仍缺席则只查内存注册表。</param>
/// <param name="PersistedHeaderList">§1078 <c>session/list</c> 的持久化全量列表接缝；缺席时从上下文取 <c>sessionPersistence</c>，仍缺席则只列内存注册表。</param>
/// <param name="LoggedRequestHeader">§1079 <c>session/resume</c> 读已落盘请求头的接缝；缺席时读 <c>SessionStore</c> 活会话的 <c>RequestHeader()</c>。</param>
/// <param name="AdmissionServices">§1093 prompt 图片持久化的附件与模型目录服务；缺席时从上下文取真 <see cref="AttachmentStore"/> 与 <c>llm</c> 服务，仍缺任一则为 <see langword="null"/>。</param>
public sealed record AcpProcessHostOptions(
    AcpPromptExecutor? PromptExecutor = null,
    AcpDirectoryImageStore? ImageStore = null,
    Func<AcpUsageFacts?>? UsageFacts = null,
    AcpProfileConfig? ProfileConfig = null,
    Func<string, AcpModelControl>? ModelControlFactory = null,
    AcpImagePromptFacts? ImagePromptFacts = null,
    AcpModelCatalog? ModelCatalog = null,
    AcpDeliveryServices? DeliveryServices = null,
    Func<string, Task>? SettleDrainer = null,
    Func<IReadOnlyList<IAgent>, Task>? DrainDescendants = null,
    Func<IAgent, Task<bool>>? WaitForChildren = null,
    Func<string, bool>? IsCancelled = null,
    Func<string, Task>? CancellationDone = null,
    AcpAgentCreator? AgentCreator = null,
    AcpAgentResumer? AgentResumer = null,
    AcpMcpPlugin? McpPlugin = null,
    Func<string, CancellationToken, Task<AcpPersistedHeader?>>? PersistedHeaderStat = null,
    Func<CancellationToken, Task<IReadOnlyList<AcpPersistedHeader>>>? PersistedHeaderList = null,
    Func<string, EpochHeader?>? LoggedRequestHeader = null,
    AcpAdmissionServices? AdmissionServices = null);
