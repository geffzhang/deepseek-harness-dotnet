namespace Dsh.Session.Tests;

using Dsh.Cordis;
using Dsh.Scope;

/// <summary>
/// <c>sessions.flush()</c> 的载体与生命周期三条
/// （上游 <c>packages/core/session/tests/scoped.spec.ts</c> 的
/// <c>:101</c>／<c>:163</c>／<c>:175</c>，与 §268 同一个 <c>describe</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 重新盘 68 个上游 spec／1,317 条后仍取本族。</b>
/// §269 收口后 <c>scoped.spec.ts</c> 的 <c>sessions.flush()</c> 还余 <b>6</b> 条
/// （<c>:101</c>／<c>:122</c>／<c>:140</c>／<c>:163</c>／<c>:175</c>／<c>:192</c>）。
/// 逐条量夹具重量：<c>:140</c> 要 <c>Promise.withResolvers</c> 的慢监听器与 JS
/// 微任务栅栏、<c>:192</c> 只是 <c>keyOf</c> 的标量自检、
/// <c>:122</c> 与 §268 的 <c>:129</c> 同属「失败回传调用方」且字面量相同
/// （<c>rejects.toThrow('disk full')</c>）、格子距离太近 ⇒ 三条都留余账。
/// 取 <b><c>:101</c>（carrier 进入 flush ＋ await 所有监听器）／<c>:163</c>
/// （从未进入的会话不许凭空造 carrier）／<c>:175</c>（detach 清掉 carrier、
/// stale flush 被拒）</b>：三条同 <c>describe</c>，且各自是 §268／§269 没判过的格子。
/// <c>:101</c> 的 bare flush 与 <c>:175</c> 的 owned flush 正好是
/// <b>同一个 carrier 规则的正反两面，两条判据合起来钉</b>。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>SessionFlushTests.cs</c>（§268）只判 <c>FlushAsync</c> 的
/// <b>返回值（false／true）／载荷同一引用／同步抛错不饿死后续监听器</b>，
/// 三条全用根 store、零作用域、零载体，<b>既不铸 scope、也不 detach，
/// 更没判过「会话不活」</b>。
/// ② <c>SessionDispatchCarrierTests.cs</c>（§269）判的是
/// <c>session/created</c>／<c>session/event</c>／<c>session/disposed</c>
/// 三条分发带没带 carrier，<b>一次 <c>session/flush</c> 都没发</b>。
/// ③ <c>SessionStoreTests.cs</c> 的 <c>Detach_*</c> 判的是销毁边的容错与顺序，
/// 不判 detach 之后的 <c>FlushAsync</c>；<c>PrepareEnterAnnounce_*</c> 判的是
/// 「prepare 不进存储」，同样不判 flush 的拒绝形状。
/// ④ <c>Dsh.Session.CheckpointPolicy.Tests</c> 把 <c>FlushEvent</c> 当策略输入，
/// 不跑 <c>SessionStore.FlushAsync</c> 本身。
/// <b>接缝判过 ≠ 生命周期判过；事件判过 ≠ flush 判过。</b>
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b>
/// ① 上游 <c>:101</c> 的 <c>scope.ctx.sessions.create()</c> 与
/// <c>ctx.sessions.create()</c> 是同一服务在两个 ctx 上解析出的两个载体；
/// 本仓 <c>SessionStore</c> 是单例服务、carrier 键来自<b>构造 store 的 ctx</b>
/// ⇒ 等价夹具是<b>两个 store 实例</b>：一个挂在 <c>owner.Ctx</c>（有键）、
/// 一个挂在 root 的独立 isolate 标签上（无键，<c>ScopeGraph.Of</c> 为 null）。
/// ⚠️ 第二个必须走 <c>root.Isolate("sessions", …)</c>：
/// <c>ReflectService.Register</c> 按 <c>caller.IsolateMap[name]</c> 去重，
/// 同一个根标签上挂两份 <c>sessions</c> 会抛「已有实现」。
/// 两个 store 仍共享同一棵监听器树（<c>EmitCtx</c> 都传 root）。
/// 这是本仓服务注册的形状，不是行为差异，等价物、不新增差异号。
/// ② 上游 global 监听器用 <c>await Promise.resolve()</c> 打乱并行完成顺序；
/// 本仓换成<b>可控闸门</b>（<c>TaskCompletionSource</c>）：既保留「顺序不定、
/// 只判集合」，又能补格钉住「flush 真的等到了所有监听器」。
/// ③ <c>expect(flushed.slice(0,2).sort())</c> ⇒
/// <c>OrderBy(StringComparer.Ordinal)</c> 后逐位比；
/// <c>expect(flushed.slice(2))</c> ⇒ <c>Skip(2)</c> 后逐位比。
/// ④ <c>rejects.toThrow(/not live/)</c> ⇒
/// <c>Assert.ThrowsAsync&lt;InvalidOperationException&gt;</c> ＋
/// <c>Assert.Contains("not live", error.Message)</c>；
/// <c>expect(flushed).toEqual([])</c> ⇒ <c>Assert.Empty</c>，
/// <c>toHaveLength(2)</c> ⇒ <c>Assert.Equal(2, flushed.Count)</c>。
/// ⑤ <c>prepare()/enter()/detach()</c> ⇒
/// <c>store.Prepare(root, id)</c>／<c>store.Enter(session, root)</c>／<c>detach()</c>；
/// 上游 <c>:175</c> <b>不公告</b>（没有 <c>announce()</c>），本仓同样不公告。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// 三条都带否定面（「owner 没收到」「一个监听器都没跑」「stale flush 被拒」）
/// ⇒ 每条补一个<b>不带 carrier 过滤的探针事件</b>证明那个作用域的监听器
/// 真在 root 能解析到的树里，并用置位计数证明「一次都没被调用」。
/// T1 补「闸门未放行时 <c>FlushAsync</c> 不许返回」（await 所有监听器的牙齿）
/// 与两次 flush 的返回值；T2 补 <c>store.Get(id) is null</c>（prepare 真没进存储）；
/// T3 补 detach 前 flush 返回 <c>true</c>、detach 后 <c>store.Get(id) is null</c>。
/// </para>
/// </remarks>
public sealed class SessionFlushCarrierLifecycleTests
{
    private const string ProbeEvent = "session-flush-carrier/probe";

    private sealed record ScopeKey(string Name);

    private static SessionId Sid(string value) => new(value);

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

    private static async Task<(Context Root, Scope Owner)> ScaffoldAsync()
    {
        var root = new Context();
        var owner = await MintScopeAsync(root, new ScopeKey("owner"), "owner-host");

        return (root, owner);
    }

    /// <summary>不带 carrier 过滤地发一次探针：证明这个作用域的监听器真在树里。</summary>
    private static void ProveReachable(Context root, Context scoped)
    {
        var calls = 0;
        _ = scoped.On(ProbeEvent, _ =>
        {
            Interlocked.Increment(ref calls);
            return null;
        });

        root.Emit(ProbeEvent);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    private static string SessionName(object?[] args) => ((Session)args[0]!).Id.Value;

    /// <summary>上游那个 <c>await Promise.resolve()</c> 的异步监听器：换成可控闸门。</summary>
    private static async Task GatedGlobalAsync(
        object?[] args,
        TaskCompletionSource gate,
        List<string> flushed,
        Action onCall)
    {
        await gate.Task.ConfigureAwait(false);
        onCall();
        flushed.Add("global:" + SessionName(args));
    }

    /// <summary>
    /// 上游 <c>:101</c>：flush 带着进存储时捕获的载体分发，并且等所有监听器跑完；
    /// 有键 carrier 让全局与 owner 都收到，无键 carrier 只让全局收到。
    /// </summary>
    [Fact]
    public async Task FlushDispatchesWithTheOwningCarrierAndAwaitsAllListeners()
    {
        var (root, owner) = await ScaffoldAsync();
        var scopedStore = new SessionStore(owner.Ctx);
        var bareStore = new SessionStore(root.Isolate("sessions", new object()));
        var flushed = new List<string>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var globalCalls = 0;

        _ = root.On(SessionStore.FlushEvent, args =>
            GatedGlobalAsync(args, gate, flushed, () => Interlocked.Increment(ref globalCalls)));
        _ = owner.Ctx.On(SessionStore.FlushEvent, args =>
        {
            flushed.Add("owner:" + SessionName(args));
            return null;
        });

        // 补格：owner 的 scoped 监听器真在树里，不是「没挂上所以没收到」。
        ProveReachable(root, owner.Ctx);

        var owned = scopedStore.Create(owner.Ctx);
        var bare = bareStore.Create(root);

        // 上游 `await ctx.sessions.flush(owned)`；本仓分别用各自 store 的
        // FlushAsync（carrier 挂在 store 上，见 §269 的形状差）。
        var flushingOwned = scopedStore.FlushAsync(owned);
        // 补格：异步的全局监听器还没放行时 flush 不许返回（await 所有监听器）。
        Assert.False(flushingOwned.IsCompleted);
        gate.SetResult();
        Assert.True(await flushingOwned);
        Assert.True(await bareStore.FlushAsync(bare));

        // 上游 `expect(flushed.slice(0, 2).sort()).toEqual([...])`：
        // 并行完成顺序不定 ⇒ 只判集合成员。
        Assert.Equal(
            new List<string> { "global:" + owned.Id.Value, "owner:" + owned.Id.Value },
            flushed.Take(2).OrderBy(entry => entry, StringComparer.Ordinal).ToList());
        // 上游 `expect(flushed.slice(2)).toEqual([global:bare.id])`：
        // 无主体 carrier 让打了标的 owner 监听器收不到。
        Assert.Equal(
            new List<string> { "global:" + bare.Id.Value },
            flushed.Skip(2).ToList());
        // 补格：全局监听器真的跑了两次（两次 flush 各一次）。
        Assert.Equal(2, Volatile.Read(ref globalCalls));
        Assert.Same(owned, scopedStore.Get(owned.Id));
        Assert.Same(bare, bareStore.Get(bare.Id));
    }

    /// <summary>
    /// 上游 <c>:163</c>：一个从未 <c>enter</c> 过的 prepared 会话不许凭空造载体，
    /// flush 直接拒绝、一个监听器都不许跑。
    /// </summary>
    [Fact]
    public async Task FlushRejectsANeverEnteredSessionWithoutInventingACarrier()
    {
        var (root, owner) = await ScaffoldAsync();
        var store = new SessionStore(owner.Ctx);
        var flushed = new List<string>();
        var calls = 0;

        _ = root.On(SessionStore.FlushEvent, args =>
        {
            Interlocked.Increment(ref calls);
            flushed.Add("global:" + SessionName(args));
            return null;
        });
        _ = owner.Ctx.On(SessionStore.FlushEvent, args =>
        {
            Interlocked.Increment(ref calls);
            flushed.Add("owner:" + SessionName(args));
            return null;
        });

        // 补格：两个监听器真在树里（否则「一个都没跑」是死断言）。
        ProveReachable(root, owner.Ctx);

        // 上游 `const prepared = ctx.sessions.prepare()`。
        var prepared = store.Prepare(root, Sid("never-entered"));

        // 上游 `await expect(ctx.sessions.flush(prepared)).rejects.toThrow(/not live/)`。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await store.FlushAsync(prepared));
        Assert.Contains("not live", error.Message, StringComparison.Ordinal);

        // 上游 `expect(flushed).toEqual([])`。
        Assert.Empty(flushed);
        Assert.Equal(0, Volatile.Read(ref calls));
        // 补格：prepare 真的没进存储，所以也造不出活条目。
        Assert.Null(store.Get(Sid("never-entered")));
    }

    /// <summary>
    /// 上游 <c>:175</c>：detach 之前的 flush 按 owner carrier 让全局与 owner 都收到；
    /// detach 清掉载体之后，同一次生命周期的 stale flush 必须被拒，且不补发任何通知。
    /// </summary>
    [Fact]
    public async Task ADetachedCarrierRejectsStaleFlushes()
    {
        var (root, owner) = await ScaffoldAsync();
        var store = new SessionStore(owner.Ctx);
        var flushed = new List<string>();
        var calls = 0;

        _ = root.On(SessionStore.FlushEvent, args =>
        {
            Interlocked.Increment(ref calls);
            flushed.Add("global:" + SessionName(args));
            return null;
        });
        _ = owner.Ctx.On(SessionStore.FlushEvent, args =>
        {
            Interlocked.Increment(ref calls);
            flushed.Add("owner:" + SessionName(args));
            return null;
        });

        ProveReachable(root, owner.Ctx);

        // 上游 `prepare()` → `enter()`（**不 announce**）→ `flush()`。
        var session = store.Prepare(owner.Ctx, Sid("carried-flush"));
        var detach = store.Enter(session, owner.Ctx);

        Assert.True(await store.FlushAsync(session));
        // 上游 `expect(flushed.sort()).toEqual([global:<id>, owner:<id>])`。
        Assert.Equal(
            new List<string> { "global:carried-flush", "owner:carried-flush" },
            flushed.OrderBy(entry => entry, StringComparer.Ordinal).ToList());
        Assert.Equal(2, Volatile.Read(ref calls));

        detach();
        // 上游 `await expect(ctx.sessions.flush(session)).rejects.toThrow(/not live/)`。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await store.FlushAsync(session));
        Assert.Contains("not live", error.Message, StringComparison.Ordinal);
        // 上游 `expect(flushed).toHaveLength(2)`：stale flush 一个监听器都没碰。
        Assert.Equal(2, flushed.Count);
        Assert.Equal(2, Volatile.Read(ref calls));
        // 补格：detach 真的摘掉了条目。
        Assert.Null(store.Get(Sid("carried-flush")));

        // 补格：卸载是单次能力，再 detach 一次也不许让 stale flush 复活。
        detach();
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await store.FlushAsync(session));
        Assert.Equal(2, flushed.Count);
    }
}
