namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>工具结论的构造与规范化（上游 <c>index.ts</c> 里那族 <c>tool*Result</c> 函数）。</summary>
/// <remarks>
/// <para>
/// <b>它们全都落在 <see cref="ToolExecutionResult"/> 上，不在注册表上。</b> 上游把这些写成模块级
/// 自由函数，因为它们不读注册表状态；本仓照这个形状收成一个静态类，于是"一个失败结果长什么样"
/// 只有一个来源——策略拒绝、未知工具、工具自己抛、取消，四条路都走这里。
/// </para>
/// <para>
/// <b>失败的消息**不带** <c>Error: </c> 信封，内容**带**。</b> 上游同一份文本有两个消费者：
/// <see cref="ToolFailure.Message"/> 进会话日志与路由，面向模型的 <see cref="TextBlock"/>
/// 带前缀。把两处写成一个常量，日志里就会出现模型才该看到的信封。
/// </para>
/// </remarks>
public static class ToolOutcomes
{
    /// <summary>工具体已经开始执行之后被取消的规范分类（上游 <c>TOOL_ABORTED</c>）。</summary>
    public const string AbortedCode = "ABORTED";

    /// <summary>工具体还没开始执行就被取消的规范分类（上游 <c>TOOL_ABORTED_BEFORE_DISPATCH</c>）。</summary>
    public const string AbortedBeforeDispatchCode = "ABORTED_BEFORE_DISPATCH";

    /// <summary>取消类失败的错误类名；上游两支都写 <c>AbortError</c>。</summary>
    public const string AbortedName = "AbortError";

    /// <summary>成功值没过输出契约时的分类（上游 <c>INVALID_TOOL_OUTPUT</c>）。</summary>
    public const string InvalidOutputCode = "INVALID_TOOL_OUTPUT";

    /// <summary>把一个异常物化成失败结果。</summary>
    /// <param name="error">捕获到的异常。</param>
    /// <returns>带模型可读内容与可路由身份的失败。</returns>
    public static ToolExecutionResult Failure(Exception error) =>
        Failure(MessageOf(error), InfoOf(error));

    /// <summary>把一条消息物化成失败结果。</summary>
    /// <param name="message">人读消息，**不带** <c>Error: </c> 信封。</param>
    /// <param name="info">机器可路由身份；省略表示没有。</param>
    /// <returns>失败结果。</returns>
    public static ToolExecutionResult Failure(string message, ToolErrorInfo? info = null) =>
        new ToolExecutionResult.Failure(
            new ToolFailure(message, info),
            [new TextBlock($"Error: {message}")]);

    /// <summary>工具体已开始执行之后被取消。</summary>
    /// <param name="prior">被取代的那个结果；它的附加上下文会被**保留**。</param>
    /// <returns>规范取消失败。</returns>
    /// <remarks>
    /// <b>保留 <paramref name="prior"/> 的附加上下文不是顺手。</b> 取消取代的是"成功"，
    /// 而那条成功可能已经由工具体攒下了要附到下一次请求上的上下文（例如一次部分完成的检索
    /// 记下的来源）。丢掉它们会让模型拿到"这次什么也没发生"的假象。
    /// </remarks>
    public static ToolExecutionResult Aborted(IReadOnlyList<UserMessage>? prior = null) =>
        Cancelled("tool call aborted", AbortedCode, prior);

    /// <summary>工具体还没开始执行就被取消。</summary>
    /// <param name="prior">被取代的那个结果；它的附加上下文会被保留。</param>
    /// <returns>规范取消失败。</returns>
    public static ToolExecutionResult AbortedBeforeDispatch(IReadOnlyList<UserMessage>? prior = null) =>
        Cancelled("tool call aborted before dispatch", AbortedBeforeDispatchCode, prior);

    /// <summary>从策略反馈里推一条失败消息（不改它渲染出来的那些块）。</summary>
    /// <param name="content">拦下这次调用的那份反馈内容。</param>
    /// <returns>逐块拼出来的消息；一块都没有时是一条固定文案。</returns>
    /// <remarks>
    /// <b>非文本块按 <c>[type content]</c> 占位。</b> 上游同一句：日志与路由需要一条人读消息，
    /// 但它**不能**因此改写模型看到的那几块——所以这里只推消息，内容原样带过。
    /// </remarks>
    public static string FailureMessage(IReadOnlyList<ContentBlock> content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var text = string.Join(
            "\n",
            content.Select(block => block is TextBlock textBlock ? textBlock.Text : $"[{block.Type} content]"));

        return text.Length > 0 ? text : "tool result blocked by post-execute policy";
    }

    /// <summary>把一条结论复制成"注册表自己拥有的一份"。</summary>
    /// <param name="result">候选结论。</param>
    /// <returns>内容容器已复制、元数据已快照的结论。</returns>
    /// <remarks>
    /// <para>
    /// <b>本仓的"物化"比上游窄，这是实话。</b> 上游 <c>materializePresentation</c> 要把
    /// 整条结论过一遍 <c>snapshotJsonValue</c> 再 <c>deepFreeze</c>：TS 的记录是可变的，
    /// 监听器拿到它之后能改，所以"派发结束"与"观察者看到"之间必须夹一次冻结。
    /// 本仓的结论是 <c>union</c> 上的记录，字段全是只读的，也**没有** <c>Object.freeze</c>
    /// 的对应物（`C310`）——于是这里只剩两件真事：把内容容器换成本注册表自己的数组
    /// （渲染器交回来的那份可能被它自己继续持有），把元数据深拷一次。
    /// </para>
    /// <para>
    /// <b>不做"损失了就抛"的校验。</b> 上游那条 <c>TypeError</c> 防的是
    /// "内容里混进不可序列化的东西"，而 <see cref="ContentBlock"/> 是封闭的联合：
    /// 不可序列化的块**构造不出来**。剩下唯一的自由位是元数据，而它按协议只该是 JSON 纯值。
    /// </para>
    /// </remarks>
    public static ToolExecutionResult Materialize(ToolExecutionResult result) =>
        result switch
        {
            ToolExecutionResult.Success success => success with
            {
                Content = Copy(success.Content),
                Meta = JsonValues.SnapshotValue(success.Meta),
                AdditionalContexts = Copy(success.AdditionalContexts),
            },
            ToolExecutionResult.Failure failure => failure with
            {
                Content = Copy(failure.Content),
                Meta = JsonValues.SnapshotValue(failure.Meta),
                AdditionalContexts = Copy(failure.AdditionalContexts),
            },
            _ => throw new InvalidOperationException("unknown tool execution result case"),
        };

    /// <summary>一条异常的模型可读消息。</summary>
    /// <param name="error">捕获到的异常。</param>
    /// <returns>异常自己的消息。</returns>
    /// <remarks>
    /// <b>上游那三层兜底（<c>instanceof</c> / 鸭子类型 / <c>String()</c>）在本仓不成立。</b>
    /// C# 只能抛 <see cref="Exception"/>，而 <see cref="Exception.Message"/> 永远拿得到——
    /// 上游写三层是因为 JS 能 <c>throw</c> 任何值，甚至能抛一个会让属性访问炸掉的代理。
    /// </remarks>
    public static string MessageOf(Exception error) => error.Message;

    /// <summary>这次调用是不是失败。</summary>
    /// <param name="result">工具结论。</param>
    /// <returns><see cref="ToolExecutionResult.Failure"/> 为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>在联合层面做通用判断要集中在一处。</b> 上游 <c>result.isError</c> 是记录上的一格，
    /// 本仓由事例类型回答——写散了就会有人先读 <c>.Content</c> 再判类型，而那在联合上不成立。
    /// </remarks>
    public static bool IsError(ToolExecutionResult result) =>
        result is ToolExecutionResult.Failure;

    /// <summary>这次结论面向模型的内容。</summary>
    /// <param name="result">工具结论。</param>
    /// <returns>那一串内容块。</returns>
    public static IReadOnlyList<ContentBlock> ContentOf(ToolExecutionResult result) =>
        result switch
        {
            ToolExecutionResult.Success success => success.Content,
            ToolExecutionResult.Failure failure => failure.Content,
            _ => throw new InvalidOperationException("unknown tool execution result case"),
        };

    /// <summary>这次成功结论的规范值。</summary>
    /// <param name="result">工具结论。</param>
    /// <returns>那个值。</returns>
    /// <exception cref="InvalidOperationException">结论是失败——失败没有成功值。</exception>
    /// <remarks>
    /// <b>失败上取成功值要抛，不能返回 <see langword="null"/>。</b> "失败"与"成功返回了 null"
    /// 是两件事；把前者读成后者会让一条被包装器改写成失败的结论悄悄重新跑一遍输出契约。
    /// </remarks>
    public static object? ValueOf(ToolExecutionResult result) =>
        result switch
        {
            ToolExecutionResult.Success success => success.Value,
            ToolExecutionResult.Failure => throw new InvalidOperationException(
                "a failed tool result has no successful value"),
            _ => throw new InvalidOperationException("unknown tool execution result case"),
        };

    /// <summary>这次结论要附到下一次请求上的上下文。</summary>
    /// <param name="result">工具结论。</param>
    /// <returns>上下文；没有时为 <see langword="null"/>。</returns>
    public static IReadOnlyList<UserMessage>? ContextsOf(ToolExecutionResult result) =>
        result switch
        {
            ToolExecutionResult.Success success => success.AdditionalContexts,
            ToolExecutionResult.Failure failure => failure.AdditionalContexts,
            _ => throw new InvalidOperationException("unknown tool execution result case"),
        };

    /// <summary>换掉这次结论面向模型的内容，其余字段保持。</summary>
    /// <param name="result">工具结论。</param>
    /// <param name="content">新内容。</param>
    /// <returns>换过内容的新结论。</returns>
    public static ToolExecutionResult WithContent(
        ToolExecutionResult result,
        IReadOnlyList<ContentBlock> content) =>
        result switch
        {
            ToolExecutionResult.Success success => success with { Content = content },
            ToolExecutionResult.Failure failure => failure with { Content = content },
            _ => throw new InvalidOperationException("unknown tool execution result case"),
        };

    /// <summary>换掉这次结论要附上的上下文，其余字段保持。</summary>
    /// <param name="result">工具结论。</param>
    /// <param name="contexts">新上下文；<see langword="null"/> 表示没有。</param>
    /// <returns>换过上下文的新结论。</returns>
    public static ToolExecutionResult WithContexts(
        ToolExecutionResult result,
        IReadOnlyList<UserMessage>? contexts) =>
        result switch
        {
            ToolExecutionResult.Success success => success with { AdditionalContexts = contexts },
            ToolExecutionResult.Failure failure => failure with { AdditionalContexts = contexts },
            _ => throw new InvalidOperationException("unknown tool execution result case"),
        };

    /// <summary>把一条 <c>tools/execute</c> 瀑布的返回值摊成一条结论。</summary>
    /// <param name="value">最外层监听器的返回值。</param>
    /// <returns>摊平之后的结论。</returns>
    /// <exception cref="InvalidOperationException">返回值不是一条工具结论。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么要专门一个，而不是复用 <c>SettleAsync</c>。</b>
    /// <see cref="ToolExecutionResult"/> 是 <c>union</c>，而环绕包装器手写一条结论时交回来的是
    /// **事例**（<c>Success</c> / <c>Failure</c>，它们是事例记录，不是联合的子类）——于是
    /// <c>case T direct</c> 接不住它。这里把三支都认：已经是联合、装的是成功事例、装的是失败事例。
    /// </para>
    /// <para>
    /// <b>它是公开的，因为包装器自己也要摊平内层。</b> 一个挂在 <c>tools/execute</c> 上的环绕
    /// 包装器拿到 <c>next()</c> 之后必须先把"内层交回来的那个东西"摊开才能读它（超时包装器要判
    /// 结论是不是错误、取消包装器要保留附加上下文）。留在注册表里当私有方法的话，每个包装器都会
    /// 各写一份三支判断——而三支判断**漏一支的症状是运行期炸**，不是编译期。
    /// </para>
    /// </remarks>
    public static async Task<ToolExecutionResult> SettleResultAsync(object? value)
    {
        object? settled;
        switch (value)
        {
            case Task<ToolExecutionResult> typed:
                settled = await typed.ConfigureAwait(false);
                break;
            case Task<object> boxed:
                settled = await boxed.ConfigureAwait(false);
                break;
            case Task other:
                await other.ConfigureAwait(false);
                throw new InvalidOperationException(
                    "a tools/execute listener returned a task without a value");
            default:
                settled = value;
                break;
        }

        return settled switch
        {
            ToolExecutionResult result => result,
            ToolExecutionResult.Success success => success,
            ToolExecutionResult.Failure failure => failure,
            _ => throw new InvalidOperationException(
                $"a tools/execute listener returned {settled?.GetType().Name ?? "null"}, not a tool execution result"),
        };
    }

    /// <summary>一条异常的可路由身份。</summary>
    /// <param name="error">捕获到的异常。</param>
    /// <returns>harness 错误带类名与分类；其它异常没有结构化身份。</returns>
    /// <remarks>
    /// <b>只有 <see cref="HarnessError"/> 进这一格。</b> 上游按 <c>error instanceof HarnessError</c>
    /// 判，注释强调"鸭子类型与跨 realm 都不算"；本仓的对应物是类型判定，而
    /// <see cref="HarnessErrors.IsHarnessError"/> 已经把"跨 AssemblyLoadContext 的副本"排除在外。
    /// </remarks>
    public static ToolErrorInfo? InfoOf(Exception error) =>
        HarnessErrors.IsHarnessError(error) && error is HarnessError harness
            ? new ToolErrorInfo(harness.Name, harness.Code)
            : null;

    private static ToolExecutionResult Cancelled(
        string message,
        string code,
        IReadOnlyList<UserMessage>? prior) =>
        new ToolExecutionResult.Failure(
            new ToolFailure(message, new ToolErrorInfo(AbortedName, code)),
            [new TextBlock($"Error: {message}")],
            AdditionalContexts: prior is { Count: > 0 } ? [.. prior] : null);

    private static IReadOnlyList<ContentBlock> Copy(IReadOnlyList<ContentBlock> content) => [.. content];

    private static IReadOnlyList<UserMessage>? Copy(IReadOnlyList<UserMessage>? contexts) =>
        contexts is { Count: > 0 } ? [.. contexts] : null;
}

/// <summary>
/// 工具（或它的投影器）返回了不合自己声明的输出（上游 <c>ToolOutputError</c>）。
/// </summary>
/// <remarks>
/// <b>这是一条 harness 错误，因此可路由。</b> 上游注释写明它 <c>code: 'INVALID_TOOL_OUTPUT'</c>，
/// 于是模型那头读到的是"这个工具坏了"，而不是"你参数给错了"——两者纠错动作完全不同。
/// </remarks>
public sealed class ToolOutputError : HarnessError
{
    /// <summary>造一条输出违约。</summary>
    /// <param name="toolName">出问题的工具名。</param>
    /// <param name="violations">按校验序排好的违约描述。</param>
    public ToolOutputError(string toolName, IReadOnlyList<string> violations)
        : base(
            $"tool \"{toolName}\" returned invalid output: {string.Join("; ", violations)}",
            ToolOutcomes.InvalidOutputCode)
    {
        ArgumentNullException.ThrowIfNull(violations);
        Violations = [.. violations];
    }

    /// <summary>按校验序排好的违约描述。</summary>
    public IReadOnlyList<string> Violations { get; }

    /// <summary>把一次投影器异常归一成输出违约。</summary>
    /// <param name="toolName">出问题的工具名。</param>
    /// <param name="projector">投影器名（<c>render</c> 或 <c>presentationMeta</c>）。</param>
    /// <param name="error">投影器抛出的异常。</param>
    /// <returns>输出违约。</returns>
    public static ToolOutputError Projection(string toolName, string projector, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return new ToolOutputError(toolName, [$"output.{projector} failed: {error.Message}"]);
    }
}
