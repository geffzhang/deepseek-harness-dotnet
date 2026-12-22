using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:155-189` 的 `initialize` 第一格：
/// 线边界参数校验、路径归一、配置快照与线稳定的 serverInfo。
/// </summary>
/// <remarks>
/// <para>
/// **按 §356 只落零依赖的那半边**。上游 `initialize` 后半段还要
/// `hasAdapterFor(provider)` → `ctx.plugin(LlmDeepSeek)` →
/// `llm.resolveCallConfig({provider, model, reasoningEffort, maxTokens})`，
/// 这三步分别依赖适配器注册表、插件装载与调用配置解析；本仓虽有
/// `LlmRuntime`，但「按 SDK 参数解析并验证一条可用路由」这条入口尚未落地，
/// 硬接会同时踩多个缺口 ⇒ 本片跳过，并在 `N016` 里如实记 `gap`。
/// </para>
/// <para>
/// **过渡落点（§391 时点陈述，按 §337 留作历史）**：类型在 `Dsh.Sdk` 命名空间、
/// 文件暂放 `Dsh.Sdk.Protocol` 程序集，目的是复用既有帧层夹具做真入口判据，
/// 不为一个 handler 先造第二个工程与重复的测试脚手架；`Dsh.Sdk` 服务层工程开工时
/// 把文件整体迁过去即可，命名空间不用改。⚠️ 因此「`Dsh.Sdk`／`Dsh.Acp` 服务层
/// 0 个工程」这一事实本片**没有改变**。
/// </para>
/// <para>
/// ⚠️ **【§392 时效标注】上一段已兑现**：文件已整体迁到 `src/Dsh.Sdk/`，
/// 命名空间 `Dsh.Sdk` 一字未改；判据同步迁到 `test/Dsh.Sdk.Tests/`，
/// 帧层夹具按最小面复制一份（跨程序集 `internal` 不可复用）。
/// 从 §392 起「`Dsh.Sdk` 服务层 0 个工程」不再成立（`Dsh.Acp` 仍是 0 个工程）。
/// 本片是**纯迁移**：行为、类型名、七格 fail-loud 与四条判据的断言逐字未改。
/// </para>
/// <para>
/// <b>七格的现状（截至 §637 —— 这是本节唯一该被信任的表述，下面历次"时效标注"是过程记录）。</b>
/// 早期版本此处写"只有 <c>InitializeAsync</c> 有真实实现，其余六格抛
/// <see cref="NotSupportedException"/>"，**那句话已过期**：后续各片逐格接上了业务侧。
/// </para>
/// <list type="table">
/// <listheader><term>wire 方法</term><description>状态</description></listheader>
/// <item><term><c>initialize</c></term>
/// <description><b>已接线</b>：写路由快照 + 置 <c>Initialized</c>，之前先过可选的
/// <see cref="ISdkRouteValidator"/>。</description></item>
/// <item><term><c>session/prompt</c></term>
/// <description><b>已接线</b>：初始化闸门 → 在场判定 → 内容准入
/// （内联图片／canonical base64／<see cref="ISdkImageStore"/>）→ 投递给代理。</description></item>
/// <item><term><c>session/resume</c></term>
/// <description><b>已接线</b>：初始化闸门 → 非空 <c>sessionId</c> 校验 → 目录里取或建。</description></item>
/// <item><term><c>session/working-directory/get</c></term>
/// <description><b>已接线</b>：经 <c>IWorkingDirectorySeam</c> 取有效目录。</description></item>
/// <item><term><c>session/working-directory/set</c></term>
/// <description><b>已接线</b>：校验路径后设置，返回绝对目录。</description></item>
/// <item><term><c>session/wait</c></term>
/// <description><b>⚠️ 大体已接线，仍缺「等子代理」</b>：准入四步（闸门／目录／在场／
/// <c>whenIdle</c>+<c>seq</c> 稳定）都在，**失败表已于 §638 补齐**（写入／清除／读取三格；
/// 一次"代理失败且无后续耐久终点"的 wait 现在会抛出那次失败，`N031` → `resolved`）。
/// 仍按空集处理的是**「等子代理」**（本仓无子代理运行时，`N021`）。
/// <b>它仍不代表完整的子代理等待。</b></description></item>
/// <item><term><c>shutdown</c></term>
/// <description><b>六件事里落了第 ③ 件</b>（§639）：进入 shutting-down 状态、once 合并、
/// 返回 <c>{}</c>、**排空本层自己挂的 5 条订阅**（<see cref="SdkDisposers"/>）、
/// 按上游规则分派排空失败（1 个抛它本身、多个抛 <c>AggregateException</c>）。
/// 仍不做的是那五件**本层结构上不拥有**的：等 pending creations／清会话表／
/// <c>drainDescendants</c>／逐个 <c>handle.dispose()</c>／释放 <c>llmFiber</c>。
/// <b>`{}` 仍不代表完整的资源回收</b>（代理归 <c>AgentRegistry</c>、<c>llm</c> 归宿主）。
/// 见 <c>N020</c>。</description></item>
/// </list>
/// <para>
/// ⚠️ <b>读这张表的方式</b>：前五行是"这条 wire 方法的语义本仓已经落到了它该在的层"；
/// 后两行是"**退化**"——不是没做，是本层做不到，而退化后的行为在<em>当前部署形态下是准确的</em>
/// （没有子代理就是没有孩子要等；不拥有句柄就没有资源可释放），
/// **但不能被当成那两个能力已经存在**。
/// </para>
/// <para>
/// ⚠️ **【§393 时效标注】六个未实现方法现在有了一道共同前置**：上游
/// `server.ts:197`／`:223`／`:241`／`:286` 的 `if (!this.initialized)` 逐字重复四次，
/// 覆盖 `prompt`／`resume`／`wait`／working-directory get＋set 共 **5 个 wire 方法**；
/// `shutdown()`（`:298`）**没有**这道门，是明确例外。本片只落这道零依赖闸门，
/// **六个 handler 的业务实现仍是 `N016` 的 `gap`** —— 闸门放行后照旧
/// `NotSupportedException` fail-loud，绝不静默成功；上游 `resume.spec.ts:197`
/// 的 `"not initialized"` 判据由此补齐后半段（前半段的 wire identity 校验 §390 已落）。
/// </para>
/// <para>
/// ⚠️ **【§394 时效标注】`session/prompt` 现在有了准入半边**：`SessionPromptAsync`
/// 先过初始化闸门，再调 `SdkPromptContent.AdmitAsync` 判别内联图片、解 canonical base64、
/// 委托一次有序的 `ISdkImageStore.SaveImagesAsync`，**然后照旧 `NotSupportedException`
/// fail-loud**。wire 上是显式 `-32603`，不返回 `messageId` —— 准入发生但消息没有投递，
/// 六个 handler 的业务实现与 `durablePromptContent` 的投影结果仍是 `N016` 的 `gap`。
/// 上游 `server.spec.ts:385` 承认「准入是异步边界、之后仍可能失败」，不是虚构情形。
/// </para>
/// <para>
/// ⚠️ **【§395 时效标注】`initialize` 现在有了 B 半边**：在写配置快照与置
/// `Initialized` **之前**，先按上游 `:170-181` 的顺序把路由交给可选的
/// <see cref="ISdkRouteValidator"/> 校验；校验失败时异常原样成为 `-32603`、
/// 快照不写、后续 `session/prompt` 仍被 §393 闸门挡住
/// （`server.spec.ts:1083` 第二段一比一）。§391 记的「B 半边留 `gap`」
/// 由此部分兑现；`ctx.plugin(LlmDeepSeek)` 动态装载与 `LlmRuntime` 真接线
/// 仍是 `N016` 的 `gap`，形状差见 `N018`。
/// </para>
/// <para>
/// ⚠️ **【§396 时效标注】可选注入已兑现成必需**：<see cref="ISdkRouteValidator"/>
/// 现在是构造参数里的必填项，缺省跳过那半边被删掉；宿主由
/// <see cref="SdkServer.CreateHandlers(Dsh.Cordis.Context, ISdkImageStore?)"/>
/// 注入 <see cref="SdkLlmRouteValidator"/>（真接 <c>LlmRuntime</c>）。
/// 判据里的 recording 替身仍走同一个构造缝，但**没有任何宿主路径能静默跳过路由校验**。
/// 线边界契约（校验前置于写快照、异常原样 `-32603`、失败后闸门仍挡住）逐字不变；
/// 六格 handler 的业务实现、`ctx.plugin(LlmDeepSeek)` 动态装载与会话表仍是 `N016` 的 `gap`。
/// </para>
/// <para>
/// ⚠️ **【§398 时效标注】`shutdown` 之后多了一道准入状态**：上游把
/// `SDK server is shutting down` 写在 `resume`（`:224`）与 `getOrCreateSession`（`:380`）
/// 两处，覆盖 `prompt`／`resume`／working-directory get＋set **四格**；
/// `wait`（`:241`）与 `initialize` 明确没有。本仓按格落 `RequireNotShuttingDown()`，
/// `ShutdownAsync` 置位后**照旧 fail-loud**（`-32603`、绝不返回 `{}`），
/// 与上游「先置位、清理失败不回滚」等价；形状差见 `N020`。
/// ⚠️ 本片**没有**落 `durablePromptContent` 的投影半边：探针量到四层输入缺口
/// （wire→`ContentBlock` 解码器 internal 跨程序集、store 只存不返回 refs、
/// `AgentLoop` 工厂零生产消费者、`prompt` 仍 fail-loud 不能返回 `messageId`），
/// 按 §356 不硬接，详见 `roadmap §398` 与 `N016`【§398 复核】。
/// </para>
/// <para>
/// ⚠️ **【§400 时效标注】`session/wait` 现在有了第一格准入**：上游 `server.ts:242-243`
/// 的 `const rec = this.sessions.get(params.sessionId); if (rec === undefined) throw new Error(
/// 'unknown SDK session: ' + params.sessionId)` 由必填的
/// <see cref="ISdkSessionDirectory"/> 承接，宿主装配根注入
/// <see cref="AgentRegistrySessionDirectory"/>（读 `AgentRegistry`，不另造平行表）。
/// `wait` 在 `RequireInitialized()` 之后查目录，缺席抛逐字消息；在场时按既有顺序等待代理 idle、
/// join 子代理工作并复检 seq/status/failure，成功返回 `{}`。`wait` 仍不受 §398 的
/// `shuttingDown` 门影响。完整 SDK 方法表与全部子代理运行时行为仍留在 N016 的 `gap`。
/// </para>
/// <para>
/// ⚠️ **【§408 时效标注】`session/prompt` 现在有了活代理复检半边**：上游
/// `server.ts:202` 与 `:206` 在 `durablePromptContent` 这个**异步边界的前后各写一遍**
/// `assertLiveAgent(rec, params.sessionId)`；判据 `server.spec.ts:421`（入场）与
/// `:385`（准入期间被摘掉）分别钉这两格。本仓复用 §400 的
/// <see cref="ISdkSessionDirectory"/>（生产实现读 `AgentRegistry`），
/// 在 `SdkPromptContent.AdmitAsync` 之前与之后各查一次，缺席抛逐字
/// `session agent was disposed outside the server: &lt;id&gt;`。
/// ⚠️ 准入之后**照旧** `NotSupportedException` fail-loud，消息创建与 `followup`
/// 仍是 `N016` 的 `gap`；形状差（引用相等 vs 键存在性、未知 id 上游会创建会话）
/// 记在 `N027`，本片不标 `resolved`。
/// </para>
/// </remarks>
public sealed class SdkInitializeHandler : ISdkRequestHandlers
{
    /// <summary>线上的 wire-stable 服务名。</summary>
    public const string ServerName = "deepseek-harness-sdk-runtime";

    /// <summary>线上的服务版本。</summary>
    public const string ServerVersion = "0.0.1";

    // JS `Number.isSafeInteger` 的上界 2^53 - 1。
    private const long MaxSafeInteger = 9007199254740991L;

    private readonly ISdkImageStore? _imageStore;

    /// <summary>改目录的宿主接缝；<see langword="null"/> 表示这个部署没有接线。</summary>
    private readonly ISdkWorkingDirectoryWriter? _directoryWriter;

    /// <summary>开会话的宿主接缝；<see langword="null"/> 表示这个部署没有接线。</summary>
    private readonly ISdkSessionOpener? _sessionOpener;

    /// <summary>等后代收敛的宿主接缝；<see langword="null"/> 表示空集。</summary>
    private readonly ISubagentWaiter? _subagentWaiter;

    /// <summary>
    /// 本层创建的会话表（<c>server.ts:90</c> 的 <c>sessions</c>）；<see langword="null"/> 表示这个部署不创建会话。
    /// </summary>
    private readonly SdkSessionCoordinator? _coordinator;

    /// <summary>造代理的接缝；<see langword="null"/> 表示这条部署没有工厂。</summary>
    private readonly ISdkSessionCreator? _creator;

    /// <summary>shutdown 时排空后代的接缝；<see langword="null"/> 表示空集。</summary>
    private readonly ISdkSubagentDrainer? _drainer;

    /// <summary>
    /// 首次 <c>shutdown</c> 的结论；之后每次调用都返回同一个（上游 <c>shutdownTask ??=</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 缓存的是"任务"而不是"一个布尔"。</b> 上游 `shutdownTask ??= this.performShutdown()`
    /// 让并发调用共享同一次拆卸；本仓这一层没有异步收尾，所以缓存的是一个已完成的任务——
    /// **但它必须是同一个实例**：两次 shutdown 返回不同的结果对象，会让"幂等"变成"看起来幂等"。
    /// </remarks>
    private Task<JsonNode?>? _shutdownTask;
    private readonly ISdkRouteValidator _routeValidator;
    private readonly ISdkSessionDirectory _sessions;
    private readonly ISdkWorkingDirectoryReader _directories;

    /// <summary>
    /// 注入**必需的**路由校验器、会话目录与工作目录读取器，以及可选的附件存储。
    /// 三者都没有默认值（§396 的同一条纪律：不让「缺省跳过」变成永久静默降级）；
    /// 附件存储省略时按上游 `:364` 拒绝内联图片。
    /// 宿主请用 <see cref="SdkServer.CreateHandlers(Dsh.Cordis.Context, ISdkImageStore?)"/>。
    /// </summary>
    /// <param name="routeValidator">在写快照之前校验精确路由的实现。</param>
    /// <param name="sessions">判「本服务拥不拥有这条会话」的目录。</param>
    /// <param name="directories">按在场会话 id 读有效记录目录的实现（§407）。</param>
    /// <param name="imageStore">可选的图片准入存储。</param>
    public SdkInitializeHandler(
        ISdkRouteValidator routeValidator,
        ISdkSessionDirectory sessions,
        ISdkWorkingDirectoryReader directories,
        ISdkImageStore? imageStore = null,
        ISdkWorkingDirectoryWriter? directoryWriter = null,
        ISdkSessionOpener? sessionOpener = null,
        ISubagentWaiter? subagentWaiter = null,
        SdkSessionCoordinator? coordinator = null,
        ISdkSessionCreator? creator = null,
        ISdkSubagentDrainer? drainer = null)
    {
        ArgumentNullException.ThrowIfNull(routeValidator);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(directories);
        _routeValidator = routeValidator;
        _sessions = sessions;
        _directories = directories;
        _imageStore = imageStore;
        _directoryWriter = directoryWriter;
        _sessionOpener = sessionOpener;
        _subagentWaiter = subagentWaiter;
        _coordinator = coordinator;
        _creator = creator;
        _drainer = drainer;
    }

    private string _cwd = string.Empty;
    private string _provider = string.Empty;
    private string _model = string.Empty;
    private string? _reasoningEffort;
    private long? _maxTokens;
    private bool _shuttingDown;

    /// <summary>是否完成过一次成功的 initialize。</summary>
    public bool Initialized { get; private set; }

    /// <summary>最近一次成功 initialize 保存下来的路由快照。</summary>
    public SdkInitializeRoute Route =>
        new(_cwd, _provider, _model, _reasoningEffort, _maxTokens);

    /// <inheritdoc />
    public async Task<JsonNode?> InitializeAsync(JsonObject parameters)
    {
        // 上游 :156-159：`reasoningEffort` 缺省合法，给了就必须是非空字符串。
        string? reasoningEffort = null;
        if (parameters["reasoningEffort"] is JsonNode effort)
        {
            if (effort is not JsonValue value
                || !value.TryGetValue<string>(out var text)
                || text.Length == 0)
            {
                throw new ArgumentException(
                    "initialize reasoningEffort must be a non-empty string");
            }
            reasoningEffort = text;
        }

        // 上游 :160-163：`maxTokens` 缺省合法，给了就必须是正的安全整数。
        long? maxTokens = null;
        if (parameters["maxTokens"] is JsonNode tokens)
        {
            if (tokens is not JsonValue value
                || !value.TryGetValue<long>(out var amount)
                || amount <= 0
                || amount > MaxSafeInteger)
            {
                throw new ArgumentException(
                    "initialize maxTokens must be a positive safe integer");
            }
            maxTokens = amount;
        }

        // `resolve(params.cwd)` 的等价物；上游对 cwd/provider/model 没有额外校验，
        // 本仓用 fail-loud 的字符串读取挡住畸形帧（形状差见 `N016`）。
        var cwd = Path.GetFullPath(RequiredString(parameters, "cwd"));
        var provider = RequiredString(parameters, "provider");
        var model = RequiredString(parameters, "model");

        // 上游 :170-181：先解析并校验精确路由，**再**写配置快照与置 Initialized。
        // 校验失败时异常由帧层原样写成 -32603，快照一个字段都不写
        // （server.spec.ts:1083 / :1152 的 sessions.size === 0 等价后果）。
        // ⚠️ §396 起校验器是必填项：不要再包一层 `if (... is not null)` 让它悄悄跳过。
        await _routeValidator.ValidateAsync(
            new SdkInitializeRoute(cwd, provider, model, reasoningEffort, maxTokens));

        _cwd = cwd;
        _provider = provider;
        _model = model;
        _reasoningEffort = reasoningEffort;
        _maxTokens = maxTokens;
        Initialized = true;

        return new JsonObject
        {
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = ServerVersion,
            },
        };
    }

    private static string RequiredString(JsonObject parameters, string key) =>
        parameters[key] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new ArgumentException("initialize requires a string " + key);

    /// <summary>
    /// 上游 `server.ts:197`／`:223`／`:241`／`:286` 各写一遍的 `if (!this.initialized) throw ...`，
    /// 本仓收口成一个 helper（五格行为逐字等价）。⚠️ **不要顺手给 `shutdown` 补上这道门**：
    /// 上游 `shutdown()` 没有守卫，`SdkInitializationGateTests` 逐格钉住这个例外。
    /// 判据按格逐个走帧层真入口，不因为这里收成一行就少判一格。
    /// </summary>
    private void RequireInitialized()
    {
        if (!Initialized)
        {
            throw new InvalidOperationException("SDK server is not initialized");
        }
    }

    /// <summary>
    /// 上游 `server.ts:224`（`resume`）与 `:380`（`getOrCreateSession`）逐字重复两次的
    /// `if (this.shuttingDown) throw new Error('SDK server is shutting down')`。
    /// ⚠️ **只有四格走这道门**：`prompt`／`resume`／working-directory get＋set
    /// 都经过 `getOrCreateSession`（或自己写了这句）；`wait`（`:241`）**没有**这道门，
    /// `initialize` 也没有。本仓刻意不收口进 <see cref="RequireInitialized"/>，
    /// 否则会把 `wait` 一起拦下 —— 逐格判重不是装饰（§198）。
    /// </summary>
    private void RequireNotShuttingDown()
    {
        if (_shuttingDown)
        {
            throw new InvalidOperationException("SDK server is shutting down");
        }
    }

    // ── 以下六格仍是 `N016` 的 gap：先过初始化闸门，再显式 fail-loud ──
    // ⚠️ §398：其中四格在闸门之后还要过 shuttingDown 门；`wait` 与 `shutdown` 不过。

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// ⚠️ 【§408】上游 <c>server.ts:197-210</c> 的 <c>prompt</c> 在
    /// <c>getOrCreateSession</c> 之后、以及 <c>durablePromptContent</c> 这个**异步边界之后**
    /// 各调一次 <c>assertLiveAgent</c>。本仓用必填的 <see cref="ISdkSessionDirectory"/>
    /// 承接「注册表里这条 id 的活代理还在」；两道门仍先赢，<c>sessionId</c> 必须显式给出。
    /// </para>
    /// <para>
    /// ⚠️ 第二道检查必须留在 <c>AdmitAsync</c> **之后**：图片存储是异步边界，上游
    /// <c>server.spec.ts:385</c> 判的正是「边界期间代理被摘掉后必须复检」。
    /// 把两道合并成一道、或把第二道挪到准入之前，都会让那一格静默通过。
    /// </para>
    /// </remarks>
    public async Task<JsonNode?> SessionPromptAsync(JsonObject parameters)
    {
        RequireInitialized();
        RequireNotShuttingDown();
        var sessionId = RequiredPromptSessionId(parameters);

        // ⚠️ 上游 `server.ts:198` 的 `getOrCreateSession`：空表就创建，不是直接拒。
        //    本仓只在「会话表 + 工厂都接了」的部署里走这一支；两者缺席时保持
        //    既有 `RequireLiveAgent` 的空表拒绝语义（52 处构造点不变）。
        //    工厂缺席时 creator 抛回同一句 disposed，空表判据逐字不变。
        //    注意先查权威在场目录：宿主自己注册进 AgentRegistry 的代理不在本层表里，
        //    不能因为「本表没有」就把一条在场会话重复创建（上游也是先查 sessions 再建）。
        if (_coordinator is not null && _creator is not null && !_sessions.Has(sessionId))
        {
            await _coordinator.GetOrCreateAsync(sessionId, Route, _creator).ConfigureAwait(false);
        }

        RequireLiveAgent(sessionId);
        var blocks = parameters["contentBlocks"] as JsonArray
            ?? throw new ArgumentException("session/prompt requires a contentBlocks array");
        var references = await SdkPromptContent.AdmitAsync(blocks, _imageStore).ConfigureAwait(false);

        // ⚠️ 准入跨了一个异步边界（可能 await 慢存储），代理可能在这期间被 detach。
        //    上游在 `durablePromptContent` 之后**再断言一次**，本仓照抄这个顺序。
        //
        // ⚠️ **这两次断言都用 `Has`（只判在场），不取代理。**
        //    上游的 `assertLiveAgent` 判的是"记录里的 handle 还是不是注册表里那个"——
        //    它**不取来用**。取代理是投递那一刻的事。
        //    合成一步会让"准入失败"这类判据被迫先造一个代理，而它们根本用不到。
        RequireLiveAgent(sessionId);

        var content = SdkPromptContent.ProjectBlocks(blocks, references);
        var message = new Dsh.Ai.UserMessage(
            new Dsh.Ai.MessageId("sdk-" + Guid.NewGuid().ToString("N")),
            content,
            Dsh.Ai.UserMessageSource.Instance);

        // ⚠️ 取代理**只在这一处**：`Has` 只能回答"在不在"，投消息需要那个代理本身。
        var agent = _sessions.Find(sessionId)
            ?? throw new InvalidOperationException("session agent was disposed outside the server: " + sessionId);
        agent.Followup(message);

        return new JsonObject { ["messageId"] = message.Id.Value };
    }

    /// <summary>
    /// 线上 <c>SessionPromptParams.sessionId</c> 是必填字符串；分发器按上游不在这一层
    /// 校验 prompt 参数，所以由 handler 自己 fail-loud（与 <c>initialize</c> 同款）。
    /// </summary>
    private static string RequiredPromptSessionId(JsonObject parameters) =>
        parameters["sessionId"] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new ArgumentException("session/prompt requires a string sessionId");

    /// <summary>
    /// 上游 <c>server.ts:259-262</c> <c>assertLiveAgent</c> 的等价后果：
    /// <c>ctx.agents.get(rec.handle.agent.id) !== rec.handle.agent</c> ⇒
    /// <c>session agent was disposed outside the server: &lt;id&gt;</c>。
    /// 本仓没有 retain 的 <c>SessionRecord</c>（<c>N016</c>），能诚实给出的是
    /// 「注册表里这条 id 的活代理还在不在」，而不是引用相等；形状差见 <c>N027</c>。
    /// </summary>
    private void RequireLiveAgent(string sessionId)
    {
        // ⚠️ 用 `Has` 而不是 `Find`：这一步判的是"这条会话还归本服务"，
        //    不是"它的代理能不能投消息"。后者是投递那一刻的事。
        if (!_sessions.Has(sessionId))
        {
            throw new InvalidOperationException(
                "session agent was disposed outside the server: " + sessionId);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// ⚠️ 【§401】上游 `server.ts:226-227` 的
    /// `if (this.sessions.has(sessionId) || this.sessionCreations.has(sessionId))
    /// throw new Error('SDK session is already open or opening: ' + sessionId)`
    /// 在这里只落 **第一半**：`sessions.has` 复用 §400 的
    /// <see cref="ISdkSessionDirectory"/>（生产实现读 `AgentRegistry`，有真实状态源）。
    /// `sessionCreations`（「正在创建」）那一半**刻意不落**：本仓
    /// `openSession`／`getOrCreateSession`／`createSession` 仍是 `N016` 的 `gap`，
    /// `src` 里没有任何「正在创建会话」的写入点；硬加一张必填接缝只会得到
    /// 「宿主注入恒空表、非空档全靠夹具」的类型面孤岛（§389／§356）。
    /// 消息本身逐字照抄上游 —— 上游两个来源共用同一句 throw，所以第一半
    /// 命中时文案完全一致；形状差见 `N022`。
    /// </para>
    /// <para>
    /// 顺序是 **initialized → shuttingDown → 目录 → fail-loud**：两道门仍先赢，
    /// 未初始化／shutdown 之后都不查目录（§393／§398 的既有断言逐字不改）。
    /// 在场抛上游逐字消息；缺席**照旧** `NotSupportedException`，绝不返回 `{}`
    /// 冒充恢复完成 —— 上游随后还要 `openSession(sessionId, true)`，那仍是 `N016` 的 `gap`。
    /// </para>
    /// <para>
    /// ⚠️ 与 §400 的 `wait` **方向相反**：同一张会话目录，`wait` 查到缺席就拒绝、
    /// 在场才继续；`resume` 查到在场就拒绝、缺席才继续。`SdkResumeSessionTests`
    /// 用两档各自跑完的同一台 server 把这对相反后果钉住。
    /// </para>
    /// </remarks>
    public async Task<JsonNode?> SessionResumeAsync(string sessionId)
    {
        RequireInitialized();
        RequireNotShuttingDown();
        if (_sessions.Has(sessionId))
        {
            throw new InvalidOperationException(
                "SDK session is already open or opening: " + sessionId);
        }

        // ⚠️ 未接线 ⇒ 明确失败，不返回 `{}` 冒充"恢复好了"。
        if (_sessionOpener is null)
        {
            // 文案与 §401 那条逐字相同（接线是部署的事，不是协议的事）。
            throw new NotSupportedException("session/resume handler is not implemented (N016)");
        }

        await _sessionOpener.OpenAsync(sessionId, Route).ConfigureAwait(false);

        // ⚠️ 上游 `resume` 返回**空对象**，不是 `{"cwd":...}`——恢复的产出是"代理就绪"，
        //    不是一份目录。给它多一个键会让客户端以为那是一个目录查询的结果。
        return new JsonObject();
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// ⚠️ §398：上游 `wait`（`server.ts:241`）**只**判 `!initialized`，
    /// 没有 `shuttingDown` 门；它靠 shutdown 清空 sessions 表后走 `unknown SDK session`。
    /// 本仓刻意**不**调 <see cref="RequireNotShuttingDown"/>；
    /// 把门顺手加到这里会让 `SdkShutdownGateTests` 红（§198「只有这一遍才走的后果」）。
    /// </para>
    /// <para>
    /// ⚠️ 【§400】上游 `:242-243` 的第一格准入在这里落：
    /// `const rec = this.sessions.get(params.sessionId); if (rec === undefined)
    /// throw new Error('unknown SDK session: ' + params.sessionId)`。
    /// 顺序是 **闸门 → 目录 → fail-loud**：未初始化时仍先抛 `not initialized`；
    /// shutdown 之后目录照查（不受 §398 门影响），缺席仍抛 `unknown SDK session`。
    /// 在场时进入上游顺序的 idle / seq / descendant-join 循环；完整 N016 兼容面仍未闭合。
    /// </para>
    /// </remarks>
    public async Task<JsonNode?> SessionWaitAsync(string sessionId)
    {
        RequireInitialized();
        if (_sessions.Find(sessionId) is not { } agent)
        {
            throw new InvalidOperationException("unknown SDK session: " + sessionId);
        }

        // 保持 SDK 外层顺序不变：先 idle、读取 seq、join 后代，再复检 live/status/seq 与失败。
        // 生产 waiter 由 SdkServer 装配；完整 N016 子代理运行时仍未实现。
        while (true)
        {
            RequireLiveAgent(sessionId);

            await agent.WhenIdleAsync().ConfigureAwait(false);
            var idleSeq = agent.Session.Seq;

            // ⚠️ 上游 `await subagents?.waitForChildren(agent)` 返回的是"是否 join 过
            //    后代工作"，不是"还有没有孩子"。宿主必须据此重查 idle/seq，否则会早退。
            var hasChildren = _subagentWaiter is not null
                && await _subagentWaiter.WaitForChildrenAsync(agent).ConfigureAwait(false);

            // ⚠️ 上游在这之后**再断言一次**：`whenIdle` 与取 seq 之间代理可能被摘掉。
            RequireLiveAgent(sessionId);

            if (!hasChildren
                && agent.Status == Dsh.AgentLoop.AgentStatus.Idle
                && agent.Session.Seq.Equals(idleSeq))
            {
                // ⚠️ §638 起这一格接上了上游 `server.ts:253`：
                //    `if (rec.failure !== undefined) throw rec.failure.error`。
                //
                //    **它是"读"，不是"清"**：抛完那条失败仍然留在表里，直到一条序号够大的
                //    `turn/end` 把它取代（上游判据 `wait.spec.ts:209` 靠一次成功回合才让它消失）。
                //    所以这里**不许**写成"取走即清"。
                //
                //    **抛的是原样那个异常对象**，不是包一层新异常：上游 `throw rec.failure.error`
                //    抛的就是当初那个值，客户端/判据靠对象身份认它。
                if (_sessions.PendingFailure(sessionId) is { } failure)
                {
                    throw failure;
                }

                return new JsonObject();
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// <b>⚠️ 【§407】在场档已落，但只到「读取」为止。</b> 上游 <c>server.ts:270-273</c>
    /// 返回的是 <c>ensure(agent)</c> 的结果（要做存在性检查与恢复）；本仓读到的是
    /// <see cref="WorkingDirectoryService.Get"/> 的**投影记录目录**，形状差记在 <c>N026</c>。
    /// 上游对未知 id 会 <c>openSession</c> 创建会话，本仓没有恢复流程 ⇒ 按 §400 同款
    /// <c>unknown SDK session</c> 拒绝，也不记为已实现。
    /// </para>
    /// <para>
    /// <b>读不到时仍 fail-loud。</b> 服务没挂载 / 没有活代理时接缝返回
    /// <see langword="null"/>，这里保持 <c>not implemented (N016)</c>，
    /// 绝不返回 <c>{}</c> 或空串冒充完成（§394 的同款纪律）。
    /// </para>
    /// </remarks>
    public Task<JsonNode?> GetWorkingDirectoryAsync(string sessionId)
    {
        RequireInitialized();
        RequireNotShuttingDown();
        if (!_sessions.Has(sessionId))
        {
            throw new InvalidOperationException("unknown SDK session: " + sessionId);
        }

        var cwd = _directories.Read(sessionId);
        if (cwd is null)
        {
            throw new NotSupportedException("working-directory get handler is not implemented (N016)");
        }

        return Task.FromResult<JsonNode?>(new JsonObject { ["cwd"] = cwd });
    }

    /// <inheritdoc />
    public Task<JsonNode?> SetWorkingDirectoryAsync(string sessionId, string path)
    {
        RequireInitialized();
        RequireNotShuttingDown();

        // ⚠️ 未接线 ⇒ 明确失败，不返回 `{}` 冒充"改好了"。
        if (_directoryWriter is null)
        {
            // ⚠️ 文案与 §407 那条**逐字相同**：不接线的部署看到的还是同一句，
            //    既有判据的断言不用改。**接不接线是部署的事，不是协议的事。**
            throw new NotSupportedException("working-directory set handler is not implemented (N016)");
        }

        var cwd = _directoryWriter.Write(sessionId, path);
        return Task.FromResult<JsonNode?>(new JsonObject { ["cwd"] = cwd });
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// ⚠️ 上游 `server.ts:298-301` 的 `shutdown()` **没有** `!initialized` 守卫，
    /// 它是唯一一个在 handshake 之前也能走的方法。本仓刻意不补闸门（§393）。
    /// </para>
    /// <para>
    /// ⚠️ **【§398】`shuttingDown` 状态在这里置位**：上游 `performShutdown()` 第一行就是
    /// `this.shuttingDown = true`，之后才逐个 dispose sessions／adapter／订阅／`llmFiber`；
    /// 清理若抛，Promise 会 reject 但**状态不回滚**（`resume.spec.ts:154`／`:180`、
    /// `server.spec.ts:1237` 判的正是「shutdown 之后四格改走 `SDK server is shutting down`」）。
    /// 本仓这些清理项全是 `N016` 的 `gap`，于是「置位后立刻 fail-loud」等价于上游
    /// 「第一步成功、第二步立即失败」的形态，方向与上游一致。
    /// </para>
    /// <para>
    /// ⚠️ **绝不返回 `{}` 冒充 shutdown 完成**：wire 仍是显式 `-32603`。
    /// once 合并（`??=`）与真正的清理仍是 `N016` 的 `gap`；`Dsh.Cli/ProcessShutdown.cs`
    /// 已判过 once 合并那一族（§393 判重），不在这一格重复报数。
    /// </para>
    /// <para>
    /// ⚠️ **【§639 时效标注】下面两段已过期，按 §337 保留作历史。**
    /// ① 「本仓这些清理项全是 `N016` 的 `gap`」不再准确：订阅那一项**是本层自己的**，
    /// §639 已把它排空（见 <see cref="PerformShutdown"/>）。
    /// ② 「绝不返回 `{}` 冒充 shutdown 完成」自 §612 起就不成立了：当前实现**返回 `{}`**，
    /// 因为「本层拥有的东西都处理完了」在这个部署形态下是准确的答案（判据同步用
    /// `ShutdownEmptyResult = "{}"`）。**但 `{}` 仍不表示「资源已回收」**——
    /// 代理归 <see cref="Dsh.AgentLoop.AgentRegistry"/>、`llm` 归宿主，本层从来没拥有它们。
    /// once 合并（`??=`）已落且是真合并：第二次不重跑排空、拿到同一个 faulted task。
    /// </para>
    /// </remarks>
    public Task<JsonNode?> ShutdownAsync()
    {
        // ⚠️ **幂等：第一次算，之后返回同一个任务实例**（上游 `shutdownTask ??= performShutdown()`）。
        //    重算会让"两次 shutdown"各自走一遍状态迁移——那在真做拆卸时会变成两次释放。
        return _shutdownTask ??= PerformShutdown();
    }

    /// <summary>
    /// 一次拆卸（上游 <c>performShutdown</c> 的**本仓可落半边**）。
    /// </summary>
    /// <returns>空对象（上游 `Record<string, never>`）。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 上游那一段做六件事</b>（<c>server.ts:310-335</c>）：
    /// ① 等 pending creations → ② 清 <c>sessions</c> 表 → ③ 排空 <c>disposers</c> →
    /// ④ <c>drainDescendants</c> → ⑤ 逐个 <c>handle.dispose()</c> → ⑥ 释放 <c>llmFiber</c>。
    /// </para>
    /// <para>
    /// <b>⚠️【§639 时效标注】③ 已落地，其余五件仍不作为。</b> 按 §337 保留上一版文字作历史
    /// （它当时写的"一样都不拥有"在第 ③ 件上已经不准确：本层**确实拥有**自己挂的订阅，
    /// 三个通知桥 ＋ 失败表的两条，共五条 <c>ctx.On</c>）。逐件的现状：
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// ① 本仓没有"正在创建"这个中间态（§611），**不落**。
    /// </description></item>
    /// <item><description>
    /// ② 上游清的是**自己建的**表；本仓那张表是 <see cref="Dsh.AgentLoop.AgentRegistry"/> 的视图，
    /// 清了等于替宿主做主（代理还在跑，目录却说不在了）⇒ **刻意不清**，
    /// 这是正确的形状差而不是缺口。
    /// </description></item>
    /// <item><description>
    /// <b>③ 已落</b>：<see cref="ISdkSessionDirectory.ReleaseAsync"/> → <see cref="SdkDisposers.DrainAsync"/>，
    /// 倒序、逐条收集失败、一条失败不中断其余。
    /// </description></item>
    /// <item><description>
    /// ④ 没有子代理运行时（`N021`），**不落**。
    /// </description></item>
    /// <item><description>
    /// ⑤ 代理句柄不在本层（<c>AgentHandle</c> 的文档：*"句柄只交给创建它的那个消费者"*），
    /// **不落**——替它拆会把宿主的代理一起拆掉。
    /// </description></item>
    /// <item><description>
    /// ⑥ 本仓没有 <c>llmFiber</c> 这个按服务器实例创建的 fiber（`llm` 是宿主装配的，
    /// 生命周期归宿主），**不落**。
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>⚠️ 失败聚合这一支现在真落了</b>（上游 <c>:330-332</c>：1 个抛它本身、
    /// 多个抛 <c>AggregateError</c>）。② 它之前是 gap，理由写的是"本层没有可失败的动作"——
    /// ③ 落地之后这句话不再成立：一个订阅的清理动作可能抛。于是这里照上游按个数分派，
    /// 而不是加一个 <c>try/catch</c> 了事。
    /// </para>
    /// <para>
    /// <b>⚠️ 置位必须排在最前。</b> 上游 <c>performShutdown</c> 第一行就是
    /// <c>this.shuttingDown = true</c>，**在**任何清理之前；清理失败不回滚状态。
    /// 本仓照此顺序——否则一次失败的拆卸会让四格闸门重新放行。
    /// </para>
    /// </remarks>
    private async Task<JsonNode?> PerformShutdown()
    {
        // ⚠️ 先置位：`resume`／`prompt`／working-directory 的门读的就是它，且清理失败不回滚。
        _shuttingDown = true;

        var failures = new List<Exception>();

        // 上游 `:305-307`：先等所有在建会话落定（allSettled），再取出建成表。
        //    不等就会在 handle 还没交回来时漏 dispose，那正是并发创建那格的后果。
        IReadOnlyList<SdkSessionRecord> records = [];
        if (_coordinator is not null)
        {
            await _coordinator.WaitForCreationsAsync().ConfigureAwait(false);
            records = _coordinator.TakeRecords();
        }

        // ③ 排空本层订阅（既有口径：倒序、逐条收集、一条失败不中断其余）。
        failures.AddRange(await _sessions.ReleaseAsync().ConfigureAwait(false));

        // ④ 上游 `:319`：后代排空必须先于根句柄释放。
        if (_drainer is not null && records.Count > 0)
        {
            try
            {
                await _drainer.DrainAsync([.. records.Select(record => record.Handle.Agent)])
                    .ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        // ⑤ 逐个 dispose 本层创建的句柄；一条失败不挡住其余。
        foreach (var record in records)
        {
            try
            {
                await record.Handle.Dispose().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        // 上游 `:330-332`：恰好一个就抛它本身（保留原始类型与栈），多个才聚合。
        if (failures.Count == 1)
        {
            throw failures[0];
        }

        if (failures.Count > 1)
        {
            throw new AggregateException("SDK server teardown failed", failures);
        }

        return new JsonObject();
    }
}

/// <summary>一次成功 initialize 保存下来的 SDK 路由配置快照。</summary>
public sealed record SdkInitializeRoute(
    string Cwd,
    string Provider,
    string Model,
    string? ReasoningEffort,
    long? MaxTokens);
