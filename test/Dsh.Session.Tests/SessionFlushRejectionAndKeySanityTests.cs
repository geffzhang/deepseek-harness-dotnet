namespace Dsh.Session.Tests;

using Dsh.Cordis;
using Dsh.Scope;

/// <summary>
/// <c>scoped.spec.ts</c> 收口三条：异步拒绝的 flush 监听器、失败也要等慢监听器、
/// 两个作用域的键互不相同
/// （上游 <c>packages/core/session/tests/scoped.spec.ts</c> 的
/// <c>:122</c>／<c>:140</c>／<c>:192</c>，仍是 <c>describe('sessions.flush()')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 重新量，推翻 §270 的「留余账」判断。</b>
/// §270 把 flush 族余 6 里的这三条写成「格子重合／标量自检」留余账；
/// 本片逐条重新量行号归属与夹具重量后发现是三条<b>独立的新格子</b>：
/// ① <c>:122</c> 用 <c>Promise.reject</c> ⇒ 本仓走
/// <c>ToTask(callback(...))</c> 收成一条已失败的 <c>Task</c>；
/// §268 的 <c>:129</c> 是<b>同步抛错</b>、走 <c>catch → Task.FromException</c>，
/// 是<b>另一条代码路径</b>。
/// ② <c>:140</c> 是「一个监听器已经失败时，flush 仍要等慢的那个跑完才结算」；
/// §270 的 <c>:101</c> 判「等所有监听器」但<b>没有失败</b>，
/// §268 的 <c>:129</c> 判「不饿死后续」但<b>没有慢监听器</b>，
/// 三者不是同一格。
/// ③ <c>:192</c> 的 <c>keyOf</c> 不是可有可无的标量自检：
/// §269／§270 的整套夹具都建立在「两个独立铸出的作用域键按引用索引、
/// 互不串台」这个前提上，而本仓从没判过它。
/// 三条同 <c>describe</c>、夹具最轻，取完
/// <b><c>scoped.spec.ts</c> 两个 <c>describe</c>／12 条整份收口（余 0）</b>。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>SessionStoreTests.cs</c> 里五处 <c>Task.FromException</c> 都是
/// <c>session/event</c>／<c>session/created</c>／<c>session/disposed</c>
/// 的<b>容错</b>（失败被吞掉、只记一条警告），
/// <b>从不把失败回传给调用方</b>，也不跑 <c>FlushAsync</c>。
/// ② <c>SessionFlushTests.cs</c>（§268）三条判的是返回值／载荷／同步抛错不饿死，
/// 没有一条监听器返回 <c>Task</c>。
/// ③ <c>SessionFlushCarrierLifecycleTests.cs</c>（§270）的
/// <c>TaskCompletionSource</c> 闸门判的是「等所有监听器」的<b>成功路径</b>，
/// 没有失败、没有结算时机的断言。
/// ④ <c>Dsh.Scope.Tests/ScopeGraphTests.cs</c> 的
/// <c>Mint_TagsContextsAndDerivedContexts_WithTheNearestTagWinning</c>
/// 用预设的 <c>OuterKey</c>／<c>InnerKey</c> 判「标签沿父链继承、最近优先」，
/// <b>没有判过两个独立铸出的作用域键引用不同</b>；
/// <c>Carrier_IsOpaqueAndSeparatelyTracked</c> 判的是 carrier 的身份，
/// 不是 scope 的键。
/// <b>容错判过 ≠ 失败回传判过；成功路径判过 ≠ 失败时的结算时机判过。</b>
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b>
/// ① <c>Promise.reject(new Error('disk full'))</c> ⇒
/// <c>Task.FromException(new InvalidOperationException("disk full"))</c>；
/// 上游断言取 <c>error.message</c>，本仓取 <c>Exception.Message</c>，
/// <b>逐字一致、无 <c>Error:</c> 前缀</b>。
/// ② <c>Promise.withResolvers&lt;undefined&gt;()</c> ⇒
/// <b><c>TaskCompletionSource</c> 可控闸门</b>（§270 已确立的等价物）；
/// <c>void flushing.finally(() =&gt; settled = true)</c> ⇒
/// 直接观察 <c>flushing.IsCompleted</c>（可控闸门取代 JS 微任务，
/// 语义仍是「慢的那个没放行时 flush 不许结算」）。
/// ③ <c>expect(keyOf(a)).not.toBe(keyOf(b))</c> ⇒
/// <c>Assert.NotSame(ScopeGraph.Of(a.Ctx), ScopeGraph.Of(b.Ctx))</c>
/// （上游 <c>keyOf(scope) = scopeOf(scope.ctx)!</c>），
/// 并补 <c>Assert.NotSame(a.Key, b.Key)</c> 与
/// <c>Assert.Same(a.Key, ScopeGraph.Of(a.Ctx))</c> 两个等价格。
/// ④ <c>expect(settled).toBe(true)</c> ⇒ 闸门放行后
/// <c>await Assert.ThrowsAsync</c> 且慢监听器的完成计数为 1。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// T1 上游只判 <c>rejects.toThrow('disk full')</c> ⇒ 补「异步拒绝的监听器
/// 真被调用过且只一次」置位、载荷是<b>同一会话</b>、
/// 异常消息逐字一致；T2 补「慢监听器<b>同步就被调起</b>」
/// （并行：一个慢不推迟别人开始）与「放行后真的跑完」两个计数；
/// T3 补 tag 挂在各自 ctx 上、<c>Extend()</c> 后仍沿父链拿到同一个键、
/// 根 ctx 无作用域键作正对照。
/// </para>
/// </remarks>
public sealed class SessionFlushRejectionAndKeySanityTests
{
    private sealed record ScopeKey(string Name);

    private static async Task<(Context Ctx, SessionStore Store)> SetupAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();

        return (ctx, Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName)));
    }

    private static async Task<Scope> MintScopeAsync(Context ctx, object key, string host)
    {
        Scope? scope = null;
        var fiber = ctx.Plugin(new Plugin((inner, _) =>
        {
            scope = Scope.Mint(inner, key);
            return Effect.None.Instance;
        }, host));

        await fiber.AwaitAsync();
        return Assert.IsType<Scope>(scope);
    }

    /// <summary>上游那个返回 <c>gate.promise</c> 的慢监听器。</summary>
    private static async Task SlowListenerAsync(TaskCompletionSource gate, Action onFinish)
    {
        await gate.Task.ConfigureAwait(false);
        onFinish();
    }

    /// <summary>
    /// 上游 <c>:122</c>：一个返回 rejected Promise 的 flush 监听器，
    /// 失败原值照样回给调用方（调用方自己拥有失败策略）。
    /// </summary>
    [Fact]
    public async Task PropagatesARejectingFlushListener()
    {
        var (ctx, store) = await SetupAsync();
        var session = store.Create();
        var calls = 0;
        var received = new List<object?>();

        // 上游 `ctx.on('session/flush', () => Promise.reject(new Error('disk full')))`。
        _ = ctx.On(SessionStore.FlushEvent, args =>
        {
            Interlocked.Increment(ref calls);
            received.Add(args[0]);
            return Task.FromException(new InvalidOperationException("disk full"));
        });

        // 上游 `await expect(ctx.sessions.flush(session)).rejects.toThrow('disk full')`。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await store.FlushAsync(session));
        Assert.Equal("disk full", error.Message);

        // 补格：这个异步拒绝的监听器真的被调用过、只一次、载荷是同一会话。
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Same(session, Assert.Single(received));
        // 补格：失败是从活会话的 flush 上传出来的，会话本身没坏（之后仍能追加）。
        Assert.Same(session, store.Get(session.Id));
        session.Append(new TurnStartEvent(1));
        Assert.IsType<TurnStartEvent>(Assert.Single(session.SnapshotEvents()));
    }

    /// <summary>
    /// 上游 <c>:140</c>：慢监听器还没跑完时，即使另一个监听器已经失败，
    /// flush 也不许提前结算；放行之后才把第一个失败抛回调用方。
    /// </summary>
    [Fact]
    public async Task WaitsForSlowerFlushListenersBeforeReportingAnotherListenerFailure()
    {
        var (ctx, store) = await SetupAsync();
        var session = store.Create();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStarted = 0;
        var slowFinished = 0;
        var slowReceived = new List<object?>();

        _ = ctx.On(SessionStore.FlushEvent,
            _ => Task.FromException(new InvalidOperationException("disk full")));
        _ = ctx.On(SessionStore.FlushEvent, args =>
        {
            Interlocked.Increment(ref slowStarted);
            slowReceived.Add(args[0]);
            return SlowListenerAsync(gate, () => Interlocked.Increment(ref slowFinished));
        });

        // 上游 `const flushing = ctx.sessions.flush(session)`，
        // 随后 `await Promise.resolve()` 再判 `slowStarted`／`settled`。
        var flushing = store.FlushAsync(session);
        // 补格：并行分发 —— 慢的那个被同步调起，没有被前一个失败拖住；
        // 载荷也是同一会话（断言在外层，监听器内部的断言是死断言）。
        Assert.Equal(1, Volatile.Read(ref slowStarted));
        Assert.Same(session, Assert.Single(slowReceived));
        // 上游 `expect(settled).toBe(false)` 的等价物：闸门没放行，flush 不许结算。
        Assert.False(flushing.IsCompleted);
        Assert.Equal(0, Volatile.Read(ref slowFinished));

        // 上游 `gate.resolve(undefined)`。
        gate.SetResult();

        // 上游 `await expect(flushing).rejects.toThrow('disk full')`。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await flushing);
        Assert.Equal("disk full", error.Message);
        // 上游 `expect(settled).toBe(true)` 的补格：慢的那个真的跑完了。
        Assert.Equal(1, Volatile.Read(ref slowFinished));
        Assert.True(flushing.IsCompleted);
    }

    /// <summary>
    /// 上游 <c>:192</c>：两个独立铸出的作用域带着互不相同的键
    /// （<c>keyOf(scope) = scopeOf(scope.ctx)!</c>）。
    /// </summary>
    [Fact]
    public async Task DistinctScopesCarryDistinctKeys()
    {
        var root = new Context();
        var a = await MintScopeAsync(root, new ScopeKey("a"), "a-host");
        var b = await MintScopeAsync(root, new ScopeKey("b"), "b-host");

        // 上游 `expect(keyOf(a)).not.toBe(keyOf(b))`。
        Assert.NotSame(ScopeGraph.Of(a.Ctx), ScopeGraph.Of(b.Ctx));
        // 补格：键按引用索引，scope 自己持有的就是 ctx 上打的那一个。
        Assert.NotSame(a.Key, b.Key);
        Assert.Same(a.Key, ScopeGraph.Of(a.Ctx));
        Assert.Same(b.Key, ScopeGraph.Of(b.Ctx));
        // 补格：沿父链仍拿到同一个键（上游标签靠原型链继承）。
        Assert.Same(a.Key, ScopeGraph.Of(a.Ctx.Extend()));
        Assert.Same(b.Key, ScopeGraph.Of(b.Ctx.Extend()));
        // 补格：根 ctx 确实没有作用域键，作为「两个键都来自各自 scope」的正对照。
        Assert.Null(ScopeGraph.Of(root));
        Assert.NotNull(ScopeGraph.Of(a.Ctx));
        Assert.NotNull(ScopeGraph.Of(b.Ctx));
    }
}
