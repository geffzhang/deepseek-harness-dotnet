namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Cordis;
using Dsh.Session;

/// <summary>一条要被路由进活写句柄的会话事件（上游 <c>session/event</c> 的两个实参）。</summary>
/// <param name="SessionId">事件属于哪个会话。</param>
/// <param name="Event">事件本身。</param>
/// <remarks>
/// <b>只给测试与直接调用方用；监听器收到的是 <c>(Session, SessionEvent)</c>。</b>
/// 上游把会话对象本身交给监听器，所以路由层必须能从 <c>Session</c> 取 id——这条记录只是
/// 让"没有会话对象"的场合（例如一个只想验证路由的后端测试）也能把事件塞进去。
/// ⚠️ 曾经的实现**只**认这条记录，于是装配起来永远匹配不上：`SessionStore` 发的是
/// `{Session, evt}`，路由函数看到 `args[0] is JsonlLiveSessionEvent` 恒为假，
/// **事件静默地一条都没落盘**，而没有任何用例会红（那批用例自己发的就是这条记录）。
/// </remarks>
public sealed record JsonlLiveSessionEvent(SessionId SessionId, SessionEvent Event);

/// <summary>JSONL 后端的配置（上游 <c>Config</c>）。</summary>
/// <param name="Root">会话根目录。</param>
/// <param name="Compression">物理编码。</param>
public sealed record JsonlBackendConfig(string Root, JsonlCompression Compression = JsonlCompression.None);

/// <summary>把后端装到一个 cordis 上下文里（上游 <c>index.ts</c> 的 <c>install(ctx)</c> / <c>apply</c>）。</summary>
/// <remarks>
/// <para>
/// <b>拆除顺序是契约的一半：先摘监听，再关句柄。</b> 反过来会有一个窗口：句柄正在关，
/// 监听器还在把新事件塞进它的缓冲——那些事件要么丢掉，要么写进一个正在关闭的句柄。
/// 上游靠"生成器里 yield 的顺序 + cordis 逆序销毁"来保证；本仓把四件事放进
/// **同一个 <see cref="Effect.Disposers"/> 组**（组内逆序），于是"关句柄"写在第一个、
/// 也就最后执行。
/// </para>
/// <para>
/// <b>三个监听器各自负责一件事，且都不吞错：</b> <c>session/event</c> 只入队（后台失败走日志）、
/// <c>session/flush</c> 是调用方能看见的屏障（错误必须回给调用方）、
/// <c>session/disposed</c> 尽力关句柄（失败只记日志——那时调用方已经走了）。
/// </para>
/// <para>
/// <b>服务注册不在这里。</b> 上游 `apply` 还会 `ctx.plugin(...)` 把服务挂成
/// `ctx.sessionPersistence`；本仓那一半属于会话装配面（`C112` 的续），不在这个包里。
/// </para>
/// </remarks>
public sealed class JsonlBackend
{
    /// <summary>活会话事件的路由名（上游 <c>session/event</c>）。</summary>
    public const string SessionEventName = "session/event";

    /// <summary>会话级耐久屏障的名字（上游 <c>session/flush</c>）。</summary>
    public const string SessionFlushName = "session/flush";

    /// <summary>会话被销毁的名字（上游 <c>session/disposed</c>）。</summary>
    public const string SessionDisposedName = "session/disposed";

    private readonly string _name;
    private LoggerService? _logger;

    private JsonlBackend(JsonlSessionService service, string name)
    {
        Service = service;
        _name = name;
    }

    /// <summary>服务本体（句柄、读、写、列表、记账都在它上面）。</summary>
    public JsonlSessionService Service { get; }

    /// <summary>进程内记账。</summary>
    public JsonlBackendTracker Tracker => Service.Tracker;

    /// <summary>建一个后端（还没有接到任何上下文上）。</summary>
    /// <param name="config">配置。</param>
    /// <param name="name">后端标签（进日志与错误文案）。</param>
    /// <param name="format">当前格式适配器。</param>
    /// <returns>后端。</returns>
    /// <remarks>
    /// <b>格式适配器是必填的。</b> 它决定"当前这一代怎么写出来"，不存在一个安全的默认值——
    /// 默认成"什么都不写"会在第一次追加时炸，默认成"某个历史版本"会写出读不回来的日志。
    /// </remarks>
    public static JsonlBackend Create(
        JsonlBackendConfig config,
        IJsonlGenerationFormatAdapter format,
        string name = "jsonl")
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(format);
        var service = new JsonlSessionService(
            JsonlPhysicalFileSystem.Instance,
            config.Root,
            config.Compression,
            format,
            name);
        return new JsonlBackend(service, name);
    }

    /// <summary>接上活写路由与拆除扫描。</summary>
    /// <param name="ctx">资源所属的上下文。</param>
    /// <returns>可以单独销毁的 effect 句柄。</returns>
    public IEffectHandle Install(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        // 日志出口跟着这一次接线走：路由失败、拆除失败都要有地方说一声。
        _logger = ctx.Logger;
        var events = ctx.On(SessionEventName, RouteLiveEvent);
        var flush = ctx.On(SessionFlushName, FlushSession);
        var disposed = ctx.On(SessionDisposedName, CloseDisposedSession);

        // 组内逆序销毁：最后一个先跑，于是监听器先摘、句柄后关（见类文档）。
        return ctx.Effect(
            () => new Effect.Disposers(
            [
                () => CloseEverythingAsync(),
                () => Remove(disposed),
                () => Remove(flush),
                () => Remove(events),
            ]),
            $"{_name} live routing and open handles");
    }

    /// <summary>包一个**已经建好**的服务（装配面用它把后端挂到抽象服务上）。</summary>
    /// <param name="service">已有的服务。</param>
    /// <param name="name">后端标签。</param>
    /// <returns>后端。</returns>
    public static JsonlBackend Adopt(JsonlSessionService service, string name = "jsonl")
    {
        ArgumentNullException.ThrowIfNull(service);
        return new JsonlBackend(service, name);
    }

    /// <summary>建一个后端并把它装到上下文上（上游 <c>apply</c>）。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="config">配置。</param>
    /// <param name="name">后端标签。</param>
    /// <param name="format">当前格式适配器。</param>
    /// <returns>已装好的后端。</returns>
    public static JsonlBackend Apply(
        Context ctx,
        JsonlBackendConfig config,
        IJsonlGenerationFormatAdapter format,
        string name = "jsonl")
    {
        var backend = Create(config, format, name);
        _ = backend.Install(ctx);
        return backend;
    }

    /// <summary>路由一条活会话事件：有写句柄就入队，没有就什么都不做。</summary>
    /// <param name="args">事件实参（一条 <see cref="JsonlLiveSessionEvent"/>）。</param>
    /// <returns>总是 <see langword="null"/>：路由不是屏障。</returns>
    private object? RouteLiveEvent(object?[] args)
    {
        if (LiveEvent(args) is not { } live || live.Event is not { } evt)
        {
            return null;
        }

        var writer = Tracker.WriterFor(live.Id);
        // 后台失败只记日志：调用方已经走了，没有地方回错误；事件留在缓冲里等下一次 flush 重试。
        writer?.EnqueueLive(evt, error => Warn(
            $"session-persistence: background write for session \"{live.Id}\" failed "
            + $"(buffered events retained): {error.Message}"));
        return null;
    }

    private object? FlushSession(object?[] args)
    {
        if (LiveEvent(args) is not { } live)
        {
            return null;
        }

        var writer = Tracker.WriterFor(live.Id);
        // 这里是调用方能看见的屏障：错误必须回给它，所以返回 Task 而不是吞掉。
        return writer is null ? null : FlushAsync(writer);
    }

    private static async Task FlushAsync(JsonlSessionHandle writer)
    {
        await writer.DrainLiveAsync().ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
    }

    private object? CloseDisposedSession(object?[] args)
    {
        if (LiveEvent(args) is not { } live)
        {
            return null;
        }

        var writer = Tracker.WriterFor(live.Id);
        if (writer is null)
        {
            return null;
        }

        var id = live.Id;
        // 会话已经销毁：失败只有日志可去（上游同样是 warn 而不是上抛）。
        _ = CloseQuietlyAsync(writer, id);
        return null;
    }

    private async Task CloseQuietlyAsync(JsonlSessionHandle writer, SessionId id)
    {
        try
        {
            await writer.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Warn($"session-persistence: final drain for session \"{id}\" failed: {error.Message}");
        }
    }

    private async ValueTask CloseEverythingAsync()
    {
        // 拆除扫描：关掉所有还开着的句柄（close 自己会排空路由缓冲），失败聚合成一个。
        await Service.CloseAllAsync().ConfigureAwait(false);
    }

    private static ValueTask Remove(IEffectHandle handle)
    {
        handle.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>从监听器实参里取出"哪个会话 + 哪条事件"。</summary>
    /// <param name="args">监听器实参。</param>
    /// <returns>会话 id 与事件（第二条可能缺席，flush/disposed 只带会话）。</returns>
    /// <remarks>
    /// <b>两种形状都要认。</b> <c>session/event</c> 是 <c>{Session, evt}</c>（见
    /// <c>SessionStore.ResolveEventCallbacks</c>），<c>session/flush</c> 与 <c>session/disposed</c>
    /// 只带 <c>{Session}</c>；<see cref="JsonlLiveSessionEvent"/> 是给没有会话对象的调用方的替身。
    /// 只认其中一种的后果是**静默不落盘**：路由函数返回 null，没有任何异常。
    /// </remarks>
    private static (SessionId Id, SessionEvent? Event)? LiveEvent(object?[] args)
    {
        if (args.Length == 0)
        {
            return null;
        }

        return args[0] switch
        {
            JsonlLiveSessionEvent live => (live.SessionId, live.Event),
            Session session => (
                session.Id,
                args.Length > 1 && args[1] is SessionEvent @event ? @event : null),
            _ => null,
        };
    }

    private void Warn(string message) => _logger?.Log(LogLevel.Warning, message);
}
