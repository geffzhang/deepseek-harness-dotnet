namespace Dsh.Ai.DeepSeek;

/// <summary>适配器级请求缺省值（来自配置）。</summary>
/// <param name="Thinking">思考模式的缺省开关；<see langword="null"/> 表示配置没写。</param>
/// <param name="ReasoningEffort">思考强度的缺省档；<see langword="null"/> 表示配置没写。</param>
/// <remarks>
/// <para>
/// <b>两个字段的优先级与"缺省即高"的做法必须一起读：</b> 请求上的
/// <see cref="GenerateOptions.ReasoningEffort"/> 最优先；否则用
/// <paramref name="ReasoningEffort"/>；否则——<paramref name="Thinking"/> 明确为
/// <see cref="DeepSeekThinkingMode.Disabled"/> 时取 <c>off</c>，其余一律取 <c>high</c>。
/// </para>
/// <para>
/// <b>"没写思考开关"与"写了 enabled"不是同一件事：</b> 前者配合"缺省 high"会打开思考，
/// 后者也是。真正的差别只在 <c>Disabled</c> 那一支：它把缺省档从 <c>high</c> 拖到 <c>off</c>。
/// 把两者合并成一个 <see cref="bool"/> 会让"缺省"这一态消失，于是配置面无法表达
/// "跟随端点默认"，而这正是大多数部署想要的。
/// </para>
/// </remarks>
public sealed record RequestDefaults(
    DeepSeekThinkingMode? Thinking = null,
    ReasoningEffortId? ReasoningEffort = null);

/// <summary>思考模式。</summary>
public enum DeepSeekThinkingMode
{
    /// <summary>显式打开思考。</summary>
    Enabled,

    /// <summary>显式关闭思考；此时只暴露 <c>off</c> 一档强度。</summary>
    Disabled,
}

/// <summary>DeepSeek 接受的推理强度取值。</summary>
/// <remarks>
/// <b>四个值，一个都不许悄悄夹逼。</b> 上游只接受 <c>off</c>/<c>low</c>/<c>high</c>/<c>max</c>，
/// 别的一律以 <see cref="DeepSeekErrorCodes.UnsupportedReasoningEffort"/> 拒。
/// 这正是 <c>N010</c> 的落点：<b>provider 词汇不外溢</b>——M.E.AI 那边的
/// <c>medium</c>/<c>extra-high</c> 到这里必须变成一次明确的拒绝，
/// 而不是被"就近映射"成 <c>high</c> 然后静默降级。
/// </remarks>
public static class DeepSeekReasoningEfforts
{
    /// <summary>不思考。</summary>
    public const string Off = "off";

    /// <summary>低。</summary>
    public const string Low = "low";

    /// <summary>高（缺省）。</summary>
    public const string High = "high";

    /// <summary>最高。</summary>
    public const string Max = "max";
}

/// <summary>一条可选的目录项（上游 <c>DeepSeekCatalogModel</c>）。</summary>
/// <remarks>
/// <para>
/// <b>目录是建议性的，不参与请求校验。</b> 未列出的模型 id 照样能发；
/// 目录只决定"界面上能选到什么"与"这条精确路由的真相是什么"。
/// </para>
/// <para>
/// <b>上游的 <c>imagePixelBudget</c> / <c>imageMaxBytes</c> 没有搬。</b>
/// 它们的唯一消费者是图片投影（<c>images.ts</c> / <c>request-pricing.ts</c>），
/// 而那一整块依赖附件服务，本批显式不做。搬两个没人读的字段只会让
/// "图片到底支不支持"这个问题在配置面上看起来已经答完了。
/// </para>
/// </remarks>
public sealed record DeepSeekCatalogModel
{
    /// <summary>端点接受的 wire 模型 id。</summary>
    public required string Id { get; init; }

    /// <summary>选择器标签；省略等于 <see cref="Id"/>。</summary>
    public string? Name { get; init; }

    /// <summary>可选的选择器说明，用于同族变形较多的部署。</summary>
    public string? Description { get; init; }

    /// <summary>已知的请求+回复合计上下文容量；省略表示部署元数据不可得。</summary>
    public int? ContextWindow { get; init; }

    /// <summary>本模型的单请求输出上限；省略回落到连接级的 <see cref="DeepSeekConnectionOptions.MaxTokens"/>。</summary>
    public int? MaxTokens { get; init; }

    /// <summary>接受的输入模态；省略等于纯文本。</summary>
    public IReadOnlyList<ModelModality>? InputModalities { get; init; }

    /// <summary>
    /// <c>InHistory</c> 声明端点把会话**任意位置**的最新 <c>system</c> 消息读成完整的有效系统提示词；
    /// 缺省表示只读开头那条。
    /// </summary>
    public SystemPromptUpdate? SystemPromptUpdate { get; init; }

    /// <summary>
    /// <c>AdditionOnly</c> 声明端点会从后续 <c>tool_addition</c> 块激活一个
    /// <c>defer_loading</c> 工具；<c>InHistory</c> 还会按会话顺序读移除通知；
    /// 缺省表示每条请求都声明完整工具列表。
    /// </summary>
    public ToolUpdate? ToolUpdate { get; init; }
}

/// <summary>一次操作的有效连接事实（上游 <c>DeepSeekConnectionOptions</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这是一份"按操作重读"的快照，不是注册期捕获的常量。</b> 插件每次请求都会重新
/// 解析出这个形状再交给适配器，所以改配置不需要重新注册适配器；
/// 也正因为如此，适配器**不许**把它缓存到字段里——缓存了的话，"改配置立刻生效"
/// 就退化成"下次重启生效"，而没有任何断言会红。
/// </para>
/// <para>
/// <b>上游的图片与 Files 字段全部没有搬：</b> <c>maxRequestFilesBytes</c>、
/// <c>maxInlineRequestImageBytes</c>、<c>maxImagesPerRequest</c>、三个卸载量子、
/// <c>filesApiTimeoutMs</c>、<c>filePolicy</c>。它们的消费者全在本批显式不做的
/// 图片/Files 那一块里。搬过来会让配置面声称"可以调图片预算"，而那些值没有一处生效。
/// </para>
/// </remarks>
public sealed record DeepSeekConnectionOptions
{
    /// <summary>Messages API 根；自定义路径原样保留。</summary>
    public required string BaseUrl { get; init; }

    /// <summary>每次调用都施加的请求缺省值（思考模式、强度）。</summary>
    public required RequestDefaults Defaults { get; init; }

    /// <summary>缺省的单请求输出上限；请求上显式给的值优先。</summary>
    public required int MaxTokens { get; init; }

    /// <summary>选中模型没有精确值时使用的上下文容量（必须为正）。</summary>
    public required int DefaultContextWindow { get; init; }

    /// <summary>暴露给发现消费者的建议性模型目录；请求不受它限制。</summary>
    public required IReadOnlyList<DeepSeekCatalogModel> Models { get; init; }

    /// <summary>一次流读取未完成期间允许的最大 provider 空闲时间。</summary>
    public required int StreamIdleTimeoutMs { get; init; }

    /// <summary>provider 自有的模型请求重试策略（已解析）。</summary>
    public required ResolvedRetryPolicy RetryPolicy { get; init; }
}

/// <summary>provider 为**一次请求及其后续文件操作**捕获的认证。</summary>
/// <param name="Headers">原样发往已解析端点的凭据头。</param>
/// <param name="OnRequestError">
/// 用捕获到的凭据对一次失败做分类；回调自己失败时保留原始错误。
/// </param>
/// <remarks>
/// <b>凭据必须逐请求解析，不能缓存到适配器字段上。</b> 这是 <c>N001</c> 的落点。
/// 用户在一轮对话中途换了 key，下一次请求就该用新 key——如果凭据被适配器记住了，
/// 症状是"换了 key 之后仍然一直是 401，直到重启进程"。这个记录形状本身
/// （<c>resolveAuth</c> 的返回值而不是一个 <c>string</c> 字段）就是在阻止那种写法：
/// 它只能从 <see cref="DeepSeekAdapterOptions.ResolveAuth"/> 里**每次**拿到。
/// </remarks>
public sealed record DeepSeekRequestAuth(
    IReadOnlyDictionary<string, string> Headers,
    Func<Exception, Task<Exception>>? OnRequestError = null);

/// <summary>适配器的操作级解析钩子（上游 <c>DeepSeekAdapterOptions</c>）。</summary>
/// <remarks>
/// <para>
/// <b>适配器不认识配置，只认识这组钩子。</b> 谁能读配置、谁能在请求前拒绝一条模型、
/// 谁去把匿名 id 取出来——全部由插件层在构造时给定。这条切法让适配器
/// 不依赖 cordis、不依赖设置服务，也让它的每一个钩子都能在测试里被替换。
/// </para>
/// <para>
/// <b>上游的 <c>prepareExtensions</c> / <c>resolveAttachments</c> / <c>resolveImageAccess</c> /
/// <c>resolveFiles</c> 与三个 <c>on*</c> 扩展诊断回调都没有搬</b>——它们的消费者
/// （扩展点协议、附件服务、Files API）在本批都不存在。少一个钩子就等于少一条
/// "看起来已经接上了"的假象。
/// </para>
/// </remarks>
public sealed record DeepSeekAdapterOptions
{
    /// <summary>每次操作都重新取的当前连接事实。</summary>
    public required Func<DeepSeekConnectionOptions> Options { get; init; }

    /// <summary>用本次请求的连接快照解析认证；**永不**重读端点。</summary>
    public required Func<DeepSeekConnectionOptions, Task<DeepSeekRequestAuth>> ResolveAuth { get; init; }

    /// <summary>与遥测、反馈共用的 harness-home 匿名 id。</summary>
    public required Func<string> ResolveUserId { get; init; }

    /// <summary>发请求用的客户端；**由调用方拥有**，适配器不处置它。</summary>
    public required HttpClient Client { get; init; }

    /// <summary>选择器里显示的 provider 名；省略用协议族名 <c>DeepSeek</c>。</summary>
    public string? ProviderName { get; init; }

    /// <summary>按需解析连接（例如目录加载之后）；省略等价于 <see cref="Options"/>。</summary>
    public Func<CancellationToken, Task<DeepSeekConnectionOptions>>? Connect { get; init; }

    /// <summary>在任何网络 I/O 之前拒绝一条模型（抛 <see cref="LlmError"/>）；省略则全放行。</summary>
    public Action<DeepSeekConnectionOptions, string>? Admit { get; init; }

    /// <summary>provider 自有的目录可用性；省略则不暴露任何发现条目。</summary>
    public Func<string, Task<IReadOnlyList<LlmModelInfo>>>? DiscoverModels { get; init; }

    /// <summary>报告被丢弃的原生 Messages 重放元数据（不含内容与签名）。</summary>
    public Action<string, string, string>? OnReplayDegrade { get; init; }
}
