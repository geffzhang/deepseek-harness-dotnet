namespace Dsh.Compaction;

using Dsh.Ai;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 把自动压缩挂到代理循环上（上游 <c>compaction-basic</c> 的插件装配部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是压缩链最后一段线。</b> §603 落了事务、§604 证明它有效、§605 落了循环与判定，
/// 但**没有一处把它们接到代理的步骤边界上**——于是那些函数只在判据里被调用过。
/// </para>
/// <para>
/// <b>⚠️ 两个挂点，语义完全不同：</b>
/// </para>
/// <list type="bullet">
/// <item><b><c>agent/pre-step</c></b>（压力）：每步之前问一次"该不该压"。
/// 这是**绝大多数压缩发生的地方**——在请求发出去之前腾地方。</item>
/// <item><b><c>agent/request-error</c></b>（溢出）：provider 已经拒了请求。
/// **这时阈值判断已经失效**（§587）——但**不等于"任何失败都压"**：只认
/// <c>CONTEXT_WINDOW_EXCEEDED</c>，且要过重试预算与"真的动了历史"两道门槛。</item>
/// </list>
/// <para>
/// <b>⚠️ 两个挂点都不能让压缩失败掀翻这一步。</b> 上游的 pre-step 监听器把异常收成
/// 一条 warn 日志然后继续（*"step compaction failed: …; continuing the turn"*）。
/// **一次压缩失败不该让用户的对话中断**——它只是"这次没腾出地方"，而下一次请求
/// 会再试（或者被 provider 拒，那时走溢出路径）。
/// </para>
/// </remarks>
public static class CompactionPlugin
{
    /// <summary>把自动压缩挂到代理事件上。</summary>
    /// <param name="context">挂载点（代理级上下文）。</param>
    /// <param name="resolveSpec">按会话解析预算（不同路由的窗口不同）。</param>
    /// <param name="resolveSummarizer">按会话解析摘要器（可能要按路由选模型）。</param>
    /// <param name="resolvePrune">可选：按会话解析裁剪器。</param>
    /// <param name="warn">收到可容忍失败时报告（上游是 <c>logger.warn</c>）。</param>
    /// <returns>两个监听器的句柄（释放即摘钩）。</returns>
    /// <exception cref="ArgumentNullException">当必需参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 预算与摘要器都是"按会话解析"的委托，不是固定值。</b> 一个会话的路由（provider／model）
    /// 可能在运行中改变（用户切模型），而窗口与阈值都跟着路由走。
    /// **把 spec 当成插件级常量会让切换模型后的压缩用错阈值**——而那种错表现为
    /// "有时候压得太早／太晚"，很难归因。
    /// </para>
    /// <para>
    /// <b>⚠️ 返回句柄而不是自己管生命周期。</b> 摘钩必须是显式动作：留下一个挂了钩的
    /// 静态表会让"卸载插件"变成"它还在偷偷跑"。
    /// </para>
    /// </remarks>
    public static IDisposable Attach(
        Context context,
        Func<Session, ResolvedCompactSpec> resolveSpec,
        Func<Session, Summarizer> resolveSummarizer,
        Func<Session, Action<Session>?>? resolvePrune = null,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resolveSpec);
        ArgumentNullException.ThrowIfNull(resolveSummarizer);

        warn ??= _ => { };

        // ⚠️ 溢出重试计数按**会话**记（上游 `overflowRetries: Map<Agent, number>`）。
        //    没有它，一次永远压不下来的会话会在每次请求失败时重试到天荒地老。
        var overflowRetries = new Dictionary<Session, int>(ReferenceEqualityComparer.Instance);

        var preStep = context.On(
            AgentEventNames.PreStep,
            (object?[] args) => OnPreStepAsync(args, resolveSpec, resolveSummarizer, resolvePrune, warn));

        var requestError = context.On(
            AgentEventNames.RequestError,
            (object?[] args) => OnRequestErrorAsync(
                args, resolveSpec, resolveSummarizer, resolvePrune, overflowRetries, warn));

        return new Attachment(preStep, requestError);
    }

    /// <summary>
    /// 前步钩子：按压力问一次该不该压。
    /// </summary>
    /// <param name="args">分发参数：载荷、<c>next</c>。</param>
    /// <param name="resolveSpec">预算解析。</param>
    /// <param name="resolveSummarizer">摘要器解析。</param>
    /// <param name="resolvePrune">裁剪器解析。</param>
    /// <param name="warn">失败报告。</param>
    /// <returns>这一步的决定（**原样透传内层的**）。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 压缩在 <c>next()</c> **之前**跑，且**不读内层的决定**（上游逐字如此）。</b>
    /// 我最初写成"先取决定、再压缩，被否决就不压"——那看起来更省（一次否决省掉一次模型调用），
    /// 但**与上游的行为不同**，而理由是充分的：
    /// </para>
    /// <list type="bullet">
    /// <item>pre-step 是一条瀑布，内层的决定要等**所有**监听器跑完才知道。
    /// 若压缩等决定，它就得排在瀑布**之后**——那时**这一层已经不在瀑布里了**，
    /// 它没法"参与决定"，只能做事后修补。</item>
    /// <item>更实际的一点：**"这一步会不会被否决"不该决定"要不要腾地方"**。
    /// 会话的压力是持续的，而这一步只是众多步骤之一——省下这一次压缩，下一次仍旧要压。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 但压缩仍然不改变决定。</b> 它跑完就 `return next()`——**不在瀑布里改别人的结论**。
    /// 那会让压缩意外地能阻止用户的对话继续。
    /// </para>
    /// <para>
    /// <b>⚠️ 唯一的门槛是 <c>signal</c> 已中止。</b> 上游：<c>if (!signal.aborted)</c>——
    /// 中止之后压出来的东西没人要，而且压缩本身会不断检查取消。
    /// </para>
    /// </remarks>
    private static async Task<object?> OnPreStepAsync(
        object?[] args,
        Func<Session, ResolvedCompactSpec> resolveSpec,
        Func<Session, Summarizer> resolveSummarizer,
        Func<Session, Action<Session>?>? resolvePrune,
        Action<string> warn)
    {
        var payload = (AgentPreStepPayload)args[0]!;
        var next = (Func<object?>)args[^1]!;

        // ⚠️ 唯一的门槛：信号已中止（上游 `if (!signal.aborted)`）。
        if (payload.Signal.IsCancellationRequested)
        {
            return await AgentEvents.SettleAsync<PreStepDecision>(next()).ConfigureAwait(false);
        }

        try
        {
            var session = payload.Agent.Session;
            var host = new CompactionHost(
                session,
                SurfacePricer.Price,
                resolveSummarizer(session),
                resolvePrune?.Invoke(session));

            await AutomaticCompaction.CompactIfNeededAsync(
                host,
                resolveSpec(session),
                CompactionTrigger.Pressure,
                turn: payload.Turn,
                cancellation: payload.Signal).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消不是故障：这一步被中断了，而压缩也没成——两者都不需要报。
        }
        catch (Exception error)
        {
            // ⚠️ 压缩失败不该掀翻这一步。记一条 warn，继续。
            warn($"step compaction failed: {error.Message}; continuing the turn");
        }

        // ⚠️ 压缩跑完才进瀑布的下一层——**不在瀑布里改别人的结论**。
        return await AgentEvents.SettleAsync<PreStepDecision>(next()).ConfigureAwait(false);
    }

    /// <summary>
    /// 请求失败钩子：溢出时**无条件**压一次再让上层重试。
    /// </summary>
    /// <param name="args">分发参数：载荷、<c>next</c>。</param>
    /// <param name="resolveSpec">预算解析。</param>
    /// <param name="resolveSummarizer">摘要器解析。</param>
    /// <param name="resolvePrune">裁剪器解析。</param>
    /// <param name="warn">失败报告。</param>
    /// <returns>上游的恢复动作。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 溢出路径**不问阈值**。</b> provider 已经拒了这次请求——那个阈值数就是错的（§587）。
    /// 拿它判"该不该压"会让恢复永不触发。
    /// </para>
    /// <para>
    /// <b>⚠️ 压成功之后要请求一次重试。</b> 不重试等于"腾了地方但没再试"，而调用方
    /// 只看到一次失败。上游返回 <c>{ kind: 'retry' }</c>。
    /// </para>
    /// <para>
    /// <b>⚠️ 压不动（没选出区间）时把决定交回给别的监听器。</b> 那时压缩帮不上忙，
    /// 而"帮不上忙还吞掉错误"会让真正的失败消失。
    /// </para>
    /// </remarks>
    private static async Task<object?> OnRequestErrorAsync(
        object?[] args,
        Func<Session, ResolvedCompactSpec> resolveSpec,
        Func<Session, Summarizer> resolveSummarizer,
        Func<Session, Action<Session>?>? resolvePrune,
        Dictionary<Session, int> overflowRetries,
        Action<string> warn)
    {
        var payload = (AgentRequestErrorPayload)args[0]!;
        var next = (Func<object?>)args[^1]!;

        // ⚠️ **第 1 层：只认"上下文窗口超限"。** 上游：`failure.code !== CONTEXT_WINDOW_EXCEEDED_CODE`
        //    就交回内层。**不筛这一条会把认证失败、限流、网络错都当成溢出**——
        //    而那时压缩毫无用处，还白花一次模型调用（甚至可能因为压完再请求又一次失败而
        //    把真正的错误盖掉）。
        if (payload.Failure.Code != LlmErrorCodes.ContextWindowExceeded)
        {
            return await AgentEvents.SettleAsync<RequestErrorAction>(next()).ConfigureAwait(false);
        }

        // ⚠️ **第 2 层：已中止就不压。**
        if (payload.Signal.IsCancellationRequested)
        {
            return await AgentEvents.SettleAsync<RequestErrorAction>(next()).ConfigureAwait(false);
        }

        var session = payload.Agent.Session;
        var spec = resolveSpec(session);

        // ⚠️ **第 3 层：重试预算。** 上游：`if (retries >= policy.maxOverflowRetries) return next()`。
        //    没有这一层，一次永远压不下来的会话会在每次失败时重试——**无限循环**。
        var retries = overflowRetries.TryGetValue(session, out var count) ? count : 0;
        if (retries >= spec.MaxOverflowRetries)
        {
            return await AgentEvents.SettleAsync<RequestErrorAction>(next()).ConfigureAwait(false);
        }

        // ⚠️ 记下替换代数，用来判"压完真的动了历史没有"。
        var generation = session.Surface.ReplaceGeneration;

        try
        {
            var host = new CompactionHost(
                session,
                SurfacePricer.Price,
                resolveSummarizer(session),
                resolvePrune?.Invoke(session));

            var compacted = await AutomaticCompaction.CompactIfNeededAsync(
                host, spec, CompactionTrigger.ContextOverflow,
                turn: null, cancellation: payload.Signal).ConfigureAwait(false);

            // ⚠️ **第 4 层：没真的改动历史就不重试。**
            //    上游：`if (signal.aborted || replaceGeneration <= generation) return next()`。
            //    "压了但表面没变"意味着下一次请求会以同样的内容再失败一次——
            //    重试只是把一个确定的失败变成两次。
            if (payload.Signal.IsCancellationRequested
                || session.Surface.ReplaceGeneration <= generation)
            {
                return await AgentEvents.SettleAsync<RequestErrorAction>(next()).ConfigureAwait(false);
            }

            _ = compacted;
            overflowRetries[session] = retries + 1;
            return RequestErrorAction.Retry;
        }
        catch (OperationCanceledException)
        {
            // 取消：交回内层（上游把"取消阻止重试"写进日志再 next）。
            return await AgentEvents.SettleAsync<RequestErrorAction>(next()).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // ⚠️ **第 5 层：压失败但已经有持久进展 ⇒ 仍然重试。**
            //    上游注释：*"A model-free prune can land before later summary work fails.
            //    That durable reduction is sufficient retry proof; do not discard it just
            //    because the optional second phase threw."*
            //    **免模型的裁剪可能已经落盘**，那一次缩减是真的——不该因为后面的摘要失败就丢掉它。
            if (!payload.Signal.IsCancellationRequested
                && session.Surface.ReplaceGeneration > generation)
            {
                warn($"context-overflow compaction failed after durable surface progress: "
                    + $"{error.Message}; retrying from the replacement surface");
                overflowRetries[session] = retries + 1;
                return RequestErrorAction.Retry;
            }

            warn($"context-overflow compaction failed: {error.Message}; "
                + (payload.Signal.IsCancellationRequested
                    ? "cancellation prevents retry"
                    : "preserving the original request error"));
            return await AgentEvents.SettleAsync<RequestErrorAction>(next()).ConfigureAwait(false);
        }
    }

    /// <summary>两个钩子的句柄；释放即摘钩。</summary>
    /// <remarks>
    /// <b>⚠️ 释放要幂等。</b> 卸载路径可能被调用两次（正常卸载 + 宿主退出），
    /// 第二次释放抛异常会让卸载变成一次故障。
    /// </remarks>
    private sealed class Attachment : IDisposable
    {
        private readonly IEffectHandle _preStep;
        private readonly IEffectHandle _requestError;
        private bool _disposed;

        public Attachment(IEffectHandle preStep, IEffectHandle requestError)
        {
            _preStep = preStep;
            _requestError = requestError;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _preStep.Dispose();
            _requestError.Dispose();
        }
    }
}
