namespace Dsh.Ai.ChatClient;

/// <summary>本层拒绝一次请求/一段流时使用的稳定错误码。</summary>
/// <remarks>
/// <para>
/// <b>刻意不复用 <see cref="LlmErrorCodes"/>。</b> 那一组是 provider 中立的**失败分类**
/// （`QUOTA` / `RATE_LIMIT` / `CONTEXT_WINDOW_EXCEEDED`…），它的消费者是重试策略、
/// 计量与界面，按语义分派。这一组回答的是完全不同的问题：**调用方的请求形状本层表达不了**。
/// 把它混进 `LlmErrorCodes`，重试策略就会开始对"参数填错了"做退避重试——
/// 那种重试永远不会成功，而它会安静地消耗掉五轮退避。
/// </para>
/// <para>
/// 写成常量而不是枚举，理由与 <see cref="FinishKinds"/> 相同：这些字符串要出现在日志与
/// 异常消息里，加一个码不该是一次破坏性变更。
/// </para>
/// </remarks>
public static class DshChatClientErrorCodes
{
    /// <summary>请求里有 dsh 完全无法表达的东西（内容块、选项、工具形状）。</summary>
    public const string UnsupportedRequest = "DSH_CHAT_CLIENT_UNSUPPORTED_REQUEST";

    /// <summary><see cref="Microsoft.Extensions.AI.ChatOptions"/> 上设了一个 dsh 没有槽位的成员。</summary>
    public const string UnsupportedOption = "DSH_CHAT_CLIENT_UNSUPPORTED_OPTION";

    /// <summary>一条 <see cref="Microsoft.Extensions.AI.AIContent"/> 在本层没有对应块。</summary>
    public const string UnsupportedContent = "DSH_CHAT_CLIENT_UNSUPPORTED_CONTENT";

    /// <summary>一条 <see cref="Microsoft.Extensions.AI.AITool"/> 不是可声明的函数。</summary>
    public const string UnsupportedTool = "DSH_CHAT_CLIENT_UNSUPPORTED_TOOL";

    /// <summary>系统提示词给了两处（消息里与 <c>Instructions</c> 都有，或多条 system 消息）。</summary>
    public const string AmbiguousSystemPrompt = "DSH_CHAT_CLIENT_AMBIGUOUS_SYSTEM_PROMPT";

    /// <summary>消息列表为空，或没有任何可发给模型的消息。</summary>
    public const string EmptyRequest = "DSH_CHAT_CLIENT_EMPTY_REQUEST";

    /// <summary>模型 id 既没在选项里、也没在客户端构造参数里给出。</summary>
    public const string MissingModel = "DSH_CHAT_CLIENT_MISSING_MODEL";

    /// <summary>工具调用的名字或 id 为空。</summary>
    public const string InvalidToolCall = "DSH_CHAT_CLIENT_INVALID_TOOL_CALL";

    /// <summary>工具 schema 的根不是 JSON object，或形状不对。</summary>
    public const string InvalidToolSchema = "DSH_CHAT_CLIENT_INVALID_TOOL_SCHEMA";

    /// <summary>交给本层的 <c>ChatResponseUpdate</c> 不携带 dsh 的原始 chunk。</summary>
    public const string NotADshUpdate = "DSH_CHAT_CLIENT_NOT_A_DSH_UPDATE";
}

/// <summary>本层拒绝时的异常。</summary>
/// <remarks>
/// 派生自 <see cref="HarnessError"/>（而不是直接 <see cref="Exception"/>），
/// 是为了让 harness 内"这条错误是不是我们自己发的"这条判断（<see cref="HarnessErrors.IsHarnessError"/>）
/// 对本层保持为真——否则一个 dsh 侧的拒绝会看起来像第三方库抛的内部错误。
/// </remarks>
public sealed class DshChatClientException : HarnessError
{
    /// <summary>构造一个拒绝。</summary>
    /// <param name="message">人读的说明；必须点名具体是哪个成员/哪条内容。</param>
    /// <param name="code">见 <see cref="DshChatClientErrorCodes"/>。</param>
    /// <param name="innerException">底层原因。</param>
    public DshChatClientException(string message, string code, Exception? innerException = null)
        : base(message, code, innerException)
    {
    }

    /// <summary>构造一个点名了具体成员的拒绝。</summary>
    /// <param name="message">人读的说明主体。</param>
    /// <param name="code">见 <see cref="DshChatClientErrorCodes"/>。</param>
    /// <param name="member">被拒绝的成员名（类型名或选项名）。</param>
    /// <param name="reason">为什么本层表达不了它。</param>
    /// <returns>异常实例。</returns>
    /// <remarks>
    /// 理由必须**随错误一起走**，不能只写在文档注释里：调用方看到"不支持 TopP"时
    /// 第一个反应是"那帮我近似一下"，只有告诉他"dsh 的请求词汇里根本没有这个字段，
    /// 近似等于静默改变采样"才能让他放手。
    /// </remarks>
    public static DshChatClientException For(string message, string code, string member, string reason) =>
        new($"{message}: '{member}' is not representable by a dsh request — {reason}", code);
}
