namespace Dsh.Ai;

/// <summary>API key 为什么不能用于 HTTP 头。</summary>
public enum ApiKeyRejection
{
    /// <summary>trim 之后是空串。</summary>
    Empty,

    /// <summary>含 HTTP 头值携带不了的字符。</summary>
    IllegalCharacters,
}

/// <summary>对一个**已提供**的 API key 的判定。</summary>
/// <param name="Ok">是否可用。</param>
/// <param name="Value">可用时的 trim 后值。</param>
/// <param name="Reason">不可用时的原因。</param>
public readonly record struct ApiKeyCheck(bool Ok, string? Value, ApiKeyRejection? Reason)
{
    /// <summary>判定为可用。</summary>
    /// <param name="value">trim 后的 key。</param>
    /// <returns>判定。</returns>
    public static ApiKeyCheck Usable(string value) => new(true, value, null);

    /// <summary>判定为不可用。</summary>
    /// <param name="reason">原因。</param>
    /// <returns>判定。</returns>
    public static ApiKeyCheck Rejected(ApiKeyRejection reason) => new(false, null, reason);
}

/// <summary>一份"看起来合法"的 provider API key 的唯一判定（上游 <c>api-key.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么这条判定属于传输层而不是某个 provider 的策略：</b> 上游注释说得很清楚——
/// 可打印 ASCII（不含空格）是 HTTP 头值能**逐字携带**的字符集，任何已知 provider 的
/// key 都在这个集合里。超出集合的 key 根本到不了 provider：<c>fetch</c> 会拒绝构造头，
/// 而它报的是一个 UTF-16 码点，不是"该改哪个设置"。
/// </para>
/// <para>
/// <b>故意不含 Latin-1。</b> 一个 HTTP 头确实能带 Latin-1，但没有 provider 发这种 key，
/// 放它进来等于用一个"本地能看懂的拒绝"换一个"远端不解释的 401"。
/// </para>
/// </remarks>
public static class ApiKeys
{
    /// <summary>
    /// HTTP 头值能逐字携带、且已知 provider key 都在其中的字符集：可打印 ASCII，不含空格。
    /// </summary>
    /// <remarks>
    /// 用 <c>[!-~]</c> 而不是"不是控制字符且不是空白"：前者是一个封闭的显式集合，
    /// 后者要一直在脑子里推导 <c>\u007F</c>（DEL）与各种空白算不算。
    /// </remarks>
    private const char LowestLegal = '\u0021';
    private const char HighestLegal = '\u007e';

    /// <summary>判定一个**已提供**的 API key，先静默 trim 首尾空白。</summary>
    /// <param name="raw">刚刚配置、存储或输入的那个值。</param>
    /// <returns>trim 后的 key，或它为什么不可用。</returns>
    /// <remarks>
    /// <b>静默 trim 是刻意的</b>：一个前后带空格的 key 只有一种读法。其余缺陷一律上报。
    /// <b>"没提供"是这里永远看不到的状态</b>——一个不指定凭据引用的配置会走 provider
    /// 自己的环境发现或 OAuth，所以"到底提供没提供"由调用方先判，不归这里管。
    /// </remarks>
    public static ApiKeyCheck NormalizeApiKey(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var value = JsText.Trim(raw);
        if (value.Length == 0)
        {
            return ApiKeyCheck.Rejected(ApiKeyRejection.Empty);
        }

        foreach (var c in value)
        {
            if (c < LowestLegal || c > HighestLegal)
            {
                return ApiKeyCheck.Rejected(ApiKeyRejection.IllegalCharacters);
            }
        }

        return ApiKeyCheck.Usable(value);
    }

    /// <summary>接受一个已提供的凭据，或把它判成不可用。</summary>
    /// <param name="raw">提供的凭据原文。</param>
    /// <param name="package">拒绝时前缀在诊断里的包名。</param>
    /// <param name="reference">这个值从哪条凭据引用解析出来的。</param>
    /// <returns>trim 后可用的 key。</returns>
    /// <exception cref="LlmError">凭据不可用（<see cref="LlmErrorCodes.InvalidCredential"/>）。</exception>
    /// <remarks>
    /// <para>
    /// <b>key 本身绝不进消息。</b> 只报"去哪改"（<paramref name="reference"/>）——
    /// 把秘密的任何一段回显进日志或界面，正是这条诊断要避免的那件事。
    /// </para>
    /// <para>
    /// 上游把这条放在 <c>index.ts</c> 而不是 <c>api-key.ts</c>，理由是"让判定模块保持零依赖"。
    /// 本仓两者同在一个程序集里，依赖不成问题，但**留在同一个文件里**仍然值得：
    /// 它把"判定"和"判定失败怎么报"放在一眼能对上的地方，而这两者一起才是行为。
    /// </para>
    /// </remarks>
    public static string AssertUsableApiKey(string raw, string package, string reference)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(reference);

        var checkedKey = NormalizeApiKey(raw);
        if (checkedKey.Ok)
        {
            return checkedKey.Value!;
        }

        // 诊断里点名"设置页"作为通常的写入者，而不是唯一的写入者：
        // 同一个值也可能来自手改的 .env 或 shell 导出，而那种部署根本没有设置页。
        throw new LlmError(
            checkedKey.Reason == ApiKeyRejection.Empty
                ? $"{package}: the API key resolved from {reference} is blank; set {reference} to the raw key"
                  + " (the web Models page writes it) or export it in the launching environment"
                : $"{package}: the API key resolved from {reference} contains characters no HTTP header can carry;"
                  + $" set {reference} to the raw key alone (the web Models page writes it)",
            LlmErrorCodes.InvalidCredential);
    }
}
