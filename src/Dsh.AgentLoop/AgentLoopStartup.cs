namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>代理循环插件对外声明的事件名（上游 <c>declare module</c> 里那一条）。</summary>
/// <remarks>
/// <b>名字是契约，所以它是一个常量。</b> 订阅方（启动器、把活儿缓存住的消费者）按字面量
/// <c>'agent-loop/config-start-failed'</c> 订阅；C# 没有声明合并，于是"事件名 + 载荷类型"
/// 只能自己落成一个常量类 ＋ 一个记录——拼错一个字母既不报错也不会有人收到，
/// 所以 <c>UsesTheUpstreamEventName</c> 这条判据判的是那个字面量本身。
/// </remarks>
public static class AgentLoopEventNames
{
    /// <summary>一条声明式代理在发布出活代理之前就失败了（上游 <c>'agent-loop/config-start-failed'</c>）。</summary>
    /// <remarks>
    /// <b>它是瞬时的、非持久化的信号。</b> 缓存着活儿的消费者用它把那些活儿<b>拒掉</b>，
    /// 而不是一直等一个永远不会出现的代理；正常拆解期间被取消的启动尝试<b>不会</b>发它。
    /// </remarks>
    public const string ConfigStartFailed = "agent-loop/config-start-failed";
}

/// <summary>配置启动失败的载荷（上游那条事件的 <c>{ sessionId, error }</c>）。</summary>
/// <remarks>
/// <b><see cref="Error"/> 是 <see cref="object"/> 而不是 <see cref="Exception"/>。</b>
/// 上游类型是 <c>unknown</c>：持久化层、装配层、发布层三处抛出来的东西不必都是
/// <c>Error</c> 的子类。本仓照抄这个宽度（同一个决定见 <c>C265</c> 附近关于宽窄方向的记法），
/// 并在渲染时把 <see langword="null"/> 写成 <c>undefined</c>——上游 <c>String(undefined)</c>。
/// </remarks>
public sealed record ConfigStartFailedPayload
{
    /// <summary>启动失败的那个精确的共享身份（代理与会话同一个值）。</summary>
    public required SessionId SessionId { get; init; }

    /// <summary>持久化、装配或发布阶段的失败原因。</summary>
    public required object? Error { get; init; }
}

/// <summary>配置启动是在哪一路上失败的（上游 <c>'restore' | 'resume'</c>）。</summary>
public enum ConfiguredStartupAction
{
    /// <summary>按精确身份恢复已物化的会话（失败后可能回落到首次创建）。</summary>
    Restore,

    /// <summary>按配置里的 <c>resumeSessionId</c> 恢复持久化会话。</summary>
    Resume,
}

/// <summary>把一次被咽下的配置启动失败报给按身份绑定的消费者（上游 <c>reportConfiguredStartupFailure</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它只做三件事，顺序是契约。</b> ① 所有权还活着才报（正常拆解期间被取消的启动尝试
/// 一条日志都不留）；② 先写那条 <c>config-driven … failed</c> 警告；③ 再派发事件，
/// 并<b>逐条隔离</b>监听器失败——同步抛出的记 <c>threw</c>、返回任务的失败记
/// <c>rejected</c>，两条文案不同。
/// </para>
/// <para>
/// <b>为什么派发要自己写循环，而不是 <c>ctx.Emit</c>。</b> 上游写的是
/// <c>ctx.events.dispatch('emit', args)</c> 之后自己遍历：一个监听器坏掉不能拖累别人，
/// 也不能把异常抛回"启动失败"这条本来就在收尾的路径。本仓的 <see cref="Context.Emit"/>
/// 是框架语义（会按自己的规矩处理失败），所以这里用
/// <see cref="Context.ResolveListeners(string, object?[])"/> 取快照再逐条调用——
/// 顺带得到"派发期间新注册的监听器不参与这次派发"这条上游行为。
/// </para>
/// <para>
/// <b>警告里带配置标签</b>（<c>agent "main": …</c>），监听器失败的两条也带：
/// 一条坏监听器如果只报"某个监听器坏了"，人还得猜是哪条配置的启动在收尾。
/// </para>
/// </remarks>
public sealed class ConfiguredStartupFailureReporter
{
    private readonly Context _ctx;
    private readonly FactoryOwnership _ownership;

    /// <summary>为一个上下文与一份所有权账建一个上报器。</summary>
    /// <param name="ctx">工厂所在的上下文（日志与事件都从这里出去，<b>不</b>做作用域过滤）。</param>
    /// <param name="ownership">所有权账；<see cref="FactoryOwnership.IsActive"/> 决定报不报。</param>
    public ConfiguredStartupFailureReporter(Context ctx, FactoryOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(ownership);

        _ctx = ctx;
        _ownership = ownership;
    }

    /// <summary>报一次被咽下的启动失败。</summary>
    /// <param name="configId">配置里那一条的标签（日志里用它，不是会话身份）。</param>
    /// <param name="action">失败发生在恢复还是 resume 那一路上。</param>
    /// <param name="sessionId">失败的那个精确身份。</param>
    /// <param name="error">失败原因；可以是任意值（上游 <c>unknown</c>）。</param>
    /// <remarks>
    /// <b>所有权不活跃时直接返回，一条日志都不写。</b> 这不是省事：拆解期间被取消的启动
    /// 尝试本来就该安静——它失败的原因往往是"你把它停了"，报出去会让日志把正常停机
    /// 读成一串故障。
    /// </remarks>
    public void Report(
        string configId,
        ConfiguredStartupAction action,
        SessionId sessionId,
        object? error)
    {
        ArgumentNullException.ThrowIfNull(configId);

        if (!_ownership.IsActive())
        {
            return;
        }

        Warn($"agent \"{configId}\": config-driven {ActionName(action)} of \"{sessionId}\" failed: {Describe(error)}");

        var payload = new ConfigStartFailedPayload { SessionId = sessionId, Error = error };
        object?[] args = [payload];
        foreach (var callback in _ctx.ResolveListeners(AgentLoopEventNames.ConfigStartFailed, args))
        {
            try
            {
                if (callback(args) is Task pending)
                {
                    _ = pending.ContinueWith(
                        task => Warn($"agent \"{configId}\": config-start-failed listener rejected: {Describe(Unwrap(task.Exception))}"),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            catch (Exception listenerError)
            {
                Warn($"agent \"{configId}\": config-start-failed listener threw: {Describe(listenerError)}");
            }
        }
    }

    /// <summary>上游那两个小写字面量；写成 <c>ToString()</c> 会报 <c>Restore</c>。</summary>
    private static string ActionName(ConfiguredStartupAction action) => action switch
    {
        ConfiguredStartupAction.Restore => "restore",
        ConfiguredStartupAction.Resume => "resume",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>上游 <c>errorChain(error)</c>：渲染面专用，永不被解析。</summary>
    /// <remarks>
    /// <b>它与 <c>String(error)</c> 不是同一个函数。</b> 上游这里用的是 <c>errorChain</c>：
    /// 一条普通 <c>Error('boom')</c> 渲染成 <c>boom</c>（<b>不带</b> <c>Error: </c> 前缀），
    /// 而 <c>AgentEvents.Describe</c> 那条路走的是 <c>String(error)</c>，前缀是它的一部分。
    /// 第一版判据按 <c>String</c> 的样子写了 <c>Error: boom</c>，五条一起红——
    /// 这不是实现错了，是把两个渲染器当成一个。
    /// </remarks>
    private static string Describe(object? error) =>
        // 上游 String(undefined) 是 "undefined"；RenderChain(null) 会给 "null"。
        // 这句话是日志里唯一能区分"没带原因"与"原因是字符串 null"的地方，所以照抄前者。
        error is null ? "undefined" : HarnessErrors.RenderChain(error);

    /// <summary>任务的 <see cref="Task.Exception"/> 是包装层；上游拿到的是原始拒绝原因。</summary>
    private static Exception? Unwrap(AggregateException? exception) =>
        exception is null ? null : exception.InnerException ?? exception;

    private void Warn(string message) => _ctx.Logger.Log(LogLevel.Warning, message);
}
