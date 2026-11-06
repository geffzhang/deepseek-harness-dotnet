namespace Dsh.Session.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>
/// <c>session/flush</c> 屏障的三条
/// （上游 <c>packages/core/session/tests/scoped.spec.ts</c> 的
/// <c>:83</c>／<c>:90</c>／<c>:129</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 换族。</b> §267 余账里 <c>tool-order.spec.ts</c> 余 1、
/// <c>contract-regressions.spec.ts</c> 余 20、<c>interception.spec.ts</c> 余 17，
/// 都凑不出三条同 <c>describe</c> 的族。重新盘上游 spec：
/// <c>packages/core/agent-loop/tests/serial-listener-review.spec.ts</c> 三条全要
/// <c>LocalFileReference</c>／<c>Subagent*</c> 插件装载层（<c>C264</c>）与
/// JS 微任务时序 ⇒ 结构性挡住；<c>acp</c>／<c>api</c>／<c>client</c> 等目录属 B5
/// 协议服务与 UI、尚未移植 ⇒ 同样结构性挡住。
/// 取 <b><c>packages/core/session/tests/scoped.spec.ts</c></b> 的
/// <c>describe('sessions.flush()')</c>（9 条同族）里夹具最稳的三条：
/// <b>无监听器／有监听器／同步抛错不饿死后续监听器</b>，覆盖
/// <c>SessionStore.FlushAsync</c> 的成功、参与与失败三条路。
/// 该族另一半（<c>:101</c> 的并行完成顺序、<c>:140</c> 的
/// <c>Promise.withResolvers</c> 慢监听器、<c>:163</c>／<c>:175</c> 的
/// <c>prepare</c>／<c>enter</c>／<c>detach</c> 载体）留余账。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>Dsh.Session.CheckpointPolicy.Tests/CheckpointPolicyTests.cs</c> 挂
/// <c>SessionStore.FlushEvent</c> 监听器判的是 <b>checkpoint 策略</b>
/// （哪些原语被拒／放行、失败如何回滚），把 flush 当成策略的一次输入，
/// <b>从不判 <c>FlushAsync</c> 的返回值、载荷与失败传播</b>。
/// ② <c>Dsh.Session.Persistence.Jsonl/JsonlBackend.cs</c> 的 <c>FlushSession</c>
/// 是后端耐久屏障的<b>监听器实现</b>，不是 <c>SessionStore.FlushAsync</c> 本身。
/// ③ <c>Dsh.AgentLoop.Tests</c> 各替身里的 <c>FlushAsync</c> 是
/// <c>ISessionHandle</c>／<c>SessionPersistence</c> 的<b>替身</b>，
/// 不跑 <c>SessionStore</c> 的分发。
/// ④ <c>SessionStoreTests.cs</c> 对齐的是上游 <c>session.spec.ts</c> 的
/// <c>describe('SessionStore')</c>（创建／进入／公告／拆卸），不含
/// <c>scoped.spec.ts</c> 的 flush 族。全目录搜 <c>FlushAsync(session)</c>
/// 作为断言 <b>零命中</b>。
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b>
/// ① <c>ctx.sessions.flush(session)</c> ⇒ <c>SessionStore.FlushAsync(session)</c>
/// （<c>Task&lt;bool&gt;</c>）；<c>resolves.toBe(false/true)</c> ⇒
/// <c>Assert.False/True(await ...)</c>。
/// ② <c>ctx.on('session/flush', current =&gt; ...)</c> ⇒
/// <c>Context.On(SessionStore.FlushEvent, args)</c> 的 <c>args[0]</c> 是
/// <c>Session</c>（<c>FlushAsync</c> 里 <c>resolveArgs/invokeArgs</c> 都装它）。
/// ③ <c>throw new Error('disk full')</c> ⇒
/// <c>InvalidOperationException("disk full")</c>；上游断言取的是
/// <c>error.message</c>，本仓取 <c>Exception.Message</c>，<b>逐字一致、没有
/// <c>Error:</c> 前缀的形状差</b>（<c>C121</c> 的警告文本差只出现在日志里）。
/// ④ <c>expect(flushed).toEqual([session])</c> ⇒
/// <c>Assert.Same(session, Assert.Single(flushed))</c>：
/// <c>Session</c> 是引用类型，同一实例比深比较更严，等价物、不新增差异号。
/// ⑤ <c>ctx.sessions.create()</c> ⇒ <c>store.Create()</c>
/// （<c>Create</c> 内部就 <c>Enter</c>，<c>LiveEntryFor</c> 能找到活条目）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// T1 上游只判 <c>false</c> ⇒ 补「flush 早退没破坏会话」
/// （之后 <c>Append</c> 成功、日志恰好一条）；
/// T2 补「监听器恰好调用 1 次」置位与载荷的<b>同一引用</b>；
/// T3 上游判了「后续监听器仍收到」但没判「抛错那个真的抛过」⇒
/// 补置位计数、异常消息逐字、后续载荷同一引用
/// （<b>两个否定／异常断言叠起来仍是死断言</b>，正对照不能少）。
/// <b>断言写在动作的后果上；否定断言配正对照。</b>
/// </para>
/// </remarks>
public sealed class SessionFlushTests
{
    /// <summary>装好一个内存会话存储。</summary>
    /// <returns>上下文与存储。</returns>
    private static async Task<(Context Ctx, SessionStore Store)> SetupAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();

        return (ctx, Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName)));
    }

    /// <summary>
    /// 上游 <c>:83</c>：没有任何 <c>session/flush</c> 监听器时，
    /// 一次普通 flush 成功但返回 <c>false</c>（没有参与者）。
    /// </summary>
    [Fact]
    public async Task AllowsAnOrdinaryFlushWithNoListeners()
    {
        var (_, store) = await SetupAsync();
        var session = store.Create();

        // 上游 `await expect(ctx.sessions.flush(session)).resolves.toBe(false)`。
        Assert.False(await store.FlushAsync(session));

        // 补格：零监听器时的早退没有把会话弄坏。
        session.Append(new TurnStartEvent(1));
        Assert.Single(session.SnapshotEvents());
    }

    /// <summary>
    /// 上游 <c>:90</c>：有一个参与的监听器并且它成功，
    /// flush 返回 <c>true</c>，监听器拿到的是那一个会话。
    /// </summary>
    [Fact]
    public async Task ReportsAParticipatingListenerAfterItSucceeds()
    {
        var (ctx, store) = await SetupAsync();
        var session = store.Create();

        var flushed = new List<Session>();
        var calls = 0;
        _ = ctx.On(SessionStore.FlushEvent, args =>
        {
            Interlocked.Increment(ref calls);
            flushed.Add((Session)args[0]!);
            return null;
        });

        // 上游 `await expect(ctx.sessions.flush(session)).resolves.toBe(true)`。
        Assert.True(await store.FlushAsync(session));
        // 上游 `expect(flushed).toEqual([session])`。
        Assert.Same(session, Assert.Single(flushed));

        // 补格：监听器真的被调用过、且只被调用一次。
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    /// <summary>
    /// 上游 <c>:129</c>：某个监听器同步抛错不许饿死后面的监听器；
    /// 失败原值回给调用方，后续监听器照常收到会话。
    /// </summary>
    [Fact]
    public async Task DoesNotLetASynchronousFlushFailureStarveLaterListeners()
    {
        var (ctx, store) = await SetupAsync();
        var session = store.Create();

        var threw = 0;
        var flushed = new List<Session>();
        _ = ctx.On(SessionStore.FlushEvent, _ =>
        {
            Interlocked.Increment(ref threw);
            throw new InvalidOperationException("disk full");
        });
        _ = ctx.On(SessionStore.FlushEvent, args =>
        {
            flushed.Add((Session)args[0]!);
            return null;
        });

        // 上游 `await expect(ctx.sessions.flush(session)).rejects.toThrow('disk full')`。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await store.FlushAsync(session));
        Assert.Equal("disk full", error.Message);

        // 上游 `expect(flushed).toEqual([session])`。
        Assert.Same(session, Assert.Single(flushed));

        // 补格：抛错的那个监听器真的被调用过（否则「没饿死」是死断言）。
        Assert.Equal(1, Volatile.Read(ref threw));
    }
}
