namespace Dsh.Session.Tests;

using Dsh.Cordis;
using Dsh.Scope;

/// <summary>
/// <c>session dispatch carriers</c> 的三条
/// （上游 <c>packages/core/session/tests/scoped.spec.ts</c> 的
/// <c>:30</c>／<c>:52</c>／<c>:64</c>，一个 <c>describe</c> 整族一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 接着换族。</b> §268 余账里 <c>scoped.spec.ts</c> 的
/// <c>sessions.flush()</c> 族余 6 条（<c>:101</c>／<c>:122</c>／<c>:140</c>／
/// <c>:163</c>／<c>:175</c>／<c>:192</c>），但 <c>:140</c> 要
/// <c>Promise.withResolvers</c> 慢监听器、<c>:101</c> 判的是并行完成顺序，
/// 都不如取同一文件里<b>整族未动</b>的
/// <c>describe('session dispatch carriers')</c>（3 条一个 <c>describe</c>）。
/// 这三条钉的是<b>进存储时捕获的路由载体</b>：有作用域的会话只被那个作用域
/// （及其祖先）看见、裸会话对打了标的监听器隐身、配对的销毁边复用同一个载体。
/// 同目录的 <c>session.dispatch</c> 未被移植，不构成候选。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>Dsh.Scope.Tests/ScopeGraphTests.cs</c> 的
/// <c>Target_RoutesScopedListenersByKey_WhileUntaggedListenersStayGlobal</c>
/// 与 <c>AnAncestorTaggedListenerHearsADescendantDispatch_NeverTheReverse</c>
/// 手工造 <c>ScopedCarrier.Target(...)</c> 再 <c>ctx.Filtered(...).Emit</c>，
/// 判的是<b>载体原语自己</b>的准入规则，<b>不经过</b>
/// <c>SessionStore.Enter</c>／<c>Announce</c>／<c>EmitDisposed</c> 任一条接缝。
/// ② <c>Dsh.Session.Tests/SessionStoreTests.cs</c> 的 26 条（含
/// <c>PrepareEnterAnnounce_RegisterASessionAndEmitCreated</c>、
/// <c>Detach_ContainsSyncAndAsyncDisposedListenerFailures</c>）全部在
/// 根 ctx 上挂全局监听器、用无作用域的存储，<b>既不铸作用域、也不传 scope caller，
/// 更没有一条判「哪个作用域收得到」</b>：它们判的是容错与顺序，不是路由。
/// ③ <c>SessionFlushTests.cs</c> 判的是 <c>FlushAsync</c> 的返回值／载荷／失败传播，
/// 与 carrier 是不同观察面。全目录搜 <c>Scope.Mint</c>／<c>ScopedCarrier</c>／
/// <c>ScopeGraph</c> 在 <c>Dsh.Session.Tests</c> 里 <b>零命中</b>。
/// <b>原语／装配器判过 ≠ 接缝判过。</b>
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b>
/// ① 上游 <c>mount()</c> 在根 ctx 装 <c>SessionStore</c>，
/// <c>scope.ctx.sessions.create()</c> 经插件依赖链解析出<b>带该作用域的 carrier</b>；
/// 本仓 <c>SessionStore.Enter</c> 的 carrier 键来自<b>构造存储的那个 ctx</b>
/// （<c>ScopedCarrier.Target(session, ScopeGraph.Of(_ctx))</c>），
/// <c>EmitCtx</c> 才来自 caller。于是等价夹具是
/// <b>把存储挂在 <c>scope.Ctx</c>、把根 ctx 作为 caller 传进去</b>：
/// carrier 仍是 owner 作用域，而监听器树仍是整棵树（根 ctx 能解析到所有后代）。
/// 「store 挂在哪」是本仓接缝的形状，不是行为差异，等价物、不新增差异号。
/// ② <c>createScope(inner, { name })</c> ⇒ <c>Scope.Mint(inner, key)</c>，
/// <c>scopeOf(scope.ctx)</c> ⇒ <c>ScopeGraph.Of(scope.Ctx)</c>；
/// 作用域键按引用索引，键必须沿用 <c>Mint</c> 用过的同一实例。
/// ③ <c>ctx.on('session/event', (_session, event) =&gt; ...)</c> ⇒
/// <c>ctx.On(SessionStore.EventEvent, args)</c>，<c>args[0]</c> 是
/// <c>Session</c>、<c>args[1]</c> 是 <c>SessionEvent</c>；
/// <c>event.type</c> ⇒ <c>SessionEvent.Type</c>，
/// <c>session.id</c> ⇒ <c>Session.Id.Value</c>，字面量逐字对齐。
/// ④ <c>expect(heard).toEqual([...])</c> ⇒ <c>Assert.Equal(new List&lt;string&gt; {...}, heard)</c>
/// （顺序也在判据里，不排序）。
/// ⑤ <c>ctx.sessions.prepare()/enter()/announce()/detach()</c> ⇒
/// <c>store.Prepare(root, id)</c>／<c>store.Enter(session, root)</c>／
/// <c>store.Announce(session)</c>／<c>detach()</c>。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// 三条都在「别的 scope 不收到」这个否定面上，先问<b>那一步真碰得到吗</b> ⇒
/// 每条都补一个不带 carrier 过滤的探针事件，<b>证明那个作用域的监听器确实在
/// 根 ctx 能解析到的树里</b>（否则「没收到」是死断言）。
/// T1 补事件真落盘、会话真进存储；T2 补根 ctx 确实无作用域标签
/// （裸 carrier 的正对照）；T3 补 detach 真的摘掉了条目、
/// 并再调一次卸载动作证明成对的销毁边只发一次。
/// <b>断言写在动作后果上；精确列表本身就是正对照。</b>
/// </para>
/// </remarks>
public sealed class SessionDispatchCarrierTests
{
    /// <summary>只用于证明「这个作用域的监听器真的能被解析到」的独立事件名。</summary>
    private const string ProbeEvent = "session-carrier/probe";

    private sealed record ScopeKey(string Name);

    private static SessionId Sid(string value) => new(value);

    /// <summary>照上游 <c>mintScope</c>：在一个宿主插件里铸作用域，键按引用索引。</summary>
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

    private static async Task<(Context Root, Scope Owner, Scope Other)> ScaffoldAsync()
    {
        var root = new Context();
        var owner = await MintScopeAsync(root, new ScopeKey("owner"), "owner-host");
        var other = await MintScopeAsync(root, new ScopeKey("other"), "other-host");

        return (root, owner, other);
    }

    /// <summary>
    /// 不带 carrier 过滤器地从根分发一次探针：收到就说明这个作用域确实挂在
    /// 监听器树里，「没收到 session 事件」才是 carrier 挡的，不是夹具没挂上。
    /// </summary>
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

    /// <summary>在根／owner／other 三处挂同一个事件的监听器，只记谁收到了。</summary>
    private static void Hear(
        Context root,
        Scope owner,
        Scope other,
        string name,
        List<string> heard,
        Func<object?[], string> describe)
    {
        _ = root.On(name, args =>
        {
            heard.Add("global:" + describe(args));
            return null;
        });
        _ = owner.Ctx.On(name, args =>
        {
            heard.Add("owner:" + describe(args));
            return null;
        });
        _ = other.Ctx.On(name, args =>
        {
            heard.Add("other:" + describe(args));
            return null;
        });
    }

    /// <summary>
    /// 上游 <c>:30</c>：从带作用域的上下文进入的会话，它的事件就在那个作用域里分发：
    /// owner 的 <c>session/created</c> 先到，追加之后全局与 owner 都收到
    /// <c>turn/start</c>，别的同级作用域一条都收不到。
    /// </summary>
    [Fact]
    public async Task AScopedSessionDispatchesItsEventsInThatScope()
    {
        var (root, owner, other) = await ScaffoldAsync();
        var store = new SessionStore(owner.Ctx);
        var heard = new List<string>();

        Hear(root, owner, other, SessionStore.EventEvent, heard,
            args => ((SessionEvent)args[1]!).Type);
        _ = owner.Ctx.On(SessionStore.CreatedEvent, args =>
        {
            heard.Add("owner-created:" + ((Session)args[0]!).Id.Value);
            return null;
        });
        _ = other.Ctx.On(SessionStore.CreatedEvent, args =>
        {
            heard.Add("other-created:" + ((Session)args[0]!).Id.Value);
            return null;
        });

        // 补格：other 的 scoped 监听器真的在根 ctx 能解析到的树里。
        ProveReachable(root, other.Ctx);

        // 上游 `const session = scope.ctx.sessions.create()`；§378 对称化之后本仓的
        // carrier 键来自**发起 enter 的 caller**，于是等价夹具就是 caller 传 owner.Ctx。
        // ⚠️ §378 时效标注：旧等价物「store 挂 owner.Ctx ＋ caller 传根 ctx」是
        // C361 形状差还在时的临时桥，按 §337 保留在类备注里作历史，不再用它造情形。
        var session = store.Create(owner.Ctx);
        session.Append(new TurnStartEvent(1));

        // 上游 `expect(heard).toEqual([...])`：created 只在 owner 一处，
        // turn/start 在全局与 owner 两处，other 一处都没有。
        Assert.Equal(
            new List<string>
            {
                "owner-created:" + session.Id.Value,
                "global:turn/start",
                "owner:turn/start",
            },
            heard);

        // 补格：动作真的发生过——会话进了存储、事件落进日志。
        Assert.Same(session, store.Get(session.Id));
        Assert.IsType<TurnStartEvent>(Assert.Single(session.SnapshotEvents()));
    }

    /// <summary>
    /// 上游 <c>:52</c>：裸会话无主体分发，只有未打标的全局监听器听得到，
    /// 带作用域的监听器一条都听不到。
    /// </summary>
    [Fact]
    public async Task ABareSessionDispatchesSubjectLess()
    {
        var (root, owner, _) = await ScaffoldAsync();
        var store = new SessionStore(root);
        var heard = new List<string>();

        _ = root.On(SessionStore.EventEvent, args =>
        {
            heard.Add("global:" + ((SessionEvent)args[1]!).Type);
            return null;
        });
        _ = owner.Ctx.On(SessionStore.EventEvent, args =>
        {
            heard.Add("owner:" + ((SessionEvent)args[1]!).Type);
            return null;
        });

        // 补格：owner 的 scoped 监听器真的在树里（不是「没挂上所以没收到」）。
        ProveReachable(root, owner.Ctx);
        // 补格：这个存储的挂载 ctx 确实没有作用域键，才造得出无主体 carrier。
        Assert.Null(ScopeGraph.Of(root));

        // 上游 `const bare = ctx.sessions.create(); bare.append('turn/start', ...)`。
        var bare = store.Create();
        bare.Append(new TurnStartEvent(1));

        // 上游 `expect(heard).toEqual(['global:turn/start'])`。
        Assert.Equal(new List<string> { "global:turn/start" }, heard);

        // 补格：动作真的发生过。
        Assert.Same(bare, store.Get(bare.Id));
        Assert.IsType<TurnStartEvent>(Assert.Single(bare.SnapshotEvents()));
    }

    /// <summary>
    /// 上游 <c>:64</c>：成对的销毁通知复用进存储时捕获的那个 owner carrier，
    /// 因此全局与 owner 听到、别的同级作用域听不到。
    /// </summary>
    [Fact]
    public async Task DisposalReusesTheCapturedOwnerCarrier()
    {
        var (root, owner, other) = await ScaffoldAsync();
        var store = new SessionStore(owner.Ctx);
        var heard = new List<string>();

        Hear(root, owner, other, SessionStore.DisposedEvent, heard,
            args => ((Session)args[0]!).Id.Value);

        // 补格：other 的 scoped 监听器真的在树里。
        ProveReachable(root, other.Ctx);

        // 上游 `prepare()` → `enter()` → `announce()` → `detach()`。
        var session = store.Prepare(owner.Ctx, Sid("carried"));
        var detach = store.Enter(session, owner.Ctx);
        store.Announce(session);
        detach();

        // 上游 `expect(heard).toEqual(['global:<id>', 'owner:<id>'])`。
        Assert.Equal(
            new List<string> { "global:carried", "owner:carried" },
            heard);

        // 补格：detach 真的摘掉了条目；卸载是单次能力，再调一次也不许再发一条销毁边。
        Assert.Null(store.Get(Sid("carried")));
        detach();
        Assert.Equal(
            new List<string> { "global:carried", "owner:carried" },
            heard);
    }
}
