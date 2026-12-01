namespace Dsh.Acp;

/// <summary>
/// ACP 的两类标准协议错误（上游 <c>RequestError.invalidParams</c> / <c>internalError</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它为什么在 <c>Dsh.Acp</c> 自己这一层，而不是复用 SDK 帧层的错误类型。</b>
/// ACP 是**另一个协议**：它的错误码、detail 写法、以及"哪类失败算哪类错误"的规则
/// 都由 ACP 规范决定。复用 SDK 的 <c>JsonRpcResponseError</c> 会让两个协议的错误面
/// 强行合流——而它们的 <c>-32602</c> 语义并不相同（ACP 用它表示"调用方给错了"，
/// SDK 那边这个码根本没出现）。
/// </para>
/// <para>
/// <b>⚠️ 两类错误的分界不是"严重程度"，是"谁的错"：</b>
/// </para>
/// <list type="bullet">
/// <item><b><c>invalidParams</c>（<c>-32602</c>）：调用方给错了东西。</b>
/// 未知会话 id、会话已激活、不可恢复、cwd 不匹配、cwd 不是绝对路径、
/// MCP 配置非法、模型配置非法——**都是"再调一次也一样"的输入问题**。</item>
/// <item><b><c>internalError</c>（<c>-32603</c>）：宿主自己的问题。</b>
/// bridge 已销毁、连接在会话创建中途关闭、代理被外部摘掉、close 失败——
/// <b>都是"输入没错但这一侧坏了"</b>。</item>
/// </list>
/// <para>
/// 这条分界线有实际后果：ACP 客户端通常会对 <c>invalidParams</c> **不重试**（改输入才有意义），
/// 而对 <c>internalError</c> 可能重试或提示用户。**把它们合成一类会让这两种处置都变错。**
/// </para>
/// </remarks>
public static class AcpProtocolError
{
    /// <summary>JSON-RPC 的 <c>invalid params</c> 码。</summary>
    public const int InvalidParamsCode = -32602;

    /// <summary>JSON-RPC 的 <c>internal error</c> 码。</summary>
    public const int InternalErrorCode = -32603;

    /// <summary>JSON-RPC 的 <c>method not found</c> 码。</summary>
    public const int MethodNotFoundCode = -32601;

    /// <summary>JSON-RPC 的 <c>invalid request</c> 码。</summary>
    public const int InvalidRequestCode = -32600;

    /// <summary>
    /// 造一个"调用方给错了"的协议错误（上游 <c>invalidParams(detail)</c>）。
    /// </summary>
    /// <param name="detail">给调用方看的、协议安全的细节。</param>
    /// <returns>一个 <see cref="AcpRequestException"/>，码为 <c>-32602</c>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="detail"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ <paramref name="detail"/> 会原样进 wire</b>（上游同样把它塞进
    /// `RequestError.invalidParams(undefined, detail)` 的 message）。所以它必须是
    /// **协议安全**的——不含栈、不含宿主路径、不含内部标识符。调用点自己负责这件事，
    /// 这一层只做透传。
    /// </remarks>
    public static AcpRequestException InvalidParams(string detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return new AcpRequestException(InvalidParamsCode, detail);
    }

    /// <summary>
    /// 造一个"宿主自己的问题"的协议错误（上游 <c>internalError(detail)</c>）。
    /// </summary>
    /// <param name="detail">给调用方看的、协议安全的细节。</param>
    /// <returns>一个 <see cref="AcpRequestException"/>，码为 <c>-32603</c>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="detail"/> 为 <see langword="null"/>。</exception>
    public static AcpRequestException Internal(string detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return new AcpRequestException(InternalErrorCode, detail);
    }

    /// <summary>
    /// 造一个“方法没注册”的协议错误（SDK 的 <c>RequestError.methodNotFound</c>）。
    /// </summary>
    /// <param name="detail">给调用方看的、协议安全的细节。</param>
    /// <returns>一个 <see cref="AcpRequestException"/>，码为 <c>-32601</c>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="detail"/> 为 <see langword="null"/>。</exception>
    public static AcpRequestException MethodNotFound(string detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return new AcpRequestException(MethodNotFoundCode, detail);
    }

    /// <summary>
    /// 把一个内部失败收敛成协议错误：**配置类错算调用方的，其余算宿主的**。
    /// </summary>
    /// <param name="error">被捕获的异常。</param>
    /// <returns>该抛给客户端的协议错误。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这条规则来自上游三处逐字相同的写法</b>：
    /// <c>if (error instanceof AcpMcpConfigError) throw invalidParams(error.message)</c>、
    /// <c>if (error instanceof AcpModelConfigError) throw invalidParams(error.message)</c>、
    /// 以及内容准入那一支的 <c>internalError(admissionFailure.message)</c>。
    /// </para>
    /// <para>
    /// <b>为什么配置错算调用方的：</b>MCP 配置与模型选择都是**客户端在请求里给的东西**。
    /// 它给了一个不存在的服务器名或一个不匹配的模型，再调一次也不会好——那是
    /// <c>invalidParams</c>。而"内容准入失败"是宿主这一侧处理不了那条消息，
    /// 同样的输入可能换一个部署就行——那是 <c>internalError</c>。
    /// </para>
    /// <para>
    /// <b>⚠️ 未知异常一律算 <c>internalError</c>，不吞、不猜。</b>把它算成
    /// <c>invalidParams</c> 会让客户端以为"改输入就能好"，而实际是宿主坏了——
    /// 那会把一个需要人修的问题变成一次无意义的重试。
    /// </para>
    /// </remarks>
    public static AcpRequestException FromFailure(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error switch
        {
            AcpRequestException protocol => protocol,
            AcpMcpConfigException mcp => InvalidParams(mcp.Message),
            AcpModelConfigException model => InvalidParams(model.Message),
            _ => Internal(error.Message),
        };
    }
}

/// <summary>
/// 一条要交给 ACP 帧层的请求错误（上游 <c>RequestError</c> 的等价物）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是异常而不是一个返回值</b>：上游那两处都是 <c>throw invalidParams(...)</c>，
/// 由帧层统一收敛成 error 响应。返回值的形态会让每个调用点都要自己判断
/// "这是错误还是结果"，而那种判断在深嵌套里最容易漏。
/// </para>
/// <para>
/// <b>⚠️ 它只带码与 message，不带 <c>data</c>。</b> 上游
/// <c>RequestError.invalidParams(undefined, detail)</c> 的第一个参数就是 <c>data</c>，
/// 传的是 <c>undefined</c>——**两类错误都不带 <c>data</c>**。给 <c>data</c> 留一个口子
/// 会让调用点开始往里塞细节，而 ACP 客户端不会读它。
/// </para>
/// </remarks>
public sealed class AcpRequestException(int code, string message) : Exception(message)
{
    /// <summary>线上的 <c>error.code</c>。</summary>
    public int Code { get; } = code;

    /// <summary>这是不是一个"调用方给错了"的错误（<c>-32602</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 用它而不是比较魔法数字。</b>调用点判"该不该提示用户改输入"时，
    /// 这个属性把码的语义说清楚了；直接写 <c>Code == -32602</c> 会在别处复现同一个数字。
    /// </remarks>
    public bool IsInvalidParams => Code == AcpProtocolError.InvalidParamsCode;
}
