namespace Dsh.Ai.DeepSeek;

/// <summary>DeepSeek Messages 适配器自己产生的错误码。</summary>
/// <remarks>
/// <para>
/// <b>为什么单独一组而不是往 <see cref="LlmErrorCodes"/> 里加。</b>
/// 那一组是**provider 中立**的分类（<c>RATE_LIMIT</c>、<c>CONTEXT_WINDOW_EXCEEDED</c>、
/// <c>EMPTY_RESPONSE</c>…），会被重试策略、压缩触发、用户界面按语义消费；
/// 它们的存在理由是"别的 provider 也会产生同一件事"。
/// </para>
/// <para>
/// 这一组里绝大多数是**协议细节**：<c>MALFORMED_RESPONSE</c> 是"这个 provider 的响应
/// 不合它的协议"，<c>INVALID_REPLAY_STATE</c> 是"这条原生思考签名不能用"。
/// 把它们并进中立集合，会让"按码路由"的下游以为所有 provider 都会产出它们。
/// </para>
/// <para>
/// <b>少数几个确实是中立的但仍在这里：</b> <c>AUTH</c>/<c>RATE_LIMIT</c>/<c>SERVER</c>/
/// <c>TIMEOUT</c>/<c>TRANSPORT</c> 是上游 <c>llm-deepseek</c> 自己写下的字面量，
/// <see cref="RetryPolicy.DefaultRetryableCodes"/> 里那几条也是同一批字面量。
/// 本仓不把它们提升到中立集合，是因为中立集合已经有了**唯一的消费者**
/// （默认可重试清单），再加五个"只是字符串相同"的常量不会让任何人少写错一个字。
/// 真正重要的是字面量一致，而不是常量住在哪个类里——所以这里用常量，
/// 并且由测试把"它等于重试策略清单里的那一项"钉住。
/// </para>
/// </remarks>
public static class DeepSeekErrorCodes
{
    /// <summary>provider 的响应不合它自己的协议（缺字段、类型错、块状态错、JSON 坏）。</summary>
    public const string MalformedResponse = "MALFORMED_RESPONSE";

    /// <summary>请求里出现了这条路由无法表达的内容。</summary>
    public const string UnsupportedContent = "UNSUPPORTED_CONTENT";

    /// <summary>请求本身不合法（工具调用与结果对不上、缺图片、系统更新位置不对）。</summary>
    public const string InvalidRequest = "INVALID_REQUEST";

    /// <summary>原生思考签名无法使用（外来、跨模型、形状不合），已降级为中立内容。</summary>
    public const string InvalidReplayState = "INVALID_REPLAY_STATE";

    /// <summary>流在 <c>message_stop</c> 之前就结束了。</summary>
    public const string StreamClosed = "STREAM_CLOSED";

    /// <summary>这条路由不支持请求里那个推理强度。</summary>
    /// <remarks>
    /// 与 <c>Dsh.Llm.LlmServiceErrorCodes.UnsupportedReasoningEffort</c> 同一个字面量。
    /// 两处都在用：服务层在"请求的强度不在适配器声明的集合里"时拒，适配器在
    /// "强度拼写不是 DeepSeek 认得的那四个"时拒。两种拒绝对下游是同一件事。
    /// </remarks>
    public const string UnsupportedReasoningEffort = "UNSUPPORTED_REASONING_EFFORT";

    /// <summary>凭据缺失或不可用。</summary>
    public const string Auth = "AUTH";

    /// <summary>瞬时限流。</summary>
    public const string RateLimit = "RATE_LIMIT";

    /// <summary>provider 侧故障。</summary>
    public const string Server = "SERVER";

    /// <summary>空闲超时。</summary>
    public const string Timeout = "TIMEOUT";

    /// <summary>传输层失败（DNS、连接被重置、body 读挂掉）。</summary>
    public const string Transport = "TRANSPORT";

    /// <summary>本适配器没有声明的模型。</summary>
    public const string UnknownModel = "UNKNOWN_MODEL";

    /// <summary>拼出"未被上面任何一类命中"的 HTTP 状态码。</summary>
    /// <param name="status">HTTP 状态码。</param>
    /// <returns>形如 <c>HTTP_418</c> 的码。</returns>
    /// <remarks>
    /// <b>为什么保留状态码而不是一律归成 <c>SERVER</c>：</b> 一个未分类的 4xx
    /// 与一个未分类的 5xx 对排障的人是两件事，而它们对重试策略是同一件事
    /// （都不在默认可重试集合里）。把状态码留在码里，两者都不丢。
    /// </remarks>
    public static string Http(int status) =>
        string.Concat("HTTP_", status.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
