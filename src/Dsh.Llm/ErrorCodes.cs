namespace Dsh.Llm;

/// <summary>`llm` 服务自己产生的错误码。</summary>
/// <remarks>
/// <para>
/// <b>这些码不在 <see cref="Dsh.Ai.LlmErrorCodes"/> 里，是刻意的。</b>
/// 那一组是**provider 中立失败分类**（<c>RATE_LIMIT</c>、<c>CONTEXT_WINDOW_EXCEEDED</c>…），
/// 会被重试策略与用户界面按语义消费。这一组是**注册表与请求装配的编程错误**
/// （注册重复、适配器返回了不合规的元数据、准备调用被重放），
/// 它们的唯一消费者是测试和排障的人。
/// </para>
/// <para>
/// 上游把这些写成调用点上的字面量。<b>本仓集中在这里，是因为它们会出现在测试断言里</b>：
/// 字符串字面量散在二十几个断言中时，改名靠查找替换，而漏掉的那一处会让测试假绿
/// （断言的码不存在，但"没抛异常"这一支也过了）。这不是新 API，只是一处命名。
/// </para>
/// </remarks>
public static class LlmServiceErrorCodes
{
    /// <summary>适配器注册本身不合法（空路由集、空名字、元数据 id 与路由键不一致）。</summary>
    public const string InvalidAdapter = "INVALID_ADAPTER";

    /// <summary>同一条 provider 路由已经被别的注册占着。</summary>
    public const string DuplicateAdapter = "DUPLICATE_ADAPTER";

    /// <summary>这个注册已经释放，不能再改路由。</summary>
    public const string RegistrationDisposed = "REGISTRATION_DISPOSED";

    /// <summary>可配置 provider 目录项不合法。</summary>
    public const string InvalidDirectory = "INVALID_DIRECTORY";

    /// <summary>同一个 provider 已被别的注册声明。</summary>
    public const string DuplicateDirectory = "DUPLICATE_DIRECTORY";

    /// <summary>模型发现请求本身不合法（命名空间为空、既没 provider 也没 baseURL）。</summary>
    public const string InvalidDiscovery = "INVALID_DISCOVERY";

    /// <summary>这个命名空间已经注册过发现能力。</summary>
    public const string DuplicateDiscovery = "DUPLICATE_DISCOVERY";

    /// <summary>这个命名空间没有注册发现能力。</summary>
    public const string NoDiscovery = "NO_DISCOVERY";

    /// <summary>这条 provider 路由没有适配器。</summary>
    public const string NoAdapter = "NO_ADAPTER";

    /// <summary>适配器返回的模型目录不合法或有重复。</summary>
    public const string InvalidCatalog = "INVALID_CATALOG";

    /// <summary>适配器返回的精确模型元数据不合法。</summary>
    public const string InvalidModelInfo = "INVALID_MODEL_INFO";

    /// <summary>适配器返回的上下文容量不合法。</summary>
    public const string InvalidModelContext = "INVALID_MODEL_CONTEXT";

    /// <summary>适配器返回的默认输出上限不合法。</summary>
    public const string InvalidModelMaxTokens = "INVALID_MODEL_MAX_TOKENS";

    /// <summary>适配器返回的推理强度元数据不合法。</summary>
    public const string InvalidModelReasoning = "INVALID_MODEL_REASONING";

    /// <summary>请求了一条这条路由不支持的推理强度。</summary>
    public const string UnsupportedReasoningEffort = "UNSUPPORTED_REASONING_EFFORT";

    /// <summary>准备好的调用被复用，或者它的配置在 dispatch 前被改过。</summary>
    public const string InvalidPreparedCall = "INVALID_PREPARED_CALL";
}
