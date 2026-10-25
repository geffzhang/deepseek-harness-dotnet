namespace Dsh.Ai;

using System.Text.RegularExpressions;

/// <summary>dsh 的错误基类：稳定的机器可路由 <c>code</c> + 可链式的 <c>cause</c>。</summary>
/// <remarks>
/// <para>
/// <b><c>Code</c> 与 <see cref="Exception.Message"/> 的分工是硬约定：路由只看
/// <see cref="Code"/>，人读只看 <see cref="Exception.Message"/>，两者永不互换。</b>
/// 上游把这一条写进了每个消费点的注释（"route on this, never by parsing message"）；
/// 本仓照抄，因为"按消息文本判错"是所有多语言移植里最早退化的那一条。
/// </para>
/// <para>
/// 上游的 <c>name</c> 取 <c>new.target.name</c>（子类构造器名）。C# 用
/// <see cref="object.GetType"/> 的 <see cref="Type.Name"/>，语义相同，
/// 而且是**运行时真实类型**而不是构造点类型——子类不会报父类的名字。
/// </para>
/// </remarks>
public class HarnessError : Exception
{
    /// <summary>构造一个 harness 错误。</summary>
    /// <param name="message">人类可读的失败摘要。</param>
    /// <param name="code">稳定的机器可路由失败分类。</param>
    /// <param name="innerException">被包装的原始失败。</param>
    public HarnessError(string message, string code, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentNullException.ThrowIfNull(code);
        Code = code;
    }

    /// <summary>稳定的机器可路由失败分类（例如 <c>RATE_LIMIT</c>）。</summary>
    public string Code { get; }

    /// <summary>错误的名字；对齐上游 <c>Error.name</c> 的取值习惯。</summary>
    public string Name => GetType().Name;
}

/// <summary>provider 或传输失败的可序列化事实；是否可重试由策略决定。</summary>
/// <param name="Message">人类可读的失败描述。</param>
/// <param name="Code">稳定的 provider 中立机器码。</param>
/// <param name="Status">provider 返回的 HTTP 状态（可得时）。</param>
/// <param name="ProviderRetryAfterMs">provider 要求的延迟毫秒（合法且可得时）。</param>
/// <param name="RequestId">provider 签发的不透明请求标识，仅用于诊断。</param>
/// <param name="OffloadImages">
/// 仅当 <paramref name="Code"/> 为 <see cref="LlmErrorCodes.ImageOffloadRequired"/> 时有意义：
/// 还需要卸载多少张**最旧的保留图片**，同一个请求才装得进精确字节预算。
/// </param>
public sealed record LlmFailure(
    string Message,
    string Code,
    int? Status = null,
    double? ProviderRetryAfterMs = null,
    ProviderRequestId? RequestId = null,
    long? OffloadImages = null);

/// <summary>provider 中立的标准失败码。路由与重试策略都用这里的字面量。</summary>
public static class LlmErrorCodes
{
    /// <summary>模型请求因超出上下文窗口被拒绝。</summary>
    public const string ContextWindowExceeded = "CONTEXT_WINDOW_EXCEEDED";

    /// <summary>账号配额或余额耗尽（可去账单页充值的那种）。</summary>
    public const string Quota = "QUOTA";

    /// <summary>账号级别的 token 配额耗尽。</summary>
    public const string AccountQuota = "ACCOUNT_QUOTA";

    /// <summary>
    /// 正常结束但**一个内容块都没有**。
    /// </summary>
    /// <remarks>
    /// <b>为什么不把它当"空消息"放过：</b> 上游的判断是——空消息会静默结束这一回合，
    /// 用户和循环都拿不到任何可行动的东西，而模型偶发地吐一个"零输出的 stop"确实存在。
    /// 归类成失败的好处是重试策略可以安全重发（这一回合没产生任何持久结果），
    /// 而归类成空消息则没有任何一层会去修正它。
    /// </remarks>
    public const string EmptyResponse = "EMPTY_RESPONSE";

    /// <summary>提供了凭据但它不可用（**格式错**，不是缺失）。</summary>
    /// <remarks>
    /// <b>故意不在默认可重试集合里：</b> 畸形凭据每次重试都会以同样的方式失败。
    /// 与"缺失凭据"分开是因为修法不同——去改那个值，而不是去补一个值。
    /// </remarks>
    public const string InvalidCredential = "INVALID_CREDENTIAL";

    /// <summary>可卸载图片后重发；<see cref="LlmFailure.OffloadImages"/> 给出还要卸载几张。</summary>
    public const string ImageOffloadRequired = "IMAGE_OFFLOAD_REQUIRED";

    /// <summary>未知失败。上游用同样的字面量作为兜底分类。</summary>
    public const string Unknown = "UNKNOWN";

    /// <summary>调用方取消。</summary>
    /// <remarks>
    /// 上游在 <c>adapterStream</c> 里用 <c>failure.code === 'ABORTED'</c> 判"这是取消不是错误"，
    /// 所以这个字面量是**终态 <c>finish</c> 选 <c>aborted</c> 还是 <c>error</c> 的判据**，
    /// 不是一个普通的分类。
    /// </remarks>
    public const string Aborted = "ABORTED";
}

/// <summary>带可序列化 provider 事实的 LLM 失败。</summary>
/// <remarks>
/// <para>
/// 构造期就把事实校验干净，是因为这些字段会被写进**终态 <c>finish</c> chunk**，
/// 而那个 chunk 会被持久化进会话日志。让一个越界的 <c>status</c>（比如 0 或 700）
/// 进日志，等于让坏数据在下游某个统计里变成 -1 天的延迟。
/// </para>
/// <para>
/// <b>上游不校验 <c>offloadImages</c></b>（只在校验旁路里校验它）。照抄：本类也不校验。
/// 差别是"什么时候发现"，不是"要不要校验"——旁路校验会在归一化时把它丢掉。
/// </para>
/// </remarks>
public sealed class LlmError : HarnessError
{
    /// <summary>构造一个 LLM 失败。</summary>
    /// <param name="message">非空的人类可读失败摘要。</param>
    /// <param name="code">非空的稳定 provider 中立机器码。</param>
    /// <param name="failure">伴随的可序列化事实（不含 <paramref name="message"/>/<paramref name="code"/>）。</param>
    /// <param name="innerException">被包装的原始失败。</param>
    /// <exception cref="ArgumentException">任一校验不通过。</exception>
    public LlmError(string? message, string? code, LlmFailure? failure = null, Exception? innerException = null)
        : base(message ?? string.Empty, code ?? string.Empty, innerException)
    {
        if (string.IsNullOrEmpty(message))
        {
            throw new ArgumentException("LlmError message must be a non-empty string", nameof(message));
        }

        if (string.IsNullOrEmpty(code))
        {
            throw new ArgumentException("LlmError code must be a non-empty string", nameof(code));
        }

        var status = failure?.Status;
        if (status is not null && (status < 100 || status > 599))
        {
            throw new ArgumentException(
                "LlmError status must be an integer from 100 through 599", nameof(failure));
        }

        var retryAfter = failure?.ProviderRetryAfterMs;
        if (retryAfter is not null && (!double.IsFinite(retryAfter.Value) || retryAfter.Value <= 0))
        {
            throw new ArgumentException(
                "LlmError providerRetryAfterMs must be a positive finite number", nameof(failure));
        }

        if (failure?.RequestId is { IsEmpty: true } requestId)
        {
            throw new ArgumentException(
                $"LlmError requestId must be a non-empty string (was \"{requestId.Value}\")", nameof(failure));
        }

        // 事实与 message/code 保持一致：上游在构造函数里重建成同一个对象，
        // 于是"传进来的 failure 与 message 不一致"这种情形根本不可能存在。
        Failure = failure is null
            ? new LlmFailure(message, code)
            : failure with { Message = message, Code = code };
    }

    /// <summary>伴随这个异常的可序列化事实。</summary>
    /// <remarks>
    /// 上游把它挂在异常实例上（<c>this.failure</c>），归一化时按自有属性读取。
    /// 本仓用**显式属性**而不是反射找 <c>failure</c> 字段：反射读属性在 trim 之后
    /// 会静默读不到，只在发布版复现（<c>C022</c> 的同族问题）。见
    /// <see cref="AdapterFailures.Normalize"/>。
    /// </remarks>
    public LlmFailure Failure { get; }
}

/// <summary>把 provider 的错误措辞归类：上下文超限、账号配额、以及其他。</summary>
/// <remarks>
/// <para>
/// <b>为什么靠正则猜措辞而不是靠错误码：</b> OpenAI 兼容 provider 在这两件事上
/// 没有统一码，只有措辞。<c>400</c> 既可能是上下文超限也可能是参数错，
/// 而"上下文超限"必须与"参数错"区分开——前者应当触发压缩后重试，后者应当直接失败。
/// </para>
/// <para>
/// <b>这几条正则的宽松度是刻意的，也是最容易改坏的地方。</b>
/// 每一条都要求"超限的主体"与"上下文"在**同一句里**且中间没有别的量词：
/// 上游注释写明"'exceeds' 只有在它的宾语明确是模型上下文时才安全"，
/// 因为 <c>rate limit exceeded</c> 里也有 <c>exceeded</c>。
/// 改任何一条之前先想清楚它现在拒绝的是哪个反例。
/// </para>
/// </remarks>
public static partial class LlmErrorClassifier
{
    /// <summary>判断一段合并后的错误文本是否表示"超出模型上下文窗口"。</summary>
    /// <param name="detail">provider 的 code / type / message 拼成的一整段文本。</param>
    /// <returns>是上下文超限为 <see langword="true"/>。</returns>
    public static bool IsContextWindowExceededError(string detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return StructuredContextOverflow().IsMatch(detail)
            || MaxContextLength().IsMatch(detail)
            || TooLargeForContext().IsMatch(detail)
            || TooLongForThisModel().IsMatch(detail)
            || ExceedsModelContext().IsMatch(detail);
    }

    /// <summary>判断一段合并后的错误文本是否表示"账号配额/余额耗尽"（而不是瞬时限流）。</summary>
    /// <param name="detail">provider 的 code / type / message 拼成的一整段文本。</param>
    /// <returns>是终态配额耗尽为 <see langword="true"/>。</returns>
    public static bool IsQuotaExceededError(string detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return InsufficientQuota().IsMatch(detail)
            || QuotaExceeded().IsMatch(detail)
            || ExceededQuota().IsMatch(detail)
            || BalanceExhausted().IsMatch(detail)
            || OutOfCredits().IsMatch(detail);
    }

    // 结构化措辞：`context length exceeded` / `context_window_overflow` / `context-limit-exceeded`。
    // 首尾的 `(?:^|[^a-z0-9])` 与 `(?:$|[^a-z0-9])` 就是 JS 里手写的"词边界"，
    // 它比 \b 更严：\b 在 `context` 后面遇到 `_` 不成立，而这里要的是"不是字母数字"。
    [GeneratedRegex(
        @"(?:^|[^a-z0-9])context[\s_-](?:length|window)[\s_-](?:exceed(?:ed|s)?|overflow(?:ed)?|limit[\s_-]exceeded)(?:$|[^a-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StructuredContextOverflow();

    [GeneratedRegex(
        @"\b(?:maximum|max)(?:\s+(?:allowed|supported))?\s+context\s+(?:length|window)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaxContextLength();

    [GeneratedRegex(
        @"\b(?:request|prompt|input|messages?)\s+(?:is\s+|are\s+)?too\s+(?:large|long)\s+for\s+(?:(?:this|the)\s+)?(?:model(?:'s)?\s+)?context(?:\s+window)?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TooLargeForContext();

    [GeneratedRegex(
        @"\b(?:input|prompt|request)\s+(?:is\s+)?too\s+(?:long|large)\s+for\s+(?:this|the)\s+model\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TooLongForThisModel();

    [GeneratedRegex(
        @"\b(?:input|prompt|request|messages?)\b.{0,40}\b(?:exceed(?:s|ed)?|overflows?|is\s+larger\s+than)\b.{0,40}\b(?:the\s+)?(?:model(?:'s)?\s+)?context(?:\s+(?:length|window))?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExceedsModelContext();

    [GeneratedRegex(
        @"\binsufficient[\s_-]+(?:quota|balance|credits?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InsufficientQuota();

    [GeneratedRegex(
        @"\b(?:quota|usage[\s_-]+limit)[\s_-]+(?:exceeded|exhausted|reached)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotaExceeded();

    [GeneratedRegex(
        @"\bexceed(?:ed|s)?[\s_-]+(?:(?:your|the)[\s_-]+)?(?:current[\s_-]+)?quota\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExceededQuota();

    [GeneratedRegex(
        @"\b(?:balance|credits?)[\s_-]+(?:exhausted|depleted)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BalanceExhausted();

    [GeneratedRegex(
        @"\bout[\s_-]+of[\s_-]+(?:credits?|budget)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OutOfCredits();
}

/// <summary>错误渲染与降型。</summary>
public static class HarnessErrors
{
    /// <summary>判断一个捕获值是不是真正的 <see cref="HarnessError"/>。</summary>
    /// <param name="value">捕获到的值。</param>
    /// <returns>是 <see cref="HarnessError"/> 实例为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 上游注释强调：鸭子类型的、跨 realm 的错误**不算**。C# 里"跨 realm"对应"跨
    /// <c>AssemblyLoadContext</c> 的同类副本"，<c>is</c> 同样会拒绝它——
    /// 这正是想要的：两个 ALC 里的同名类型不是同一个类型。
    /// </remarks>
    public static bool IsHarnessError(object? value) => value is HarnessError;

    /// <summary>
    /// 把捕获值渲染成一条**带完整 cause 链**的诊断文本。
    /// </summary>
    /// <param name="value">捕获到的值。</param>
    /// <returns>最外层消息在前，每层 cause 用 <c>": "</c> 追加；聚合错误用 <c>[a; b]</c> 展开。</returns>
    /// <remarks>
    /// <para>
    /// <b>只用于诊断面（消息、通知、日志），产物永远不参与路由。</b>
    /// 上游把这句话写在函数注释里，因为下一步最容易做的事就是"从渲染结果里找关键字"，
    /// 而那会把一个纯展示函数变成隐式判据。
    /// </para>
    /// <para>
    /// <b>为什么不带环检测：</b> 上游用一个 <see cref="HashSet{T}"/> 记录递归路径，
    /// 因为 JS 的 <c>cause</c> 可以被任意对象循环引用。C# 里 <see cref="Exception.InnerException"/>
    /// 只能经构造函数设置，**环在类型系统上就构造不出来**——写环检测等于写一段
    /// 永远只会被自己的测试触发的代码。这条差异记在 <c>C069</c>。
    /// </para>
    /// <para>
    /// <b>上游的 <c>cause</c> 可以是任意值</b>（<c>ErrorOptions.cause</c> 无类型约束），
    /// C# 的 <see cref="Exception.InnerException"/> 只能是 <see cref="Exception"/>。
    /// 于是"包装一个对象型 cause"这条路在本仓不存在——它本来也只出现在
    /// <c>new HarnessError(String(value), 'UNKNOWN', { cause: value })</c> 里，
    /// 本仓对应写法是把非异常值转成字符串当消息，不需要 cause。
    /// </para>
    /// </remarks>
    public static string RenderChain(object? value) => RenderCore(value);

    private static string RenderCore(object? value)
    {
        try
        {
            if (value is not Exception error)
            {
                return value switch
                {
                    null => "null",
                    string text => text,
                    _ => value.ToString() ?? string.Empty,
                };
            }

            var message = error.Message.Length == 0 ? error.GetType().Name : error.Message;
            var members = error is AggregateException aggregate && aggregate.InnerExceptions.Count > 0
                ? " [" + string.Join("; ", aggregate.InnerExceptions.Select(RenderCore)) + "]"
                : string.Empty;
            // AggregateException 的 InnerException 定义上就是 InnerExceptions[0]，不是独立的 cause；
            // JS 的 AggregateError 不传 options.cause 时没有 cause。照上游渲染会把第一个成员重复一遍。
            var cause = error is AggregateException || error.InnerException is null
                ? string.Empty
                : RenderCore(error.InnerException);

            // 形如 `new HarnessError(String(value), code, { cause: value })` 的包装会把 cause
            // 原样重复一遍；再渲染一次只会增加噪声。
            var causeText = cause.Length == 0 || string.Equals(cause, message, StringComparison.Ordinal)
                ? string.Empty
                : ": " + cause;
            return message + members + causeText;
        }
        catch (Exception)
        {
            // 只有恶意重写的 Message/Name getter、或 ToString() 会抛到这儿。
            // 本函数喂给 UI 通知与日志，任何异常都不许逃出去；
            // 内层帧各自 catch 自己的抛出，所以塌掉的只有那一帧，不是整条链。
            return "<unrenderable value>";
        }
    }
}
