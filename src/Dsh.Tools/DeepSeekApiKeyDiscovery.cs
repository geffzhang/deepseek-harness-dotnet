namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>
/// 官方 DeepSeek 路由的 API-key 认证与"凭据门控的模型发现"（上游
/// <c>llm/llm-deepseek-api-key</c> 的 <c>discoverModels</c> 面）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 「缺凭据」与「凭据有问题」必须分开处理。</b> 这是本类唯一的判决点：
/// </para>
/// <list type="bullet">
/// <item><b>缺凭据</b>（没配、或配了空串）⇒ 返回**空模型目录**，不抛。理由：没配 key 的用户
/// 只是想看看有哪些模型可选；把"你还没配 key"渲染成一次发现失败，会让设置页在首次打开时
/// 直接报错，而不是显示一个空列表等他填。</item>
/// <item><b>凭据有问题</b>（含换行等 HTTP 头发不出去的字符）⇒ **抛** <c>INVALID_CREDENTIAL</c>。
/// 理由：那是"配错了"，不是"还没配"。静默返回空列表会让用户以为这个 provider 没有模型，
/// 于是永远不会去修那个 key。</item>
/// </list>
/// <para>
/// <b>⚠️ key 本身绝不进消息。</b> 诊断只报"去哪改"（凭据引用名），
/// 而把秘密的任何一段回显进日志正是这条规则要避免的事——这条由
/// <see cref="ApiKeys.AssertUsableApiKey"/> 保证，本类只负责在正确的位置调用它。
/// </para>
/// </remarks>
public static class DeepSeekApiKeyDiscovery
{
    /// <summary>官方路由的 provider 名字（上游 <c>PROVIDER</c>）。</summary>
    public const string Provider = "deepseek-official";

    /// <summary>默认的凭据引用名（上游 <c>.default('DEEPSEEK_API_KEY')</c>）。</summary>
    public const string DefaultApiKeyReference = "DEEPSEEK_API_KEY";

    /// <summary>诊断里的包名前缀（上游 <c>assertUsableApiKey(..., 'llm-deepseek', ref)</c>）。</summary>
    private const string DiagnosticPackage = "llm-deepseek";

    /// <summary>
    /// 在一次模型发现里解析凭据，并把"缺"与"坏"分流。
    /// </summary>
    /// <param name="resolveRaw">读取凭据原文的回调；返回 <see langword="null"/> 表示**没配**。</param>
    /// <param name="reference">凭据引用名（用于诊断，绝不回显值本身）。</param>
    /// <returns>可用的 key；或 <see langword="null"/> 表示"缺凭据、应当返回空目录"。</returns>
    /// <exception cref="LlmError">凭据存在但不可用（<see cref="LlmErrorCodes.InvalidCredential"/>）。</exception>
    /// <remarks>
    /// <b>⚠️ 空串按"缺"处理，不是"坏"。</b> 上游判据里 <c>undefined</c> 与 <c>''</c> 归为同一档
    /// （<c>it.each([undefined, ''])</c>）——环境变量被导出成空值是常见的事，
    /// 那与"从没配过"在用户意图上是一回事。
    /// </remarks>
    public static string? ResolveForDiscovery(Func<string?> resolveRaw, string reference = DefaultApiKeyReference)
    {
        ArgumentNullException.ThrowIfNull(resolveRaw);
        ArgumentException.ThrowIfNullOrEmpty(reference);

        var raw = resolveRaw();
        if (raw is null || raw.Length == 0) return null;

        return ApiKeys.AssertUsableApiKey(raw, DiagnosticPackage, reference);
    }

    /// <summary>
    /// 模型发现：凭据缺失返回空目录，凭据非法照样抛，正常则把目录交回去。
    /// </summary>
    /// <typeparam name="TModel">目录条目的类型。</typeparam>
    /// <param name="resolveRaw">读取凭据原文的回调。</param>
    /// <param name="catalog">凭据可用时应当返回的模型目录。</param>
    /// <param name="reference">凭据引用名。</param>
    /// <returns>模型目录（可能是空列表）。</returns>
    /// <exception cref="LlmError">凭据存在但不可用。</exception>
    /// <remarks>
    /// <b>⚠️ 只吞 <see cref="LlmErrorCodes.InvalidCredential"/> 里的"缺"那一种，不吞"坏"。</b>
    /// 上游的写法是 <c>catch (error) { if (code === 'MISSING_CREDENTIAL') return []; throw error }</c>——
    /// 注意它捕获的是 <c>MISSING_CREDENTIAL</c>，而 <see cref="ApiKeys.AssertUsableApiKey"/>
    /// 抛的是 <c>INVALID_CREDENTIAL</c>。两者在不同分支：
    /// <b>"缺"由本类前置判定直接返回 <see langword="null"/>，"坏"从断言里抛出来</b>。
    /// 所以这里的 catch 只为兜住"读取凭据那条路自己抛的缺失"，其余一律透传。
    /// </remarks>
    public static IReadOnlyList<TModel> Discover<TModel>(
        Func<string?> resolveRaw,
        Func<IReadOnlyList<TModel>> catalog,
        string reference = DefaultApiKeyReference)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var key = ResolveForDiscovery(resolveRaw, reference);
        return key is null ? [] : catalog();
    }
}
