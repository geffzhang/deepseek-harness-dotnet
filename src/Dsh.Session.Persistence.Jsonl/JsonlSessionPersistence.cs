namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>JSONL 后端作为 <c>sessionPersistence</c> 服务的实现（上游 <c>JsonlSessionPersistence</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一层只做三件事：注册、转发、装机。</b> 判据全在 <see cref="JsonlSessionService"/> 上
/// （那里有 367 条用例），这一层的作用是让"后端"变成"上层能注入的服务"：
/// 基类构造函数会把自己挂成 <c>ctx.sessionPersistence</c>，之后任何消费者
/// （`SessionStore` 的存储半边）拿到的就是它。
/// </para>
/// <para>
/// <b>为什么单独一个类，而不是让 <see cref="JsonlSessionService"/> 直接继承。</b>
/// 服务本体刻意不认识 cordis（它只有八个存储原语 + 服务面），而
/// <see cref="SessionPersistence"/> 的构造函数**必须**有一个 <see cref="Context"/>。
/// 分开之后：服务本体可以离线测（367 条用例没有一个 new 过 Context），装配语义集中在二十行里。
/// </para>
/// </remarks>
public sealed class JsonlSessionPersistence : SessionPersistence
{
    private readonly JsonlSessionService _service;

    /// <summary>建一个后端服务并把活写路由装上。</summary>
    /// <param name="ctx">挂载上下文（基类会把自己注册成 <c>sessionPersistence</c>）。</param>
    /// <param name="config">配置。</param>
    /// <param name="format">当前格式适配器。</param>
    /// <param name="name">后端标签。</param>
    public JsonlSessionPersistence(
        Context ctx,
        JsonlBackendConfig config,
        IJsonlGenerationFormatAdapter format,
        string name = "session-persistence-jsonl")
        : base(ctx)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(format);
        _service = new JsonlSessionService(
            JsonlPhysicalFileSystem.Instance,
            config.Root,
            config.Compression,
            format,
            name);
        Backend = JsonlBackend.Adopt(_service, name);
        Install = Backend.Install(ctx);
    }

    /// <summary>后端本体（`install` 的拆除句柄与 tracker 都在它上面）。</summary>
    public JsonlBackend Backend { get; }

    /// <summary>装机句柄：销毁它等于"先摘监听、再关句柄"。</summary>
    public IEffectHandle Install { get; }

    /// <inheritdoc />
    public override Task<ISessionHandle> CreateAsync(
        SessionHeader header,
        SessionLogOffset? inheritedEventCount = null,
        CancellationToken cancellationToken = default) =>
        AdaptAsync(_service.CreateAsync(header, inheritedEventCount, cancellationToken));

    /// <inheritdoc />
    public override Task<ISessionHandle> OpenAsync(
        SessionId id,
        SessionAccess access,
        CancellationToken cancellationToken = default) =>
        AdaptAsync(_service.OpenAsync(id, access, cancellationToken));

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _service.FlushAllAsync();
    }

    /// <inheritdoc />
    public override Task<SessionPersistenceSnapshot?> StatAsync(
        SessionId id,
        CancellationToken cancellationToken = default) =>
        _service.StatAsync(id, cancellationToken);

    /// <inheritdoc />
    public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
        CancellationToken cancellationToken = default) =>
        _service.ListAsync(cancellationToken);

    /// <summary>句柄的具体类型不外泄：这一层只承诺 <see cref="ISessionHandle"/>。</summary>
    private static async Task<ISessionHandle> AdaptAsync(Task<JsonlSessionHandle> pending) =>
        await pending.ConfigureAwait(false);
}
