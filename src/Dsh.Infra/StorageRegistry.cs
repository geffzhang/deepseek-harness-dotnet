namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>
/// 存储中枢与其后端共享的错误词汇（上游 <c>storage/storage/src/error.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>storage/storage</c> 有 5 条判据，其中 **3 条是纯类直呼**
/// （<c>BackendRegistry</c> 两条 ＋ <c>storageBackendServiceKey</c> 一条），
/// 另 **2 条依赖 <c>Context</c>**（<c>mount</c>／<c>form</c>、dispose 后陈旧 disposer）
/// ⇒ 那两条随 <c>Storage</c> 服务本体留后，本片**不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>BackendRegistry</c>／<c>StorageError</c>／
/// <c>StorageBackend</c>／<c>StorageBackendServiceKey</c> 零引用。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>StorageError extends Error</c> 带一个 <c>readonly code</c>；本仓用
/// <see cref="StorageError"/> 继承 <see cref="Exception"/>，<c>Code</c> 是
/// <see cref="StorageErrorCode"/> 枚举而非字符串字面量联合——判据断言枚举值，
/// 与上游断言 <c>{ code: 'duplicate-backend' }</c> 是同一个观察点。
/// </item>
/// <item>
/// 上游 <c>StorageBackend</c> 是只有 <c>close</c> 的结构化接口（TS 里鸭子类型即可满足）；
/// C# 的接口是名义类型 ⇒ 本片用 <see cref="StorageBackend"/> 抽象类，
/// 判据用一个最小派生 <c>FakeBackend</c>（与上游 <c>fakeBackend()</c> 同义）。
/// </item>
/// <item>
/// 上游 <c>UNIT_NAME_RE</c> 是 <c>/^[a-z][a-z0-9_]*$/</c>；本仓用
/// <see cref="Regex"/> 常量。<c>^…$</c> 与 <c>\A…\z</c> 的差别在 <c>\n</c> 结尾处会显形，
/// 所以这里用 <see cref="RegexOptions.None"/> ＋ 显式的 <c>\z</c> 锚（见常量注释）。
/// </item>
/// </list>
/// </remarks>
public static class StorageContract
{
    /// <summary>
    /// 单元名校验模式（上游 <c>UNIT_NAME_RE</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 用 <c>\A</c>／<c>\z</c> 而不是 <c>^</c>／<c>$</c>。</b> 在 .NET 里
    /// <c>$</c> 会匹配「字符串末尾**或**末尾换行之前」，于是 <c>"abc\n"</c> 会被
    /// <c>^[a-z][a-z0-9_]*$</c> 判为通过；而 JS 的 <c>$</c>（无 <c>m</c> 标志）只匹配真正的末尾。
    /// 这是跨语言移植里最容易静默放过的一个差异。
    /// </remarks>
    public static readonly Regex UnitNamePattern =
        new(@"\A[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// 一个具名后端的**只用于生命周期**的服务键（上游 <c>storageBackendServiceKey</c>）。
    /// </summary>
    /// <param name="name">后端注册名。</param>
    /// <returns>对应的服务键。</returns>
    public static string StorageBackendServiceKey(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return $"storage.backend.{name}";
    }
}

/// <summary>每个 <see cref="StorageError"/> 携带的稳定判别码（上游 <c>StorageErrorCode</c>）。</summary>
public enum StorageErrorCode
{
    /// <summary>按名字找不到后端。</summary>
    BackendNotFound,

    /// <summary>该名字下没有挂载的表单。</summary>
    FormNotMounted,

    /// <summary>该名字已被注册。</summary>
    DuplicateBackend,

    /// <summary>该表单已被挂载。</summary>
    DuplicateMount,

    /// <summary>版本不匹配。</summary>
    VersionMismatch,

    /// <summary>介质格式畸形。</summary>
    MalformedMedium,

    /// <summary>已关闭。</summary>
    Closed,
}

/// <summary>
/// 中枢与后端实现抛出的错误。<see cref="Code"/> 是消费者可以 switch 的稳定契约，
/// <see cref="Exception.Message"/> 只是诊断文字（上游 <c>StorageError</c>）。
/// </summary>
public sealed class StorageError : Exception
{
    /// <summary>创建一条存储错误。</summary>
    /// <param name="code">失败类别的稳定判别码。</param>
    /// <param name="message">给人看的诊断细节。</param>
    /// <param name="innerException">内层原因（上游 <c>options.cause</c>）。</param>
    public StorageError(StorageErrorCode code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>稳定判别码。</summary>
    public StorageErrorCode Code { get; }
}

/// <summary>
/// 一个具名存储后端（上游 <c>StorageBackend</c>：只有 <c>close</c> 一个成员）。
/// </summary>
/// <remarks>
/// <b>⚠️ 抽象类而非接口。</b> 上游是结构化接口，TS 里任何带 <c>close</c> 的对象都满足；
/// C# 是名义类型，判据需要 <c>toBe(backend)</c> 那种身份比较，用一个最小派生类最直接。
/// </remarks>
public abstract class StorageBackend
{
    /// <summary>关闭这个后端。</summary>
    /// <returns>关闭完成的任务。</returns>
    /// <remarks>
    /// <b>注册与关闭是两件事</b>（上游注释）：dispose 只摘名，**不关后端**——
    /// 拥有它的插件在摘名之后自己关。这条在本片只由注释承载，因为上游也没有判据钉它。
    /// </remarks>
    public abstract Task CloseAsync();
}

/// <summary>
/// 名字 → 后端 的可变表（上游 <c>BackendRegistry</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 多个后端并排挂着；**谁服务哪个消费者由消费者的配置决定**（例如领域层的路由表），
/// 绝不是中枢的全局选择。所以这里既没有「当前后端」也没有「默认后端」。
/// </para>
/// <para>
/// <b>⚠️ dispose 只摘自己那一份。</b> <see cref="Register"/> 返回的 disposer 会先确认
/// 「这个名字下现在挂的还是我注册的那个」再删——否则 dispose ＋ 重新注册之后，
/// 那个**陈旧的 disposer 再触发一次会把继任者删掉**。上游注释明说这一点；
/// 钉它的是本片**没有**落的那条 Context 判据（<c>ignores a stale disposer</c>），
/// 但实现里必须带着这个守卫，否则那条判据将来落地时会红。
/// </para>
/// </remarks>
public sealed class BackendRegistry
{
    private readonly Dictionary<string, StorageBackend> _backends = new(StringComparer.Ordinal);

    /// <summary>注册一个具名后端；注册是一个 effect，返回的 disposer 摘掉这个名字。</summary>
    /// <param name="name">后端名，例如 <c>json</c> 或 <c>sqlite</c>。</param>
    /// <param name="backend">后端实例。</param>
    /// <returns>摘名的 disposer。</returns>
    /// <exception cref="StorageError">该名字已注册（<see cref="StorageErrorCode.DuplicateBackend"/>）。</exception>
    public Action Register(string name, StorageBackend backend)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(backend);

        if (_backends.ContainsKey(name))
        {
            throw new StorageError(
                StorageErrorCode.DuplicateBackend,
                $"storage backend '{name}' is already registered");
        }

        _backends[name] = backend;

        return () =>
        {
            // 只摘这次注册的贡献：dispose ＋ 重新注册之后，
            // 陈旧的 disposer 再触发一次不得删掉继任者。
            if (_backends.TryGetValue(name, out var current) && ReferenceEquals(current, backend))
            {
                _backends.Remove(name);
            }
        };
    }

    /// <summary>按名字解析一个后端。</summary>
    /// <param name="name">已注册的后端名。</param>
    /// <returns>后端实例。</returns>
    /// <exception cref="StorageError">找不到（<see cref="StorageErrorCode.BackendNotFound"/>）。</exception>
    public StorageBackend Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (!_backends.TryGetValue(name, out var backend))
        {
            var registered = _backends.Count == 0 ? "none" : string.Join(", ", _backends.Keys);
            throw new StorageError(
                StorageErrorCode.BackendNotFound,
                $"storage backend '{name}' is not registered (registered: {registered})");
        }

        return backend;
    }

    /// <summary>已注册的后端名，供诊断用。</summary>
    /// <returns>名字快照。</returns>
    public IReadOnlyList<string> Names() => [.. _backends.Keys];
}
