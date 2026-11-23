namespace Dsh.Lsp.Stdio;

/// <summary>
/// LSP 协议翻译的错误码（上游 <c>@deepseek-ai/dsh-lsp</c> 的 <c>LspError</c> 码表的本仓投影）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这里只落翻译层用到的那个码。</b> 上游 <c>LspError</c> 的码表比这宽（含传输、定位等），
/// 但本片只落 <c>translate.ts</c>——**不为"将来可能用到"预先造码**，
/// 那样会让码表与真实需求脱节，而空码表是最容易被误用的东西。
/// </remarks>
public enum LspErrorCode
{
    /// <summary>服务端返回的结果结构不合法。</summary>
    MalformedResponse,
}

/// <summary>
/// LSP 操作失败（上游 <c>LspError</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 它带一个封闭的码。</b> 调用方按码决定怎么办：重试、改请求、还是放弃。
/// </remarks>
public sealed class LspError : Exception
{
    /// <summary>构造一条 LSP 失败。</summary>
    /// <param name="message">说明。</param>
    /// <param name="code">分类码。</param>
    public LspError(string message, LspErrorCode code)
        : base(message)
    {
        Code = code;
    }

    /// <summary>分类码。</summary>
    public LspErrorCode Code { get; }
}

/// <summary>一个 LSP 文本位置（上游 <c>LspPosition</c>／<c>WirePosition</c>）。</summary>
/// <param name="Line">从 0 起的行号。</param>
/// <param name="Character">从 0 起的字符偏移（UTF-16 码元）。</param>
/// <remarks>
/// <b>⚠️ <c>Character</c> 是 <b>UTF-16 码元</b>偏移，不是码点偏移。</b> 一个 emoji（代理对）
/// 占两个码元。按码点数会让光标在含 emoji 的行上定位错位——**而错位只发生在那一行，
/// 很容易被当成"偶尔不准"**。
/// </remarks>
public readonly record struct LspPosition(int Line, int Character);

/// <summary>一个 LSP 文本区间（上游 <c>LspRange</c>）。</summary>
/// <param name="Start">起点（含）。</param>
/// <param name="End">终点（含）。</param>
public readonly record struct LspRange(LspPosition Start, LspPosition End);

/// <summary>一个可跳转的位置（上游 <c>LspLocation</c>）。</summary>
/// <param name="Uri">目标文档 URI。</param>
/// <param name="Range">目标区间。</param>
public sealed record LspLocation(string Uri, LspRange Range);

/// <summary>一次悬停结果（上游 <c>LspHover</c>）。</summary>
/// <param name="Contents">渲染后的文本内容。</param>
/// <param name="Range">可选的关联区间。</param>
public sealed record LspHover(string Contents, LspRange? Range = null);

/// <summary>本宿主支持的 LSP 操作（上游 <c>LspOperation</c>）。</summary>
public enum LspOperation
{
    /// <summary>跳转到定义。</summary>
    GoToDefinition,

    /// <summary>查找引用。</summary>
    FindReferences,

    /// <summary>跳转到实现。</summary>
    GoToImplementation,

    /// <summary>悬停信息。</summary>
    Hover,
}
