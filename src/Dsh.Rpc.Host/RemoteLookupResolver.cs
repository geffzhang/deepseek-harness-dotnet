namespace Dsh.Rpc.Host;

using Dsh.Rpc;

/// <summary>
/// 解析一次调用里那些**需要 Host 侧查找**的参数（上游准入流水第 9 步：<c>resolveParameter</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 当前没有消费者，这一点必须先说清。</b> 本仓三个真实的 descriptor
/// （<c>LlmRuntime.RemoteMethods</c>：<c>listProviders</c> / <c>listConfigurableProviders</c> /
/// <c>discoverModels</c>）**没有一个带 lookup 参数**。上游的 lookup 由
/// <c>ctx.typert.lookups</c> 注册 provider 提供，本仓**没有任何注册者**。
/// </para>
/// <para>
/// <b>⚠️ 那为什么还要落它。</b> 因为这里要落的是**翻译规则**，不是一个数据容器：
/// 给定一份注册表（以接口注入）与一个 wire 身份，输出一个 Host 对象——
/// 它有确定的输入输出、四种可分辨的失败、以及与"参数缺席"的交互。
/// 造一个**空的注册表类**才是空壳（§571 说的那种）；落一条**有确定语义的翻译链**不是。
/// 判断依据与 §553 落 `anonymous-user-id` 时相同：**它自带纯逻辑内核。**
/// </para>
/// <para>
/// <b>⚠️ 与上游的一处结构性差异。</b> 上游的 lookup 参数还带 <c>codec</c>
/// （<c>strict</c> 时比对 <c>wireTypeSymbol</c>）。本仓没有 <c>strict</c> codec（<c>N029</c>），
/// 所以那一层比对在这里不存在——只有 <c>wire</c> 一致性检查。已在 <c>N030</c> 的延伸里登记。
/// </para>
/// </remarks>
public static class RemoteLookupResolver
{
    /// <summary>
    /// 按 descriptor 的参数顺序解析出一个调用的完整实参列表。
    /// </summary>
    /// <param name="descriptor">调用契约。</param>
    /// <param name="validated">已过准入的 JSON 参数（来自 <c>RemoteArgumentGuard.ValidateArguments</c>）。</param>
    /// <param name="lookups">lookup 注册表。</param>
    /// <param name="endpoint">端点名，用于诊断。</param>
    /// <param name="signal">取消。</param>
    /// <returns>按 descriptor 顺序排列的实参；缺席的 JSON 参数不出现在结果里。</returns>
    /// <exception cref="RemoteLookupException">某个 lookup 参数无法解析。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 顺序按 descriptor，不按传入顺序。</b> 实参最终要塞进方法的参数列表，
    /// 顺序错位就等于类型串台（与 §567 的 <c>ValidateArguments</c> 同一纪律）。
    /// </para>
    /// <para>
    /// <b>⚠️ JSON 参数原样透传，不在这里重复校验。</b> 它们已经过了
    /// <c>AssertExactArguments</c> 与 <c>ValidateArguments</c>；再查一遍会让"校验失败"
    /// 有两个可能的出处，诊断反而变差。
    /// </para>
    /// </remarks>
    public static async Task<IReadOnlyList<object?>> ResolveAsync(
        RemoteMethodDescriptor descriptor,
        IReadOnlyDictionary<string, object?> validated,
        ILookupRegistry lookups,
        string endpoint,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(validated);
        ArgumentNullException.ThrowIfNull(lookups);
        ArgumentNullException.ThrowIfNull(endpoint);

        var resolved = new List<object?>(descriptor.Parameters.Count);
        foreach (var parameter in descriptor.Parameters)
        {
            if (!validated.TryGetValue(parameter.WireName, out var value))
            {
                // 缺席：JSON 参数可以是 undefined（`AcceptsUndefined` 或弱描述符），
                // lookup 参数在准入时已被 `AssertExactArguments` 挡掉，走不到这里。
                continue;
            }

            if (parameter.Source == RemoteParameterSource.Json)
            {
                resolved.Add(value);
                continue;
            }

            resolved.Add(await ResolveOneAsync(parameter, value, lookups, endpoint, signal).ConfigureAwait(false));
        }

        return resolved;
    }

    /// <summary>解析一个 lookup 参数。</summary>
    /// <param name="parameter">参数契约。</param>
    /// <param name="wireIdentity">线上身份值（不做类型解析——它就是那个字符串）。</param>
    /// <param name="lookups">注册表。</param>
    /// <param name="endpoint">端点名。</param>
    /// <param name="signal">取消。</param>
    /// <returns>Host 侧对象。</returns>
    /// <exception cref="RemoteLookupException">无法解析。</exception>
    /// <remarks>
    /// <b>⚠️ 四种失败分别报，不合并成一个"解析失败"：</b>
    /// ① 参数没声明 provider 键；② 键没有对应的 provider；③ provider 声明的 wire 与参数不符；
    /// ④ provider 抛了，或解析结果为 undefined。
    /// **四者的修法完全不同**——改 descriptor／补注册／改 wire 名／查 provider 自己的逻辑。
    /// 合并之后，运维只能看到一个"某参数解析失败"，然后从头猜是哪种。
    /// </remarks>
    public static async Task<object?> ResolveOneAsync(
        RemoteParameterDescriptor parameter,
        object? wireIdentity,
        ILookupRegistry lookups,
        string endpoint,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(lookups);
        ArgumentNullException.ThrowIfNull(endpoint);

        // ① 没有 provider 键。
        var key = parameter.LookupKey;
        if (string.IsNullOrEmpty(key))
        {
            throw new RemoteLookupException(
                endpoint, parameter.WireName, RemoteLookupFailure.MissingKey,
                $"lookup parameter \"{parameter.Name}\" has no provider key");
        }

        // ② 键没有对应的 provider。
        var provider = lookups.Get(key);
        if (provider is null)
        {
            throw new RemoteLookupException(
                endpoint, parameter.WireName, RemoteLookupFailure.MissingProvider,
                $"lookup provider \"{key}\" is unavailable");
        }

        // ③ provider 声明的 wire 与参数不符。
        if (!string.Equals(provider.Wire, parameter.WireName, StringComparison.Ordinal))
        {
            throw new RemoteLookupException(
                endpoint, parameter.WireName, RemoteLookupFailure.WireMismatch,
                $"lookup provider \"{key}\" declares wire \"{provider.Wire}\" "
                + $"but the parameter expects \"{parameter.WireName}\"");
        }

        // ④ provider 抛了。
        object? resolved;
        try
        {
            resolved = await provider.ResolveAsync(wireIdentity, signal).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            // 取消不是"查找失败"——照原样抛，让载具的取消路径接住。
            throw;
        }
        catch (Exception error)
        {
            throw new RemoteLookupException(
                endpoint, parameter.WireName, RemoteLookupFailure.Failed,
                $"lookup provider \"{key}\" failed: {error.GetType().Name}", error);
        }

        // ④' 解析结果为 undefined——不是一个可用的 Host 对象。
        if (resolved is null)
        {
            throw new RemoteLookupException(
                endpoint, parameter.WireName, RemoteLookupFailure.NotFound,
                $"lookup provider \"{key}\" did not resolve the requested identity");
        }

        return resolved;
    }

    /// <summary>
    /// 准入流水里"参数逐个解析"那一格：按 descriptor 顺序把 lookup 参数换成 Host 对象。
    /// </summary>
    /// <param name="descriptor">这次调用的方法描述符。</param>
    /// <param name="arguments">已经过键集与值校验的线上参数。</param>
    /// <param name="lookups">生产 lookup 注册表。</param>
    /// <param name="endpoint">端点名，用于分档诊断。</param>
    /// <param name="signal">取消。</param>
    /// <returns>同键序的参数视图；lookup 参数换到 <see cref="RemoteParameterDescriptor.Name"/> 下。</returns>
    /// <remarks>
    /// <b>只换 lookup 参数，不碰其余键。</b> JSON 参数已经过了 <c>RemoteArgumentGuard</c>
    /// 的无损校验，这里再复制一遍会得出第二份真相；而 lookup 参数在校验时**故意跳过**，
    /// 所以必须由这一格补上。wire 名与 Host 名不同时删掉旧键——调用方只应看到 Host 对象。
    /// </remarks>
    public static async Task<Dictionary<string, object?>> ResolveArgumentsAsync(
        RemoteMethodDescriptor descriptor,
        IReadOnlyDictionary<string, object?> arguments,
        ILookupRegistry lookups,
        string endpoint,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(lookups);
        ArgumentNullException.ThrowIfNull(endpoint);

        var resolved = new Dictionary<string, object?>(arguments, StringComparer.Ordinal);
        foreach (var parameter in descriptor.Parameters)
        {
            if (parameter.Source != RemoteParameterSource.Lookup)
            {
                continue;
            }

            arguments.TryGetValue(parameter.WireName, out var identity);
            var host = await ResolveOneAsync(parameter, identity, lookups, endpoint, signal).ConfigureAwait(false);
            if (!string.Equals(parameter.Name, parameter.WireName, StringComparison.Ordinal))
            {
                resolved.Remove(parameter.WireName);
            }

            resolved[parameter.Name] = host;
        }

        return resolved;
    }
}

/// <summary>lookup provider 的注册表（上游 <c>ctx.typert.lookups</c>）。</summary>
/// <remarks>
/// <b>⚠️ 这是一个接口，不是一个实现。</b> 本仓还没有任何注册者，所以不提供默认实现——
/// 提供一个空实现会诱使人以为"lookup 能用"，而它查什么都查不到。
/// </remarks>
public interface ILookupRegistry
{
    /// <summary>按键取一个 provider。</summary>
    /// <param name="key">provider 键。</param>
    /// <returns>provider；没有时为 <see langword="null"/>。</returns>
    ILookupProvider? Get(string key);
}

/// <summary>一个 lookup provider（上游 <c>TypertLookupProvider</c>）。</summary>
public interface ILookupProvider
{
    /// <summary>这个 provider 替换掉的线上字段名。</summary>
    string Wire { get; }

    /// <summary>按线上身份解析出一个 Host 对象。</summary>
    /// <param name="wireIdentity">线上身份（对端写过来的那个字符串）。</param>
    /// <param name="signal">取消。</param>
    /// <returns>Host 对象；找不到时 <see langword="null"/>。</returns>
    Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default);
}

/// <summary>lookup 解析的一种失败形态。</summary>
/// <remarks>
/// <b>⚠️ 分档是为了让修法唯一。</b> 见 <see cref="RemoteLookupResolver.ResolveOneAsync"/> 的说明。
/// </remarks>
public enum RemoteLookupFailure
{
    /// <summary>参数没有声明 provider 键（改 descriptor）。</summary>
    MissingKey,

    /// <summary>键没有对应的 provider（补注册）。</summary>
    MissingProvider,

    /// <summary>provider 的 wire 与参数不符（改 wire 名）。</summary>
    WireMismatch,

    /// <summary>provider 抛了（查 provider 自己的逻辑）。</summary>
    Failed,

    /// <summary>provider 没找到那个身份（查数据本身）。</summary>
    NotFound,
}

/// <summary>lookup 参数无法解析（上游 <c>gateway/lookup-unavailable</c>／<c>lookup-failed</c>）。</summary>
public sealed class RemoteLookupException : Exception
{
    /// <summary>建一个 lookup 失败。</summary>
    /// <param name="endpoint">端点名。</param>
    /// <param name="field">出问题的线上字段。</param>
    /// <param name="failure">失败形态。</param>
    /// <param name="problem">具体问题。</param>
    /// <param name="inner">底层异常。</param>
    public RemoteLookupException(
        string endpoint, string field, RemoteLookupFailure failure, string problem, Exception? inner = null)
        : base($"Remote endpoint \"{endpoint}\" cannot resolve lookup field \"{field}\": {problem}", inner)
    {
        Endpoint = endpoint;
        Field = field;
        Failure = failure;
        Problem = problem;
    }

    /// <summary>端点名。</summary>
    public string Endpoint { get; }

    /// <summary>出问题的线上字段。</summary>
    public string Field { get; }

    /// <summary>失败形态。</summary>
    public RemoteLookupFailure Failure { get; }

    /// <summary>具体问题。</summary>
    public string Problem { get; }
}
