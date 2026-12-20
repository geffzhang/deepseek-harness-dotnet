namespace Dsh.Llm;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Rpc;

/// <summary>一个 provider 端点探查入口：给定草稿端点与一次性凭据，返回它公布的模型。</summary>
/// <param name="request">端点、协议与凭据。</param>
/// <param name="signal">调用方取消；实现必须在它取消后及时收尾。</param>
/// <returns>端点公布的模型。</returns>
public delegate Task<IReadOnlyList<LlmDiscoveredModel>> ModelDiscovery(
    LlmModelDiscoveryRequest request,
    CancellationToken signal);

/// <summary>抽象出来的 <c>llm</c> 服务：一个适配器注册表，加一套可被 waterfall 拦截的流式调用 API。</summary>
/// <remarks>
/// <para>
/// <b>本类是 <c>dsh-llm</c> 唯一的"有状态那半边"。</b> 词表与算法全在 <see cref="Dsh.Ai"/>，
/// 这里只做四件事：<b>注册什么</b>、<b>解析什么</b>、<b>投影成什么样</b>、<b>失败怎么归一化</b>。
/// </para>
/// <para>
/// <b>与上游的结构性差异（<c>C082</c>）：没有 RPC 表面。</b> 上游继承
/// <c>TypertRemoteService</c> 并给四个方法挂了 <c>@Remote</c>，因为它们要能被渲染进程调用。
/// 本仓的 RPC 载具还没移植，这一层就是纯进程内对象；那四个方法本身（
/// <see cref="ListProviders"/> / <see cref="ListConfigurableProviders"/> /
/// <see cref="DiscoverModelsAsync"/>）一个不少，少的是"暴露给远端"这层包装。
/// </para>
/// <para>
/// <b>非线程安全。</b> 与上游一致（Node 单线程）。C# 里会有真并发，调用方必须自己保证
/// 注册与拓扑变更不被并发 <see cref="StreamAsync"/> 撞上——本类不加锁，因为加锁会改变
/// "注册是一次同步提交、没有任何请求能看见中间态"这条契约。
/// </para>
/// </remarks>
public sealed class LlmRuntime : ILlmCallSource
{
    /// <summary>服务名（<c>ctx.get('llm')</c>）。</summary>
    public const string ServiceName = "llm";

    /// <summary>本服务三个远端方法的调用契约（上游 @Remote 三个方法的描述符，差异账 C081）。</summary>
    public static RemoteMethodCatalog RemoteMethods { get; } = new(
    [
        new RemoteMethodDescriptor
        {
            Service = ServiceName,
            Method = "ListProviders",
            ExportName = "listProviders",
            Parameters = [],
        },
        new RemoteMethodDescriptor
        {
            Service = ServiceName,
            Method = "ListConfigurableProviders",
            ExportName = "listConfigurableProviders",
            Parameters = [],
        },
        new RemoteMethodDescriptor
        {
            Service = ServiceName,
            Method = "DiscoverModelsAsync",
            ExportName = "discoverModels",
            Parameters =
            [
                new RemoteParameterDescriptor { Name = "settingsNs" },
                new RemoteParameterDescriptor { Name = "request" },
            ],
            HasCancellationParameter = true,
        },
    ]);

    /// <summary>环绕每次流式模型调用的 waterfall 事件名。</summary>
    public const string StreamEvent = "llm/stream";

    /// <summary>provider 拓扑发生变化时的通知事件名（无载荷、非否决）。</summary>
    public const string AdaptersUpdatedEvent = "llm/adapters-updated";

    private readonly Context _ctx;
    private readonly OrderedDictionary<string, AdapterRegistration> _adapters = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, LlmConfigurableProvider> _directory = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelDiscovery> _discoveries = new(StringComparer.Ordinal);

    /// <summary>构造并把自己注册成 <c>llm</c> 服务。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <remarks>
    /// 上游在 <c>TypertRemoteService</c> 的构造函数里 <c>super(ctx, 'llm')</c> 完成同一件事。
    /// 本仓直接调 <see cref="Context.Provide"/>：**服务表里只有一份值**，
    /// 而不是"runtime 对象 + 一个额外的服务注册"两处状态。
    /// </remarks>
    public LlmRuntime(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        ctx.Provide(ServiceName, this);

        // 上游的 attachments 服务基类默认什么都不映射；本仓同形给一份空表，
        // 让宿主/测试能在装配前 Register，而不是让每个调用点判空。
        // §1093：抽象基类不能实例化，这里用占位具体类；真实宿主在构造本类之前
        // 挂 LocalAttachmentStore，届时这条分支不执行（同作用域不能重复 Provide）。
        if (ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false) is null)
        {
            ctx.Provide(AttachmentStore.ServiceName, new HostPathAttachmentStore());
        }
    }

    // ── 适配器注册表 ────────────────────────────────────────────────────────

    /// <summary>为给定的一组 provider 路由注册一个适配器。</summary>
    /// <param name="providers">这个适配器要服务的每一条 provider 路由。</param>
    /// <param name="adapter">为这些 provider 流式输出调用的适配器。</param>
    /// <returns>释放句柄，带 <see cref="AdapterRegistrationHandle.Replace"/>。</returns>
    /// <exception cref="LlmError">
    /// 任一 provider 已经有适配器（<see cref="LlmServiceErrorCodes.DuplicateAdapter"/>，
    /// 全或无）、路由集为空或元数据不合规（<see cref="LlmServiceErrorCodes.InvalidAdapter"/>）。
    /// </exception>
    /// <remarks>
    /// <b>"全或无"是注册表最重要的性质。</b> 上游逐个 provider 校验完才写表；
    /// 如果边校验边写，一个五条路由的适配器在第三条上失败会留下两条已注册的路由，
    /// 而调用方看到的是一句"注册失败"——它没有任何手段知道要清理哪两条。
    /// </remarks>
    public AdapterRegistrationHandle RegisterAdapter(IReadOnlyList<string> providers, LlmAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(adapter);

        // 本注册当前持有的路由；replace 会重写它，释放时按它当时的取值撤下。
        var owned = new HashSet<string>(StringComparer.Ordinal);

        // 清理已经跑过。不能靠 "owned 为空" 来表达这件事——`Replace([])` 合法地
        // 留下一个"活着但零路由"的注册，两者在 owned 上长得一样。
        var released = false;
        var handle = new AdapterRegistrationHandle(this, adapter, owned, () => released);

        handle.Bind(_ctx.Effect(
            () =>
            {
                if (providers.Count == 0)
                {
                    throw new LlmError(
                        "an adapter must register at least one provider",
                        LlmServiceErrorCodes.InvalidAdapter);
                }

                CommitRoutes(owned, PrepareRoutes(providers, adapter, owned));

                return new Effect.Disposer(() =>
                {
                    released = true;
                    foreach (var provider in owned)
                    {
                        _adapters.Remove(provider);
                    }

                    owned.Clear();
                    EmitAdaptersUpdated();
                    return ValueTask.CompletedTask;
                });
            },
            "llm.registerAdapter()"));

        return handle;
    }

    /// <summary>校验一组候选路由，把本注册已持有的路由当成"可用"。**什么都不改。**</summary>
    /// <param name="providers">候选路由。</param>
    /// <param name="adapter">要挂上来的适配器。</param>
    /// <param name="owned">本注册当前持有的路由。</param>
    /// <returns>校验通过、可直接提交的注册项。</returns>
    /// <remarks>
    /// 被拒的候选让注册表**保持原样**——这是 <see cref="AdapterRegistrationHandle.Replace"/>
    /// 能叫"交换"而不是"先删后加"的原因。先删后加会在失败时留下空表，
    /// 而空表意味着期间到达的调用全都 <c>NO_ADAPTER</c>。
    /// </remarks>
    internal List<AdapterRegistration> PrepareRoutes(
        IReadOnlyList<string> providers,
        LlmAdapter adapter,
        IReadOnlySet<string> owned)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var registrations = new List<AdapterRegistration>(providers.Count);

        foreach (var provider in providers)
        {
            if (string.IsNullOrEmpty(provider))
            {
                throw new LlmError(
                    "adapter provider names must be non-empty",
                    LlmServiceErrorCodes.InvalidAdapter);
            }

            if (unique.Contains(provider) || (_adapters.ContainsKey(provider) && !owned.Contains(provider)))
            {
                throw new LlmError(
                    $"an adapter for provider \"{provider}\" is already registered",
                    LlmServiceErrorCodes.DuplicateAdapter);
            }

            var info = adapter.ProviderInfo(provider);
            if (!string.Equals(info.Id, provider, StringComparison.Ordinal) || string.IsNullOrEmpty(info.Name))
            {
                throw new LlmError(
                    $"adapter metadata for provider \"{provider}\" must preserve its id and have a non-empty name",
                    LlmServiceErrorCodes.InvalidAdapter);
            }

            unique.Add(provider);

            // 适配器自己的策略优先；它不声明时按常规默认值解析一遍，
            // 于是下游永远拿到"已解析"的策略，不需要到处判空。
            var retryPolicy = adapter.ProviderRetryPolicy(provider)
                ?? RetryPolicies.Resolve(null, $"llm: provider \"{provider}\" retryPolicy");

            registrations.Add(new AdapterRegistration(adapter, new LlmProviderInfo(info.Id, info.Name), retryPolicy));
        }

        return registrations;
    }

    /// <summary>在**一个同步段**里把本注册的路由换成准备好的那组。</summary>
    /// <param name="owned">本注册持有的路由集合（就地改写）。</param>
    /// <param name="registrations">已校验的注册项。</param>
    /// <remarks>
    /// 没有观察者能看见"已释放但未重新注册"的中间态。路由集合的唯一修改点也是
    /// <c>llm/adapters-updated</c> 的发布点，于是 <c>replace</c> 与首次注册宣告得一模一样。
    /// </remarks>
    internal void CommitRoutes(HashSet<string> owned, IReadOnlyList<AdapterRegistration> registrations)
    {
        foreach (var provider in owned)
        {
            _adapters.Remove(provider);
        }

        owned.Clear();

        foreach (var registration in registrations)
        {
            Set(_adapters, registration.Provider.Id, registration);
            owned.Add(registration.Provider.Id);
        }

        EmitAdaptersUpdated();
    }

    /// <summary>描述有适配器的 provider 路由。</summary>
    /// <returns>按注册顺序排列的展示元数据。</returns>
    [RemoteMethod]
    public IReadOnlyList<LlmProviderInfo> ListProviders()
    {
        var providers = new List<LlmProviderInfo>(_adapters.Count);
        foreach (var registration in _adapters.Values)
        {
            // LlmProviderInfo 是不可变记录，不需要再复制一层。
            providers.Add(registration.Provider);
        }

        return providers;
    }

    /// <summary>解析一条已注册路由的适配器。</summary>
    /// <param name="provider">provider 路由。</param>
    /// <returns>那个注册项。</returns>
    /// <exception cref="LlmError">没有适配器注册在这条路由上。</exception>
    public AdapterRegistration Registration(string provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        if (!_adapters.TryGetValue(provider, out var registration))
        {
            throw new LlmError(
                $"no adapter registered for provider \"{provider}\"",
                LlmServiceErrorCodes.NoAdapter);
        }

        return registration;
    }

    /// <summary>解析一条路由注册时捕获的重试策略。</summary>
    /// <param name="provider">要查看的已注册路由。</param>
    /// <returns>已套上常规默认值的 provider 自有策略。</returns>
    public ResolvedRetryPolicy ProviderRetryPolicy(string provider) => Registration(provider).RetryPolicy;

    /// <summary>解析一条精确路由的 provider 侧请求图片计价。</summary>
    /// <param name="provider">请求头里点名的 provider 路由。</param>
    /// <param name="model">同一个请求头里点名的精确模型 id。</param>
    /// <returns>路由自有的图片计价；没声明或没注册时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>未注册的 provider 降级成 <see langword="null"/> 而不是抛错</b>：调用方在给
    /// **持久历史**计价，而那条历史所属的路由可能早就卸载了。
    /// 因为一条已经不存在的路由而让整次计价失败，会让会话读不回来。
    /// </remarks>
    public ILlmImageRequestPricing? ImageRequestPricing(string provider, string model) =>
        _adapters.TryGetValue(provider, out var registration)
            ? registration.Adapter.ImageRequestPricing(provider, model)
            : null;

    /// <summary>解析一条精确已注册模型路由的图片投影。</summary>
    /// <param name="provider">已注册的 provider 路由。</param>
    /// <param name="model">精确模型 id。</param>
    /// <param name="image">归一化后的图片引用。</param>
    /// <returns>适配器请求序列化时使用的尺寸与字节目标。</returns>
    public ImageRequestTarget ImageRequestTarget(string provider, string model, ImageAttachmentRef image) =>
        Registration(provider).Adapter.ImageRequestTarget(provider, model, image);

    /// <summary>解析一个持久文件引用在**当前执行环境**里贡献给每条请求的精确文本。</summary>
    /// <param name="reference">模型历史里的持久逐字文件引用。</param>
    /// <returns>与适配器 dispatch 时使用的同一份确定性句柄文本。</returns>
    public string FileRequestText(FileAttachmentRef reference) =>
        ContentProjections.FileHandleText(reference, FileReadPath(reference));

    // ── 可配置 provider 目录 ────────────────────────────────────────────────

    /// <summary>声明一批适配器插件可以通过配置激活的 provider 路由。</summary>
    /// <param name="entries">这个插件拥有的每一条可配置 provider。</param>
    /// <returns>一个能撤下全部条目、也能原子替换它们的句柄。</returns>
    /// <exception cref="LlmError">空集、非法条目、或已被任何注册声明过的 provider。</exception>
    /// <remarks>
    /// <b>全或无同样适用</b>：一个条目被拒时其余条目一个都不进目录。
    /// 边校验边写会让"我在设置里加了一个 provider"变成"加了一半"。
    /// </remarks>
    public DirectoryRegistrationHandle RegisterConfigurableProviders(
        IReadOnlyList<LlmConfigurableProvider> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var held = new List<LlmConfigurableProvider>();
        var disposed = false;

        // 先把候选集合整体校验完再发布。被拒的候选让当前条目原样留着，
        // 这正是 replace 是"交换"而不是"先删后加"的原因。
        void Commit(IReadOnlyList<LlmConfigurableProvider> candidates)
        {
            var detached = new List<LlmConfigurableProvider>(candidates.Count);
            var own = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in held)
            {
                own.Add(entry.Provider);
            }

            foreach (var entry in candidates)
            {
                ArgumentNullException.ThrowIfNull(entry);

                if (string.IsNullOrEmpty(entry.Provider)
                    || string.IsNullOrEmpty(entry.DisplayName)
                    || string.IsNullOrEmpty(entry.SettingsNs))
                {
                    throw new LlmError(
                        "configurable providers need a non-empty provider, displayName, and settingsNs",
                        LlmServiceErrorCodes.InvalidDirectory);
                }

                foreach (var segment in entry.SettingsPath)
                {
                    if (string.IsNullOrEmpty(segment))
                    {
                        throw new LlmError(
                            $"configurable provider \"{entry.Provider}\" has an empty settingsPath segment",
                            LlmServiceErrorCodes.InvalidDirectory);
                    }
                }

                if ((_directory.ContainsKey(entry.Provider) && !own.Contains(entry.Provider))
                    || detached.Exists(seen => string.Equals(seen.Provider, entry.Provider, StringComparison.Ordinal)))
                {
                    throw new LlmError(
                        $"configurable provider \"{entry.Provider}\" is already declared",
                        LlmServiceErrorCodes.DuplicateDirectory);
                }

                detached.Add(DirectoryEntries.Detach(entry));
            }

            foreach (var entry in held)
            {
                _directory.Remove(entry.Provider);
            }

            foreach (var entry in detached)
            {
                Set(_directory, entry.Provider, entry);
            }

            held = detached;
            EmitAdaptersUpdated();
        }

        var handle = new DirectoryRegistrationHandle(Commit, () => disposed);

        handle.Bind(_ctx.Effect(
            () =>
            {
                if (entries.Count == 0)
                {
                    throw new LlmError(
                        "a configurable-provider registration must declare at least one provider",
                        LlmServiceErrorCodes.InvalidDirectory);
                }

                Commit(entries);

                return new Effect.Disposer(() =>
                {
                    disposed = true;
                    foreach (var entry in held)
                    {
                        _directory.Remove(entry.Provider);
                    }

                    held = [];
                    EmitAdaptersUpdated();
                    return ValueTask.CompletedTask;
                });
            },
            "llm.registerConfigurableProviders()"));

        return handle;
    }

    /// <summary>列出每一个已声明的可配置 provider，不论是否已启用。</summary>
    /// <returns>按声明顺序排列的目录项副本。</returns>
    [RemoteMethod]
    public IReadOnlyList<LlmConfigurableProvider> ListConfigurableProviders() =>
        [.. _directory.Values.Select(DirectoryEntries.Detach)];

    // ── 模型发现 ────────────────────────────────────────────────────────────

    /// <summary>替本插件拥有的设置命名空间提供"探查 provider 端点"的能力。</summary>
    /// <param name="settingsNs">这次发现能力服务的设置命名空间。</param>
    /// <param name="discover">探查一个端点，必须尊重传入的取消。</param>
    /// <returns>撤下这次提供能力的句柄。</returns>
    /// <remarks>
    /// <b>为什么键是命名空间而不是 provider 路由：</b>配置界面手里本来就有命名空间
    /// （来自可配置 provider 目录），而**正在被新增的 provider 还没有路由名可以点**。
    /// </remarks>
    public IEffectHandle RegisterModelDiscovery(string settingsNs, ModelDiscovery discover)
    {
        ArgumentNullException.ThrowIfNull(discover);

        return _ctx.Effect(
            () =>
            {
                if (string.IsNullOrEmpty(settingsNs))
                {
                    throw new LlmError(
                        "model discovery needs a non-empty settings namespace",
                        LlmServiceErrorCodes.InvalidDiscovery);
                }

                if (_discoveries.ContainsKey(settingsNs))
                {
                    throw new LlmError(
                        $"model discovery for \"{settingsNs}\" is already registered",
                        LlmServiceErrorCodes.DuplicateDiscovery);
                }

                _discoveries.Add(settingsNs, discover);

                return new Effect.Disposer(() =>
                {
                    _discoveries.Remove(settingsNs);
                    return ValueTask.CompletedTask;
                });
            },
            "llm.registerModelDiscovery()");
    }

    /// <summary>探查一个 provider 端点，问它公布了哪些模型。</summary>
    /// <param name="settingsNs">这次草稿由哪个已注册的发现能力服务。</param>
    /// <param name="request">要用的端点、协议与一次性凭据。</param>
    /// <param name="signal">调用方取消。</param>
    /// <returns>端点公布的模型，按端点顺序去重。</returns>
    /// <exception cref="LlmError">该命名空间没有发现能力，或请求没说明要问什么。</exception>
    /// <remarks>
    /// 请求描述的是一份**草稿**而不是已存储的路由，所以这里既不读也不写设置与凭据：
    /// 调用方自己持有这两者，而回复只是"可以采纳的候选元数据"。
    /// </remarks>
    [RemoteMethod("discoverModels")]
    public async Task<IReadOnlyList<LlmDiscoveredModel>> DiscoverModelsAsync(
        string settingsNs,
        LlmModelDiscoveryRequest request,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_discoveries.TryGetValue(settingsNs, out var discover))
        {
            throw new LlmError(
                $"no model discovery is registered for \"{settingsNs}\"",
                LlmServiceErrorCodes.NoDiscovery);
        }

        // 两者之一就足以说明问什么：适配器认识的路由，或者一个要问的端点。
        // 两个都没有时，这次探查没有任何答案可给。
        if (string.IsNullOrEmpty(request.Provider) && string.IsNullOrEmpty(request.BaseUrl))
        {
            throw new LlmError(
                "model discovery needs a provider route or a baseURL",
                LlmServiceErrorCodes.InvalidDiscovery);
        }

        var discovered = await discover(request, signal).ConfigureAwait(false);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var models = new List<LlmDiscoveredModel>(discovered.Count);
        foreach (var model in discovered)
        {
            if (string.IsNullOrEmpty(model.Id) || !seen.Add(model.Id))
            {
                continue;
            }

            models.Add(new LlmDiscoveredModel
            {
                Id = model.Id,
                Name = model.Name,
                ContextWindow = model.ContextWindow,
                MaxTokens = model.MaxTokens,
                InputModalities = model.InputModalities is null ? null : [.. model.InputModalities],
            });
        }

        return models;
    }

    // ── 模型与调用配置解析 ──────────────────────────────────────────────────

    /// <summary>发现一条已注册 provider 公布的模型。</summary>
    /// <param name="provider">要查看的已注册 provider 路由。</param>
    /// <returns>按适配器偏好排序的脱离模型元数据。</returns>
    /// <exception cref="LlmError">适配器返回了不合法或有重复的模型元数据。</exception>
    /// <remarks>目录成员资格**不约束**核心路由；只有目录驱动的入口才会拿它做限制。</remarks>
    public async Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider)
    {
        var adapter = Registration(provider).Adapter;
        var models = await adapter.ListModelsAsync(provider).ConfigureAwait(false);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LlmModelInfo>(models.Count);
        foreach (var model in models)
        {
            if (!string.Equals(model.Provider, provider, StringComparison.Ordinal)
                || string.IsNullOrEmpty(model.Id)
                || string.IsNullOrEmpty(model.Name)
                || !seen.Add(model.Id))
            {
                throw new LlmError(
                    $"adapter returned invalid or duplicate model metadata for provider \"{provider}\"",
                    LlmServiceErrorCodes.InvalidCatalog);
            }

            result.Add(new LlmModelInfo
            {
                Provider = model.Provider,
                Id = model.Id,
                Name = model.Name,
                Description = model.Description,
                InputModalities = model.InputModalities is null ? null : [.. model.InputModalities],
            });
        }

        return result;
    }

    /// <summary>解析并校验拥有某条精确路由的适配器给出的全部元数据。</summary>
    /// <param name="provider">要查看的已注册 provider 路由。</param>
    /// <param name="model">传给适配器的精确模型 id。</param>
    /// <param name="signal">适配器自有异步查找的可选取消。</param>
    /// <returns>精确模型身份，外加可得的上下文与推理元数据。</returns>
    public async Task<LlmResolvedModelInfo> ResolveModelInfoAsync(
        string provider,
        string model,
        CancellationToken signal = default) =>
        await ResolveModelInfoForAsync(Registration(provider), model, signal).ConfigureAwait(false);

    private async Task<LlmResolvedModelInfo> ResolveModelInfoForAsync(
        AdapterRegistration registration,
        string model,
        CancellationToken signal)
    {
        var resolved = await registration.Adapter
            .ResolveModelAsync(registration.Provider.Id, model, signal)
            .ConfigureAwait(false);
        return NormalizeModelInfo(registration, model, resolved);
    }

    /// <summary>校验并脱离一份适配器返回的精确模型结果。</summary>
    /// <param name="registration">这条元数据所属的注册。</param>
    /// <param name="model">被查询的精确模型 id。</param>
    /// <param name="resolved">适配器返回值。</param>
    /// <returns>已脱离的精确元数据。</returns>
    /// <exception cref="LlmError">
    /// 身份不合、上下文容量非正、默认输出上限非正、推理元数据为空或有重复、
    /// 默认推理强度不在集合里。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>这一串校验不是"防御性编程"，而是适配器契约的可执行版本。</b>
    /// 每条都能指到一个具体的、会上线出事的错法：
    /// 身份不匹配 = 把 A 模型的能力用到 B 模型上；上下文容量非正 = 压缩永远不触发；
    /// 默认推理强度不在集合里 = 调用方永远选不到默认档。
    /// </para>
    /// <para>
    /// <b>与上游的两处形状差异（<c>C083</c>）：</b>
    /// 上游把 <c>systemPromptUpdate</c>/<c>toolUpdate</c> 先 widen 成 <see langword="string"/>
    /// 再比对字面量，因为适配器是从 catalog 配置里取文本的；本仓这两个字段是枚举，
    /// 非法取值在反序列化边界（B4）就被拒，于是"取值不对"这条路径在本层不可达。
    /// 同理 <c>description</c> 的"存在但不是字符串"也不可能出现。
    /// </para>
    /// </remarks>
    internal LlmResolvedModelInfo NormalizeModelInfo(
        AdapterRegistration registration,
        string model,
        LlmResolvedModelInfo resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);

        var provider = registration.Provider.Id;

        if (!string.Equals(resolved.Provider, provider, StringComparison.Ordinal)
            || !string.Equals(resolved.Id, model, StringComparison.Ordinal)
            || string.IsNullOrEmpty(resolved.Name))
        {
            throw new LlmError(
                $"adapter returned invalid exact model metadata for provider \"{provider}\" model \"{model}\"",
                LlmServiceErrorCodes.InvalidModelInfo);
        }

        var context = resolved.Context;
        if (context is not null && context.ContextWindow <= 0)
        {
            throw new LlmError(
                $"adapter returned invalid context metadata for provider \"{provider}\" model \"{model}\"",
                LlmServiceErrorCodes.InvalidModelContext);
        }

        // 能力元数据原样穿过：显式的模态省略是**下游 preflight 会据以行动的负能力**
        // （图片准入就是这么判的），所以这里既不补默认值也不把空列表当"未知"。
        var inputModalities = resolved.InputModalities is null ? null : (IReadOnlyList<ModelModality>)[.. resolved.InputModalities];

        var defaultMaxTokens = resolved.DefaultMaxTokens;
        if (defaultMaxTokens is not null && defaultMaxTokens.Value <= 0)
        {
            throw new LlmError(
                $"adapter returned invalid default maxTokens for provider \"{provider}\" model \"{model}\"",
                LlmServiceErrorCodes.InvalidModelMaxTokens);
        }

        var info = new LlmResolvedModelInfo
        {
            Provider = provider,
            Id = model,
            Name = resolved.Name,
            Description = resolved.Description,
            InputModalities = inputModalities,
            Context = context is null ? null : new LlmModelContext(context.ContextWindow),
            DefaultMaxTokens = defaultMaxTokens,
            SystemPromptUpdate = resolved.SystemPromptUpdate,
            ToolUpdate = resolved.ToolUpdate,
        };

        var reasoning = resolved.Reasoning;
        if (reasoning is null)
        {
            return info;
        }

        if (reasoning.Efforts.Count == 0)
        {
            throw new LlmError(
                $"adapter returned invalid reasoning metadata for provider \"{provider}\" model \"{model}\"",
                LlmServiceErrorCodes.InvalidModelReasoning);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var efforts = new List<LlmReasoningEffortInfo>(reasoning.Efforts.Count);
        foreach (var effort in reasoning.Efforts)
        {
            if (effort.Id.IsEmpty || string.IsNullOrEmpty(effort.Name) || !seen.Add(effort.Id.Value))
            {
                throw new LlmError(
                    $"adapter returned invalid or duplicate reasoning effort metadata for provider \"{provider}\" model \"{model}\"",
                    LlmServiceErrorCodes.InvalidModelReasoning);
            }

            efforts.Add(new LlmReasoningEffortInfo(effort.Id, effort.Name, effort.Description));
        }

        if (reasoning.DefaultEffort is { } defaultEffort && !seen.Contains(defaultEffort.Value))
        {
            throw new LlmError(
                $"adapter returned an unknown default reasoning effort for provider \"{provider}\" model \"{model}\"",
                LlmServiceErrorCodes.InvalidModelReasoning);
        }

        return info with
        {
            Reasoning = new LlmModelReasoningInfo(efforts, reasoning.DefaultEffort),
        };
    }

    /// <summary>按一条已注册路由校验对话调用配置，并物化适配器配置的默认值。</summary>
    /// <param name="config">provider/模型路由与可选请求控制。</param>
    /// <param name="signal">适配器自有能力查找的可选取消。</param>
    /// <returns>只在需要物化默认值时才返回脱离的新配置。</returns>
    /// <exception cref="LlmError">请求的推理强度这条路由不支持。</exception>
    /// <remarks>
    /// <b>不支持的显式强度在 provider I/O 之前就拒</b>，且**不夹逼、不改名**。
    /// 把 <c>max</c> 悄悄降成 <c>high</c> 会让用户以为自己在用更强的档位。
    /// </remarks>
    public async Task<LlmCallConfig> ResolveCallConfigAsync(
        LlmCallConfig config,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var resolved = await ResolveCallForAsync(Registration(config.Provider), config, signal)
            .ConfigureAwait(false);
        return resolved.Config;
    }

    private async Task<(LlmCallConfig Config, LlmModelContext? Context, LlmResolvedModelInfo ModelInfo)>
        ResolveCallForAsync(AdapterRegistration registration, LlmCallConfig config, CancellationToken signal)
    {
        var info = await ResolveModelInfoForAsync(registration, config.Model, signal).ConfigureAwait(false);
        return ResolveCallWithInfo(config, info);
    }

    /// <summary>拿一份已绑定的精确模型结果校验请求控制。</summary>
    /// <param name="config">调用配置。</param>
    /// <param name="info">已绑定的精确模型元数据。</param>
    /// <returns>解析后的配置、上下文（若有）与所用元数据。</returns>
    /// <exception cref="LlmError">请求的推理强度这条路由不支持。</exception>
    /// <remarks>
    /// 物化顺序是契约：**先**把 <c>maxTokens</c> 补上，**再**处理推理强度。
    /// 反过来的话，<c>configure</c> 回调里判断"调用方有没有给 maxTokens"时
    /// 看到的就已经是补过的值，于是"这是适配器默认"这条信息丢了。
    /// </remarks>
    internal (LlmCallConfig Config, LlmModelContext? Context, LlmResolvedModelInfo ModelInfo)
        ResolveCallWithInfo(LlmCallConfig config, LlmResolvedModelInfo info)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(info);

        var defaulted = config.MaxTokens is null && info.DefaultMaxTokens is not null
            ? config with { MaxTokens = info.DefaultMaxTokens }
            : config;

        var reasoning = info.Reasoning;
        var requested = defaulted.ReasoningEffort;
        var resolvedConfig = defaulted;

        if (reasoning is null)
        {
            if (requested is not null)
            {
                throw new LlmError(
                    $"provider \"{config.Provider}\" model \"{config.Model}\" does not support reasoning effort \"{requested.Value.Value}\"",
                    LlmServiceErrorCodes.UnsupportedReasoningEffort);
            }
        }
        else
        {
            var effective = requested ?? reasoning.DefaultEffort;
            if (effective is { } effort)
            {
                if (!reasoning.Efforts.Any(candidate => candidate.Id == effort))
                {
                    throw new LlmError(
                        $"provider \"{config.Provider}\" model \"{config.Model}\" does not support reasoning effort \"{effort.Value}\"",
                        LlmServiceErrorCodes.UnsupportedReasoningEffort);
                }

                if (requested != effective)
                {
                    resolvedConfig = defaulted with { ReasoningEffort = effective };
                }
            }
        }

        return (resolvedConfig, info.Context, info);
    }

    /// <summary>在当前适配器注册下解析一次调用。</summary>
    /// <param name="config">provider/模型路由与可选的具体请求控制。</param>
    /// <param name="signal">适配器自有能力查找的可选取消。</param>
    /// <param name="configure">纯控制选择，在套默认值与校验之前调用一次。</param>
    /// <returns>已准备的配置与绑定在这一次注册上的流入口。</returns>
    /// <remarks>
    /// <para>
    /// 返回的一次性句柄**保持这次注册**跨越日志与 dispatch，于是热重载没法把
    /// 一个适配器的能力结果与另一个适配器的端点拼起来。
    /// </para>
    /// <para>
    /// <b>取消检查有三处</b>（进来时、适配器返回后、<paramref name="configure"/> 之后），
    /// 因为这三段之间都可能耗掉真实时间。只查一处的话，取消之后仍然会走完剩下的流程，
    /// 而其中最后一段是 <c>configure</c> —— 那是**用户代码**，它可能在取消后做出副作用。
    /// </para>
    /// </remarks>
    public async Task<PreparedLlmCall> PrepareCallAsync(
        LlmCallConfig config,
        CancellationToken signal = default,
        ConfigureCall? configure = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        signal.ThrowIfCancellationRequested();

        var registration = Registration(config.Provider);
        var adapterCall = await registration.Adapter
            .PrepareCallAsync(config.Provider, config.Model, signal)
            .ConfigureAwait(false);
        signal.ThrowIfCancellationRequested();

        var modelInfo = NormalizeModelInfo(registration, config.Model, adapterCall.Model);

        var proposed = configure is null
            ? config
            : LlmCallConfig.FromControls(
                configure(config.ToControls(), modelInfo),
                config.Provider,
                config.Model);
        signal.ThrowIfCancellationRequested();

        var resolved = ResolveCallWithInfo(proposed, modelInfo);
        var resolvedConfig = resolved.Config;

        // "这一项是适配器给的默认值，不是你要求的" —— 只有比较 proposed 才知道。
        var adapterDefaults = new LlmCallConfigAdapterDefaults
        {
            ReasoningEffort = proposed.ReasoningEffort is null && resolvedConfig.ReasoningEffort is not null,
            MaxTokens = proposed.MaxTokens is null && resolvedConfig.MaxTokens is not null,
        };

        var dispatched = false;
        return new PreparedLlmCall(
            resolvedConfig,
            registration.RetryPolicy,
            resolved.Context,
            modelInfo,
            adapterDefaults,
            options =>
            {
                if (dispatched)
                {
                    throw new LlmError(
                        "a prepared LLM call can only be dispatched once",
                        LlmServiceErrorCodes.InvalidPreparedCall);
                }

                if (!options.ToCallConfig().Equals(resolvedConfig))
                {
                    throw new LlmError(
                        "prepared LLM call config changed before adapter dispatch",
                        LlmServiceErrorCodes.InvalidPreparedCall);
                }

                dispatched = true;
                return StreamWithRegistration(
                    options,
                    new PreparedDispatch(registration, resolvedConfig, modelInfo, adapterCall.StreamAsync));
            });
    }

    // ── 流式调用 ────────────────────────────────────────────────────────────

    /// <summary>把一次模型调用流式输出成原始 chunk（token 级增量）。</summary>
    /// <param name="options">完整请求；<see cref="GenerateOptions.Provider"/> 决定用哪个适配器。</param>
    /// <returns>chunk 流，可能被 <c>llm/stream</c> 监听器包过。</returns>
    /// <remarks>
    /// <para>
    /// <b>重放状态只在"同一个适配器实例同时拥有历史 provider 与目标 provider"时保留。</b>
    /// 换句话说：换了适配器就不能把上一家 provider 的私有元数据发给下一家——
    /// 它可能被误读成另一种含义，而两家的字段名往往真的撞。
    /// </para>
    /// <para>
    /// 适配器的选择、dispatch 与迭代失败都会变成终态 <c>error</c> 或 <c>aborted</c> finish chunk；
    /// 中间件、嵌套调用、清理与消费方的失败**照常抛出**。两者的区别是刻意的：
    /// 前者是"provider 那边出事了"，后者是"我们自己写错了"。
    /// </para>
    /// </remarks>
    public IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return StreamWithRegistration(options, prepared: null);
    }

    private IAsyncEnumerable<StreamChunk> StreamWithRegistration(
        GenerateOptions options,
        PreparedDispatch? prepared)
    {
        var result = _ctx.Waterfall(StreamEvent, [options], () => AdapterStream(options, prepared));

        // 上游这里返回的就是监听器给的 AsyncIterable；监听器忘了调 next() 会得到 undefined，
        // 而 `for await (undefined)` 在 JS 里是 TypeError。本仓同样在"交给消费方之前"就抛，
        // 而不是让一个 null 流到下游再炸。
        return result as IAsyncEnumerable<StreamChunk>
            ?? throw new InvalidOperationException(
                "llm/stream waterfall returned no chunk stream: a listener neither called next() nor yielded chunks");
    }

    /// <summary>适配器边界的最终形态：选择、dispatch、迭代的失败收敛成**一个**终态 chunk。</summary>
    /// <param name="options">请求。</param>
    /// <param name="prepared">已准备、已绑定的 dispatch 上下文（直接 <see cref="StreamAsync"/> 时为 <see langword="null"/>）。</param>
    /// <returns>chunk 流。</returns>
    /// <remarks>
    /// <para>
    /// <b>三段失败、一个出口。</b> 上游注释写得很清楚：适配器选择、dispatch、迭代构造与迭代本身
    /// 的失败都变成终态失败 chunk；中间件与消费方的失败仍然抛出。实现这条的难点不是捕获，
    /// 而是<b>别把 <c>yield</c> 放进被捕获的那段 <c>try</c> 里</b>——
    /// 放进去之后，消费方在 <c>yield</c> 之后的抛错会被当成"适配器失败"吞成 chunk，
    /// 于是真正的 bug 变成一个看起来很正常的错误 finish。
    /// </para>
    /// <para>
    /// <b>迭代器的释放也是契约。</b> 没跑完就退出（消费方提前 break、或者抛错）时，
    /// 必须把内层枚举器收掉——否则适配器那边的连接/定时器就一直挂着。
    /// 跑完的那条路径**不**释放：C# 的异步迭代器在返回 <see langword="false"/> 之前
    /// 已经把自己的 <c>finally</c> 跑完了。
    /// </para>
    /// </remarks>
    private async IAsyncEnumerable<StreamChunk> AdapterStream(
        GenerateOptions options,
        PreparedDispatch? prepared)
    {
        IAsyncEnumerator<StreamChunk>? iterator = null;
        StreamChunk? startFailure = null;

        try
        {
            var registration = prepared?.Registration ?? Registration(options.Provider);
            var adapter = registration.Adapter;

            LlmResolvedModelInfo modelInfo;
            LlmCallConfig resolvedConfig;
            Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> dispatch;

            if (prepared is null)
            {
                var adapterCall = await adapter
                    .PrepareCallAsync(options.Provider, options.Model, options.Signal)
                    .ConfigureAwait(false);
                modelInfo = NormalizeModelInfo(registration, options.Model, adapterCall.Model);
                resolvedConfig = ResolveCallWithInfo(options.ToCallConfig(), modelInfo).Config;
                dispatch = adapterCall.StreamAsync;
            }
            else
            {
                modelInfo = prepared.ModelInfo;
                resolvedConfig = prepared.Config;
                dispatch = prepared.Dispatch;
            }

            if (prepared is not null && !options.ToCallConfig().Equals(resolvedConfig))
            {
                throw new LlmError(
                    "prepared LLM call config changed before adapter dispatch",
                    LlmServiceErrorCodes.InvalidPreparedCall);
            }

            var resolvedOptions = options.ToCallConfig().Equals(resolvedConfig)
                ? options
                : options.WithConfig(resolvedConfig);

            // 文件永远不原样 dispatch：每条路由收到的都是句柄文本。
            var projectedMessages = resolvedOptions.Messages;
            if (projectedMessages.Any(message => ContentProjections.ContentHasFile(message.Content)))
            {
                projectedMessages = ContentProjections.ProjectFilesToText(projectedMessages, FileReadPath);
            }

            if (modelInfo.InputModalities is not null
                && !ModelModalities.Contains(modelInfo.InputModalities, ModelModality.Image)
                && projectedMessages.Any(message => ContentProjections.ContentHasImage(message.Content)))
            {
                projectedMessages = ContentProjections.ProjectImagesForTextModel(projectedMessages);
            }

            // 工具变化在每条路由上都被记录；路由声明的模式决定它收到哪一半。
            var projectedTools = ContentProjections.ProjectToolUpdates(
                projectedMessages,
                resolvedOptions.Tools,
                modelInfo.ToolUpdate,
                resolvedOptions.ToolHistory);
            projectedMessages = projectedTools.Messages;

            var projectedOptions = resolvedOptions;
            if (!ReferenceEquals(projectedMessages, resolvedOptions.Messages)
                || !ReferenceEquals(projectedTools.Tools, resolvedOptions.Tools))
            {
                projectedOptions = resolvedOptions with
                {
                    Messages = projectedMessages,
                    Tools = projectedTools.Tools ?? resolvedOptions.Tools,
                };
            }

            var stream = dispatch(ForAdapter(projectedOptions, adapter));

            // **枚举器拿 CancellationToken.None，不拿 options.Signal。**
            // 上游的 AsyncIterable 根本没有"迭代时传令牌"这个概念，取消由适配器自己
            // 从 options.signal 上读。这里若顺手把 signal 传进去，会额外得到一条
            // 上游没有的取消通道：适配器没处理 signal 时，取消会以枚举器抛
            // OperationCanceledException 的形式出现，于是"流自己结束"被改写成"被取消"。
            iterator = stream.GetAsyncEnumerator(CancellationToken.None);
        }
        catch (Exception error)
        {
            startFailure = AdapterFailureChunk(error, options.Signal);
        }

        if (startFailure is not null)
        {
            yield return startFailure;
            yield break;
        }

        var completed = false;
        try
        {
            while (true)
            {
                StreamChunk? item = null;
                StreamChunk? iterationFailure = null;
                var done = false;

                try
                {
                    if (await iterator!.MoveNextAsync().ConfigureAwait(false))
                    {
                        item = iterator.Current;
                    }
                    else
                    {
                        done = true;
                    }
                }
                catch (Exception error)
                {
                    // 这里不能 yield：`yield` 在 catch 块里既非法、也正好是上面说的那个错法。
                    iterationFailure = AdapterFailureChunk(error, options.Signal);
                }

                if (iterationFailure is not null)
                {
                    // 迭代器已经坏了，别再去 Dispose 它——上游同样先置 completed 再交出失败。
                    completed = true;
                    yield return iterationFailure;
                    yield break;
                }

                if (done)
                {
                    completed = true;
                    yield break;
                }

                // 在适配器那段 try 之外交出 chunk：消费方/中间件从这一行恢复的失败必须照常抛出。
                yield return item!;
            }
        }
        finally
        {
            if (!completed)
            {
                await iterator!.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>把一次适配器抛出转成流协议的终态结果。</summary>
    /// <param name="error">适配器抛出的值。</param>
    /// <param name="signal">本次请求的取消令牌。</param>
    /// <returns>一个终态 finish chunk。</returns>
    /// <remarks>
    /// <b>判据是"取消还是错误"，两条任一成立即取消</b>：调用方令牌已取消，
    /// 或者归一化后的码是 <see cref="LlmErrorCodes.Aborted"/>。
    /// 两条都要看——适配器可能自己发现取消（码是 ABORTED）而调用方令牌还没翻，
    /// 也可能反过来（令牌翻了但适配器抛的是传输错误）。
    /// </remarks>
    private static StreamChunk AdapterFailureChunk(Exception error, CancellationToken signal)
    {
        var failure = AdapterFailures.Normalize(error);
        var aborted = signal.IsCancellationRequested
            || string.Equals(failure.Code, LlmErrorCodes.Aborted, StringComparison.Ordinal);

        return new FinishChunk(aborted ? new AbortedFinish(failure) : new ErrorFinish(failure));
    }

    /// <summary>剥掉那些"历史 provider 不归本适配器所有"的重放状态。</summary>
    /// <param name="options">请求。</param>
    /// <param name="adapter">即将 dispatch 的适配器。</param>
    /// <returns>原请求，或一份剥过的副本（无变化时返回**原引用**）。</returns>
    /// <remarks>
    /// 判据是**适配器实例**而不是 provider 名：同一家 provider 可能被两个适配器实例服务
    /// （一次热重载就会这样），而重放元数据是实例私有的。
    /// </remarks>
    private GenerateOptions ForAdapter(GenerateOptions options, LlmAdapter adapter)
    {
        var messages = new List<IRequestMessage>(options.Messages.Count);
        var changed = false;

        foreach (var message in options.Messages)
        {
            if (message is AssistantMessage { Source: ModelMessageSource { ReplayState: not null } source } assistant
                && !OwnsReplayState(source.Provider, adapter))
            {
                // **必须重建消息，不能用 `with`。** `Message.Source` 是从构造函数带进来的
                // `Origin` 派生出来的只读属性，不可赋值——上游能直接 spread 出一个新对象，
                // 本仓只能走构造函数。内容块列表照旧共享（上游的 spread 也不深拷它）。
                messages.Add(new AssistantMessage(
                    assistant.Id,
                    assistant.Content,
                    source with { ReplayState = null }));
                changed = true;
                continue;
            }

            messages.Add(message);
        }

        return changed ? options with { Messages = messages } : options;
    }

    private bool OwnsReplayState(string provider, LlmAdapter adapter) =>
        _adapters.TryGetValue(provider, out var owner) && ReferenceEquals(owner.Adapter, adapter);

    /// <summary>解析一个持久文件引用在当前执行世界里的读取路径。</summary>
    /// <param name="reference">持久文件引用。</param>
    /// <returns>进程内可读路径；解析不出来时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// 上游走两步：<c>ctx.get('attachments')?.fileHostPath(ref)</c>（畸形引用会让它抛，
    /// 抛了就当"没有路径"，免得一条坏引用毁掉之后所有请求），
    /// 再 <c>ctx.get('fs')?.processPathFromHostPath(hostPath)</c>。
    /// </para>
    /// <para>
    /// <b>本仓此刻恒返回 <see langword="null"/>，这是能力缺口而不是简化（<c>C080</c>）：</b>
    /// 附件服务（B6）与文件系统服务（B2）都还没移植。行为后果是文件句柄文本里不带路径。
    /// 这恰好等于上游"附件服务没挂载"这个真实部署形态的行为，
    /// 所以它不是"先写个假的糊过去"，而是**当前组装体的真实状态**。
    /// </para>
    /// </remarks>
    /// <summary>两步解析一个附件在当前执行世界里可读的路径（`C083`）。</summary>
    /// <remarks>
    /// 先问 attachments 服务"字节在宿主哪里"，再问 fs 服务"宿主路径映射到执行世界哪条路径"。
    /// 任一步没有答案就回 <see langword="null"/>——那与上游两个基类默认同时生效的部署形态一致，
    /// 投影器会给出"当前环境无法访问"那一句，而不是悄悄暴露宿主绝对路径。
    /// </remarks>
    private string? FileReadPath(FileAttachmentRef reference)
    {
        var hostPath = _ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false)
            ?.FileHostPath(reference);
        return hostPath is null
            ? null
            : _ctx.Get<FileSystem>(FileSystem.ServiceName, strict: false)
                ?.ProcessPathFromHostPath(hostPath);
    }

    /// <summary>通知拓扑观察者，但不让一个坏监听器否决这次提交。</summary>
    /// <remarks>
    /// <b>这里刻意不用普通的 <c>emit</c>。</b> 普通 emit 是"逐个调用"，第一个监听器抛错，
    /// 后面的就不会跑——而注册表的通知是**非否决**的：它描述一件已经发生的事，
    /// 观察者失败不能让它回退（commit 已经写进表了，回退只会让表和通知都不一致）。
    /// 上游为此绕开 <c>ctx.emit</c> 直接逐个 try/catch；本仓用
    /// <see cref="EventService.EmitContained"/> 表达同一件事。
    /// </remarks>
    private void EmitAdaptersUpdated() =>
        _ctx.Events.EmitContained(_ctx, AdaptersUpdatedEvent, WarnAdaptersListenerFailure);

    private void WarnAdaptersListenerFailure(Exception error)
    {
        _ctx.Logger.Log(LogLevel.Warning, "llm: an llm/adapters-updated listener failed");
        _ctx.Logger.Error(error);
    }

    /// <summary>写进有序映射：键存在就原位替换（保持位置），不存在才追加。</summary>
    /// <remarks>
    /// 直接 <c>map[key] = value</c> 在 <see cref="OrderedDictionary{TKey,TValue}"/> 上
    /// 遇到新键会抛，而 JS 的 <c>Map.set</c> 会追加。这个方法把两条语义对齐一处，
    /// 顺带保证"重新注册同一条路由不会把它挪到列表末尾"。
    /// </remarks>
    private static void Set<TValue>(OrderedDictionary<string, TValue> map, string key, TValue value)
    {
        if (map.ContainsKey(key))
        {
            map[key] = value;
        }
        else
        {
            map.Add(key, value);
        }
    }
}
