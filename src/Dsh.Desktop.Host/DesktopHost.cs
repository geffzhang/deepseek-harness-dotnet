namespace Dsh.Desktop.Host;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Approval;
using Dsh.Attachment.Local;
using Dsh.Boot.Host;
using Dsh.Commands;
using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Fs.ObservationPolicy;
using Dsh.Infra;
using Dsh.Infra.Host;
using Dsh.Llm;
using Dsh.Loader;
using Dsh.PermissionPresets;
using Dsh.Rpc.Host;
using Dsh.Sandbox;
using Dsh.Sandbox.Policy;
using Dsh.Sdk;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.Session.Persistence.Jsonl;
using Dsh.SessionQuery;
using Dsh.Tools;
using Dsh.Tools.Fs;
using Dsh.WorkingDirectory;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>一次桌面启动的结果。</summary>
/// <param name="Context">装好的核心上下文（视图层只读地订阅它）。</param>
/// <param name="Workspace">这次启动的工作区根（`fs-local` 的 cwd）。</param>
/// <param name="Tools">注册进 `tools` 服务的工具名（按字典序）。</param>
/// <remarks>
/// <b>交出去的是名字而不是数目。</b> 视图层要显示"有哪几个工具"，而数目对、名字错
/// （三个别名或三条重复）同样能让 `Count == 3` 成立——那种表模型用不了。
/// </remarks>
public sealed record DesktopBootResult(
    Context Context,
    string Workspace,
    IReadOnlyList<string> Tools,
    IEffectHandle? SubagentProviders = null,
    CommandRegistry? Commands = null)
{
    /// <summary>工具数（上游没有这一格，为判据与显示方便而留）。</summary>
    public int ToolCount => Tools.Count;
}

/// <summary>
/// 桌面宿主的启动装配（`C396` / P2）：把核心装进**这个进程**，交给视图层一个 `Context`。
/// </summary>
/// <remarks>
/// <para>
/// <b>它走的是与 CLI 同一条 `Boot.RunAsync`。</b> 桌面与 headless 共用一套装配，差别只在
/// 谁订阅事件、谁画界面——这正是 `22-octopus-reference.md` 的第二条判断（双模式共用一个会话）
/// 在本仓的落地方式：**不是两套启动，是一套启动两个前端**。
/// </para>
/// <para>
/// <b>P2.0 只装到"能跑工具"为止</b>：本地后端 ＋ 观测策略 ＋ 三个文件工具。模型提供方
/// （LLM）与审批链路在 P2.1／P2.2——先把"宿主能把核心装起来并读到真实数据"这条钉死，
/// 再往上加会用到网络与投影的部件。
/// </para>
/// </remarks>
public static class DesktopHost
{
    /// <summary>在指定工作区上装起核心。</summary>
    /// <param name="workspace">工作区根（必须是已存在的绝对路径）。</param>
    /// <param name="configPath">配置文件的绝对路径（本片只要求它存在）。</param>
    /// <returns>启动结果。</returns>
    /// <exception cref="ArgumentException"><paramref name="workspace"/> 非绝对路径。</exception>
    public static Task<DesktopBootResult> StartAsync(string workspace, string configPath) =>
        StartAsync(workspace, configPath, new DesktopHostOptions());

    /// <summary>在指定工作区上装起核心（带可注入的模型适配器）。</summary>
    /// <param name="workspace">工作区根（必须是已存在的绝对路径）。</param>
    /// <param name="configPath">配置文件的绝对路径（本片只要求它存在）。</param>
    /// <param name="options">装配的可注入部分。</param>
    /// <returns>启动结果。</returns>
    /// <exception cref="ArgumentException"><paramref name="workspace"/> 非绝对路径。</exception>
    public static async Task<DesktopBootResult> StartAsync(
        string workspace, string configPath, DesktopHostOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(workspace);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(configPath);

        if (!Path.IsPathFullyQualified(workspace))
        {
            throw new ArgumentException("workspace must be an absolute path", nameof(workspace));
        }

        // 配置文件在这一片只是 Boot 的必填项；插件表是我们显式登记的三件——
        // **不读用户配置**，这样"桌面装了什么"在代码里一眼可见（插件表即真相）。
        //
        // ⚠️ **空配置是一个数组 `[]`，不是对象 `{}`。** dsh 的入口文件是"条目数组"，
        //    写成 `{}` 会被 `cordis:include` 拒（`config file must be a top-level array of entries`），
        //    而那个失败发生在启动最早期——症状是"桌面起不来"，看不出跟配置形状有关。
        if (!File.Exists(configPath))
        {
            // 父目录也要建：`WriteAllTextAsync` 不会替你建目录，
            // 而"第一次启动"的配置路径常常落在一个还不存在的 `~/.dsh/` 下面。
            var directory = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(directory))
            {
                _ = Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(configPath, "[]\n").ConfigureAwait(false);
        }

        // ⚠️ **`systemPrompt` 必须最先装（`C397`）。** `ToolRuntime` 声明依赖 `systemPrompt`，
        //    而"依赖没齐"在 cordis 里**不是错误**：那个 fiber 停在 PENDING、`AwaitAsync()` 照常返回、
        //    `ctx.Get("tools")` 读回 null。症状是"宿主起来了、一个工具都没有"，而代码看着完全正常。
        //    这也是本仓 `Dsh.SystemPrompt` 补了 `Plugin` 入口的原因——没有它这个服务根本装不上。
        //
        // ⚠️ 随后 `tools` 必须先于 `tool-fs`：后者 `Apply` 时就要读 `tools` 服务并**响亮失败**。
        var plugins = new PluginTable()
            .Register(PromptService.ServiceName, PromptService.Plugin)
            .Register("tools", ToolRuntime.Plugin)
            .Register("fs-local", LocalFileSystem.Plugin)
            .Register("fs-observation-policy", FsObservationPolicy.Plugin)
            .Register("tool-fs", FsTools.Plugin)
            .Register(SessionStore.ServiceName, SessionStore.Plugin)
            .Register(SessionProjectionRegistry.ServiceName, SessionProjectionRegistry.Plugin)
            .Register(SessionObservationReader.ServiceName, SessionObservationReader.Plugin)
            .Register(SessionHistoryReader.ServiceName, SessionHistoryReader.Plugin)
            .Register(SubagentCatalogQuery.ServiceName, SubagentCatalogQuery.Plugin)
            .Register("working-directory", WorkingDirectoryService.Plugin)
            .Register(AgentRegistry.ServiceName, AgentRegistry.Plugin)
            .Register(SubagentRuntime.ServiceName, SubagentRuntime.Plugin)
            .Register(SubagentControlTools.ServiceName, SubagentControlTools.Plugin)
            .Register(SubagentListAgents.ServiceName, SubagentListAgents.Plugin)
            .Register(DesktopSubagent.Name, DesktopSubagent.Apply)
            .Register(SubagentWaiter.ServiceName, SubagentWaiter.Plugin)
            .Register(AgentLoop.ServiceName, AgentLoop.Plugin);


        var files = new PhysicalFileSystem();
        var ctx = await Boot.RunAsync(new BootOptions
        {
            BinName = "dsh-desktop",
            AbsoluteConfigPath = configPath,
            Plugins = plugins,
            Files = files,
            Clock = SystemClock.Instance,
        }).ConfigureAwait(false);

        // ⚠️ `BootOptions.Files` 只给装载器读配置用，不挂到 ctx；工作目录的 ensure
        //    和装配期钩子按 `files` 这个服务名找它，必须显式 Provide（C315）。
        _ = ctx.Provide(WorkingDirectoryService.FileSystemServiceName, files);

        // ⚠️ 生产 lookup 注册表要早于任何注册者（C081/C119）；只装 provider 不装表等于没装。
        _ = LookupRegistry.Install(ctx);

        // ⚠️ 转发事件：真源是 Cordis 事件系统，代理按上游 allowlist 订阅 emit 半边。
        var remoteEvents = new RemoteEventBroker();
        _ = ctx.Provide(RemoteEventBridge.ServiceName, remoteEvents);
        _ = RemoteEventBridge.Install(
            ctx,
            remoteEvents,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        // ⚠️ SDK 图片存储是生产服务，不让 SdkServer 在运行时猜一个临时目录。
        _ = ctx.Provide(
            SdkDirectoryImageStore.ServiceName,
            new SdkDirectoryImageStore(Path.Combine(workspace, ".sdk", "images")));

        // ⚠️ **`Plugins` 表只是"按名字可用的插件来源"，不装东西。** 装什么由**配置文件**的
        //    条目决定（`cordis:include` 按名字取表里那一项）——空配置 `[]` 等于"一个都不装"。
        //    P2.0 第一版就是踩在这里：`plugins` 登记了三件、配置是空的，于是 `fs` 与 `tools`
        //    两个服务都不在场，而启动**一声不响地成功**。
        //
        //    这一片不写条目格式，改为**在代码里显式挂载**：装配顺序因此一眼可见，
        //    也不需要先学会配置语法。等 P2.1 接了用户配置，再改成"配置驱动 + 这张表"。
        _ = await ctx.Plugin(PromptService.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(LocalFileSystem.Plugin, new LocalFileSystemConfig(workspace))
            .AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(FsTools.Plugin).AwaitAsync().ConfigureAwait(false);
        // ⚠️ 上游 tool-working-directory 是独立插件；桌面要让用户/模型能看到并执行
        //    working_directory，必须单独挂（C315 的最后一格）。
        _ = await ctx.Plugin(WorkingDirectoryTools.Plugin).AwaitAsync().ConfigureAwait(false);

        // ⚠️ **审批缝 → 升级通道的桥（`C394`）**：只在组合真的装了 `approval` 时才装。
        //    没有审批通道时不装替身，`EscalationRules.ApproveAsync` 会明确拒绝升级——
        //    那比"没人问过就放行"安全得多。
        // ⚠️ **即使没有审批缝也装桥**（`C402`）：那时结论是 `Unavailable`，
        //    `EscalationRules.ApproveAsync` 会失败关闭，而界面仍看得到"问过但没人答"。
        var approvalFeed = new DesktopApprovalFeed();
        _ = ctx.Provide(DesktopApprovalFeed.ApprovalFeedServiceName, approvalFeed);
        IEscalationApprover? innerApprover = null;
        if (ctx.Get<IToolApprovalSeam>(ToolRuntime.ApprovalServiceName, strict: false) is { } approval)
        {
            innerApprover = new ToolApprovalEscalationApprover(approval);
        }

        _ = ctx.Provide(
            FsSandboxController.ApproverServiceName,
            new DesktopApprovalBridge(innerApprover, approvalFeed));

        // ⚠️ **`AgentLoop.Plugin` 声明了六个 inject 依赖**（agents／sessions／llm／tools／
        //    systemPrompt／sessionProjections）。少装任意一个，它的 fiber 就**静默停在 PENDING**
        //    ——`AwaitAsync()` 照常返回、`ctx.Get("agentLoop")` 读回 null。
        //    所以下面六件必须在它之前全部 Provide；`tools` 与 `systemPrompt` 在上面已经装好。
        //
        //    `llm` 没有 Plugin：`new LlmRuntime(ctx)` 自己 Provide（构造即注册）。
        //    适配器注册进 **`LlmRuntime` 而不是直接塞给代理**，否则会绕过 `llm/stream` 瀑布。
        //    缺省空表 ⇒ 桌面在没有配提供方时也能起来（只是发一句会失败）——
        //    把"没配模型"做成启动失败会让用户连窗口都看不到。
        // §1093：上游 base bundle 的 `attachment-local` 一行——真附件存储服务必须在
        // `LlmRuntime` 之前挂载（后者在 `attachments` 缺席时会放占位实现，同作用域不能再 Provide）。
        _ = await ctx.Plugin(
            LocalAttachmentStore.Plugin,
            options.Attachments ?? new AttachmentLocalConfig()).AwaitAsync().ConfigureAwait(false);

        var llm = new LlmRuntime(ctx);
        foreach (var registration in options.LlmAdapters)
        {
            _ = llm.RegisterAdapter([registration.Provider], registration.Adapter);
        }

        // ⚠️ 远端服务用独立名字挂，进程内 `llm` 仍是真 LlmRuntime（C081/C082）。
        _ = ctx.Provide(LlmRemoteServiceAdapter.ServiceName, new LlmRemoteServiceAdapter(llm));

        _ = await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(SessionLookupRegistration.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = new AgentPresetComposition(ctx);
        ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!.Register(AgentPresetProjectionUnit.Instance, ctx);

        // ⚠️ **§1211 出货组合三服务**（上游 shipped composition：`approval` 缺省 `ask`、
        //    `sandboxPolicy` 缺省 `workspace-write`、`permissionPresets` 默认预设表）。
        //    顺序有讲究：`sandboxPolicy` 构造时要投影注册表，`permissionPresets` 构造时要
        //    `sandboxPolicy`＋`approval`＋会话存储＋投影注册表——三件都得在 SessionStore/
        //    SessionProjectionRegistry 之后。`approval` 是真审批缝（`IToolApprovalSeam`）：
        //    装上后工具层的"要问人"通道从缺席变在场，桌面 UI 没接应答者之前按上游语义
        //    失败关闭（`Unavailable`），不沉默放行。
        _ = await ctx.Plugin(ApprovalService.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal))
            .AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(
            SandboxPolicyService.Plugin,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["mode"] = SandboxModes.ToWire(SandboxMode.WorkspaceWrite),
                ["workspaceRoot"] = workspace,
            }).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(
            PermissionPresetService.Plugin,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["defaultPreset"] = "workspace-write",
            }).AwaitAsync().ConfigureAwait(false);

        // ⚠️ **§1213 审批应答者**：`ask` 的提问不再无人应答——它经 `desktopApprovalFeed` 发
        //    待决卡片并挂起等答案；桌面 UI（或判据）经 `Answer(id, approved)` 应答。没人应答
        //    时票据一直挂着（上游失败关闭语义由取消信号与宿主卸载收口）。
        _ = new DesktopApprovalAnswerer(ctx, approvalFeed);
        _ = await ctx.Plugin(SessionObservationReader.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(SessionHistoryReader.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(SubagentCatalogQuery.Plugin).AwaitAsync().ConfigureAwait(false);

        // ⚠️ **持久化后端必须在 agent-loop 之前装**（与 `ResumeRoundTripTests` 同序）：
        //    拆 root 时先排干活代理，写句柄还开着；反过来会在卸载时留下未收干的写。
        //    落盘根由调用方给，**不是工作区**——日志是应用私有数据，不该混进用户项目。
        if (options.PersistenceRoot is { } root)
        {
            _ = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(root), new DesktopCatalogFormat());
        }

        // ⚠️ `workingDirectory` 也要装：文件工具在"带代理作用域"的调用里要它解析会话目录。
        // 它 inject `sessionProjections`（构造时注册投影单元），所以必须在投影之后。
        _ = await ctx.Plugin(
            WorkingDirectoryService.Plugin,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [WorkingDirectoryService.DefaultDirectoryKey] = workspace,
            }).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);

        // ⚠️ **§1211 命令注册表与 `/permission` 命令**（§1208 的注册件在此接线；上游 shipped
        //    composition 的 `commands` 面含 `/permission`，经 `commands/execute` 执行 `/permission
        //    <preset>` 切换活代理的权限预设）。本仓 `CommandRegistry` 不是 ctx 服务（沿用
        //    `/goal`／`/compact` 静态 `Register` 先例），实例随宿主作用域存活。
        var commands = new CommandRegistry();
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("the desktop host booted without the agent registry");
        var permissionPresets = ctx.Get<PermissionPresetService>(PermissionPresetService.ServiceName)
            ?? throw new InvalidOperationException("the desktop host booted without the permission presets service");
        _ = PermissionPresetCommand.Register(commands, ctx, permissionPresets, agents);
            _ = await ctx.Plugin(SubagentRuntime.Plugin).AwaitAsync().ConfigureAwait(false);
        _ = await ctx.Plugin(SubagentWaiter.Plugin).AwaitAsync().ConfigureAwait(false);
        // N037 进程内 provider：对齐上游 base bundle 默认装配的 spawn／fork 两件。
        // 注册挂在宿主根作用域，随宿主卸载；与下面外部 provider 配置彼此独立，外部名称不冲突。
        var subagentRuntime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)
            ?? throw new InvalidOperationException("the desktop host booted without the subagent runtime");
        _ = ForkInProcessProvider.Install(subagentRuntime);
        _ = SpawnInProcessProvider.Install(subagentRuntime);
        // N037 Host 设置装配：从桌面 config.json 读取已配置的外部 provider 并注册进
        // SubagentRuntime；没有该条目时是空表，不改变既有启动行为。
        // 句柄交给 DesktopBootResult，设置 UI 热切换时由控制器负责卸载旧注册。
        var subagentProviders = DesktopSubagentProviderSettings.Install(ctx, configPath);
        var settings = new DesktopSubagentSettingsController(ctx, configPath, subagentProviders);
        _ = ctx.Provide(DesktopSubagentSettingsController.ServiceName, settings);
        // N037 Host 模型选择设置服务：每次新顶层会话组合时实时读取 config.json，
        // 使设置 UI 保存 modelSelection 后无需重启宿主即可影响后续会话。
        _ = new SubagentModelSelectionConfig(ctx, () =>
        {
            var accepted = DesktopSubagentModelSelectionCard.Read(configPath);
            return new Dsh.AgentLoop.SubagentModelSelectionSettings(accepted.Enabled,
                accepted.AllowedModels.Select(item => new SubagentRouteDefaults(item.Provider, item.Model)).ToArray());
        });
        _ = ctx.Provide(SubagentPromptRemote.ServiceName, new SubagentPromptRemote(ctx, options.RemoteAccess));

        // ⚠️ 工具层的 `IWorkingDirectorySeam` 现在有真提供者（`C315` 的 ensure 一格）：
        // 它只把代理映射到会话目录并建出目录，不另造第二份状态。
        // ⚠️ 必须显式 Provide：`new` 出来的对象只有被挂进 Context，工具层按服务名才拿得到；
        //    只构造不挂载会让 T2426 全绿而真机仍报 "requires workingDirectory"。
        var directories = ctx.Get<WorkingDirectoryService>(WorkingDirectoryService.ServiceName)
            ?? throw new InvalidOperationException("workingDirectory service was not mounted");
        var ensureFiles = ctx.Get<IFileSystem>(WorkingDirectoryService.FileSystemServiceName, strict: false)
            ?? throw new InvalidOperationException("working-directory ensure requires a file system");
        var workingDirectorySeam = new AgentWorkingDirectorySeam(new WorkingDirectoryAgentSubject(
            directories,
            ensureFiles,
            ctx.Get<IAgentSessionSeam>(ToolRuntime.AgentSessionServiceName, strict: false)));
        _ = ctx.Provide(AgentWorkingDirectorySeam.ServiceName, workingDirectorySeam);

        // ⚠️ **`agentSession` 是这次竖切暴露出来的真缺口（`C393`）。** 工具层从作用域键
        //    （`object`，刻意不依赖 `Dsh.AgentLoop`）取它的活会话；此前这个服务**只有测试夹具装过**，
        //    生产路径零处 Provide。缺它时 `read` 会响亮失败：
        //    "the agentSession service is not mounted; a filesystem call with an agent cannot resolve its session directory"
        //    ——而且工具**确实执行了**，只是结算失败，所以 `meta` 为空、卡片收窄不出来。
        //    映射由宿主提供：工具层不认识代理类型，宿主这层认识。
        _ = AgentSessionService.Install(ctx, static scope =>
            scope is IAgent agent
                ? agent.Session
                : throw new InvalidOperationException(
                    "agentSession was resolved with a scope key that is not an agent"));

        _ = await ctx.Plugin(AgentLoop.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal))
            .AwaitAsync().ConfigureAwait(false);

        // 验收点：宿主必须能读到**核心里的真实数据**，而不是"启动没抛异常"。
        // 一台"装上了但一个工具都看不见"的宿主看起来像启动成功——所以这里要把名字读出来。
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException(
                "the desktop host booted without the tools service; check that systemPrompt is mounted first");

        var names = tools.Schemas()
            .Select(schema => schema.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        // 工厂必须在场。缺依赖时 `AwaitAsync()` 不会报错，所以这里**显式读一次**：
        // 一个"装了但工厂不在"的桌面，发第一句话时才炸，而那时已经过了五道 UI。
        _ = ctx.Get<AgentLoop>(AgentLoop.ServiceName)
            ?? throw new InvalidOperationException(
                "the desktop host booted without the agent-loop factory; check the six inject dependencies");

        return new DesktopBootResult(ctx, workspace, names, subagentProviders, commands);
    }
}
