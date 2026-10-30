namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 注册表本体（上游 <c>tests/agent.spec.ts</c> 剩下的 14 条：注册表 9 ＋ 工厂接缝 4 ＋ 取消契约 1）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两处改了方向、一处换了判法，理由各自写在用例上。</b> 上游第 1 条整条建立在
/// <c>ctx.inject(['typert'])</c> 上（本仓没有 typert 协议，见 `C081` 与 `C119` 同一族，
/// 区别只是那次缺的是 `session` 查找器、这次缺的是 `agent` 那一对），
/// 工厂接缝第 4 条建立在 <c>symbols.original</c>（traced proxy，`C260`），
/// 取消契约那条是编译期的类型相等（本仓落成元数据判据）。三条都不是"判不了就跳过"，
/// 而是**换判它们真正想保住的那件事**——按 §177 M15 / §179 第五节的纪律。
/// </para>
/// <para>
/// <b>这一片比上游多判的两件事。</b> ① <see cref="AgentRegistry.Register"/> 的 effect 归**访问上下文**的
/// fiber（`C261`），上游靠 cordis 的 <c>this.ctx</c> 重绑，本仓只能显式收 <c>caller</c>——
/// 取错这一格不报错，所以必须有一条真插件 fiber 的用例（第 1 条与工厂那条 HMR 各走一遍）；
/// ② 上游"未公告的插入不发销毁"只写在注释里（`v8 ignore next` 那段），这里由第 8 条钉住。
/// </para>
/// <para>
/// <b>第 8 条的名字里有一半没有牙，这是实测出来的（不是推测）。</b> 它叫
/// <c>stale/idempotent detach cannot remove a replacement</c>，可那个撤下闭包是**单发**的，
/// 第三次调用到不了 `DetachEntered` ⇒ 把条目身份判定换成"按 id 删"（变异 M1）**照样全绿**。
/// 上游自己也在那一行标了 <c>v8 ignore next</c>。于是它被登记成**诊断变异（预期绿）**，
/// 而那条用例的 remarks 写清了它真正的牙齿在哪四处。
/// </para>
/// <para>
/// <b>报数纪律：</b>本类 <b>14</b> 条，与上游 <c>agent.spec.ts</c> 里那三块一条不差
/// （注册表 9 ＋ 工厂接缝 4 ＋ 取消契约 1；`agentEvents()` 那 3 条在
/// <see cref="AgentEventsTests"/>，发起者那 12 条在 <see cref="AgentInitiatorTests"/>）。
/// </para>
/// </remarks>
public sealed class AgentRegistryTests
{
    /// <summary>条目表里的那一个活代理被两条"查找"同样地解析出来，并随 owner 一起消失。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游第 1 条改方向（没有 typert 协议，`C081` / `C119` 同一族的第二处）。</b> 它判的是
    /// <c>ctx.typert.lookups.get('agent')</c> 的五个字段（<c>parameter</c> / <c>wire</c> / <c>resource</c> /
    /// 两个类型符号）与 <c>contexts.getHost('agent')</c> 的注册。本仓没有 typert registry，
    /// 那两个"查找"连对象都不存在——硬写只会写成一句假话。
    /// </para>
    /// <para>
    /// <b>换判的是它真正想保住的那件事：一个真源、三个相位。</b> 两个查找都由**同一条**活条目查询供数
    /// （<c>resolve(id) → get(id)</c> 与 <c>resolve(id) → get(id)?.ctx</c>），于是只要能证明
    /// "有条目时两边都指着同一个对象、条目撤下后两边同时空、owner 卸载后条目自己走掉"，
    /// 上游那几条的用处都在。⚠️ 这里判不到"有没有第二个真源"——那要靠实现里根本没有第二张表，
    /// 而本仓的 `_store` 是唯一的；所以这条判据的牙齿落在**三个相位**上，不在"两个查找"上。
    /// </para>
    /// <para>
    /// <b>"随 owner 消失"必须走真插件 fiber（`C261`）。</b> 用注册表自己的 fiber 判不出来：
    /// 那正是"取错归属"时也会通过的那条路。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResolvesTheSameLiveAgentForBothLookupsAndWithdrawsThemWithTheOwner()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var (owner, inner) = await StartChildAsync(harness.Ctx);

        // 前置：两个上下文真的不是同一个对象，否则下面"经 inner 登记"就退化成"经 root 登记"。
        Assert.NotSame(harness.Ctx, inner);

        var agent = new TestAgent("remote-agent");
        var registration = service.Register(agent, inner);
        await Promptly(registration.Settled);

        // 条目挂在 inner 的 fiber 上，但表是注册表的：根上下文照样解析得到。
        Assert.Same(agent, service.Get(agent.Id));
        Assert.Same(agent.Ctx, service.Get(agent.Id)!.Ctx);

        // "找不到"是 null，不是抛——宿主解析一个不存在的 id 不该炸。
        Assert.Null(service.Get(new SessionId("never-registered")));

        // 撤下条目：两条查找一起空。
        await Promptly(registration.DisposeAsync().AsTask());
        Assert.Null(service.Get(agent.Id));
        Assert.Null(service.Get(agent.Id)?.Ctx);

        // 再登记一次，然后让 owner fiber 卸载：这才是"随 owner 消失"的那条路。
        service.Register(agent, inner);
        await Promptly(owner.DisposeAsync());
        Assert.Null(service.Get(agent.Id));
        Assert.Empty(service.List());

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>登记的是**那一个**代理、发出的是一对生命周期边、重复 id 当场拒。</summary>
    /// <remarks>
    /// <b>"exact entries"要判三处。</b> 查得到的必须是同一个对象（不是等价的副本）、
    /// <c>list()</c> 与 <c>roots()</c> 都要有它、重复 id 必须拒。
    /// 只判"查得到"会让一个"登记了两份"的实现通过；只判重复被拒会让一个"覆盖写"的实现通过
    /// ——两个一起判才把"条目表是键唯一的"这件事钉住。
    /// </remarks>
    [Fact]
    public async Task RegistersExactEntriesEmitsThePairedLifecycleAndRejectsADuplicateId()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var lifecycle = new List<string>();
        harness.Ctx.On(AgentEventNames.Created, args => Record("created", args, lifecycle));
        harness.Ctx.On(AgentEventNames.Disposed, args => Record("disposed", args, lifecycle));

        var agent = new TestAgent("a1");
        var registration = service.Register(agent);
        await Promptly(registration.Settled);

        Assert.Same(agent, service.Get(agent.Id));
        Assert.Equal([agent], service.List());
        Assert.Equal([agent], service.Roots());

        var duplicate = service.Register(new TestAgent("a1"));
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => duplicate.Settled);
        Assert.Contains("already registered", rejected.Message, StringComparison.Ordinal);
        Assert.Equal([agent], service.List());

        // 销毁句柄 = 撤下条目（上游那条用例里 `unregister on owner disposal` 的另一半在下面第 1 条）。
        await Promptly(registration.DisposeAsync().AsTask());
        Assert.Null(service.Get(agent.Id));
        Assert.Empty(service.List());
        Assert.Equal(["created:a1", "disposed:a1"], lifecycle);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>代理 id 与会话 id 不一致时当场拒，而且**一个字都不进表**。</summary>
    /// <remarks>
    /// <b>两道断言缺一不可。</b> 只判"抛了"会让一个"先插表再校验"的实现通过：
    /// 那种实现抛完之后表里留着一个 id 与 session 对不上的条目，而后面每一次
    /// <c>get(id)</c> 都会拿到它。
    /// </remarks>
    [Fact]
    public async Task RejectsAnAgentWhoseRegistryAndSessionIdentitiesDiffer()
    {
        var harness = await StartAsync();
        var agent = new TestAgent("agent-id", sessionId: "session-id");

        var error = Assert.Throws<InvalidOperationException>(() => harness.Service.Enter(agent, null));
        Assert.Equal("agent id \"agent-id\" does not match session id \"session-id\"", error.Message);
        Assert.Empty(harness.Service.List());

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>运行时创建者与登记顺序是两件事：子代理排在根后面，而根只有根一个。</summary>
    /// <remarks>
    /// <b><c>isOwnedBy(root, root)</c> 必须是假——这是整条用例的支点。</b> 把所有人当成"自己的 owner"
    /// （比如缺省 owner 写成 agent 自己）会让另外两条也通过，只有这一条会红。
    /// 撤下之后同一条查询也要变假：所有权跟着条目，不跟着那个对象。
    /// </remarks>
    [Fact]
    public async Task TracksRuntimeCreatorOwnershipSeparatelyFromRegistryOrder()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var root = new TestAgent("root");
        var child = new TestAgent("child");

        var detachRoot = service.Enter(root, null);
        await service.AnnounceAsync(root, SessionStartSource.Startup);
        var detachChild = service.Enter(child, root);
        await service.AnnounceAsync(child, SessionStartSource.Startup);

        Assert.Equal([root, child], service.List());
        Assert.Equal([root], service.Roots());
        Assert.True(service.IsOwnedBy(child.Id, root));
        Assert.False(service.IsOwnedBy(root.Id, root));
        Assert.False(service.IsOwnedBy(new SessionId("missing"), root));

        detachChild();
        Assert.False(service.IsOwnedBy(child.Id, root));
        Assert.Equal([root], service.List());

        detachRoot();
        Assert.Empty(service.List());
        Assert.False(service.IsOwnedBy(root.Id, root));

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>创建监听器抛错：条目回滚，而**已经交付了一半**的那条边被成对的销毁配平。</summary>
    /// <remarks>
    /// <para>
    /// <b>三条断言合起来才是"配平"。</b> "创建失败"（任务故障）、"表里没有它"、
    /// 以及"前一个监听器看见过 created，所以必须看见 disposed"。
    /// 只判前两条会让一个"不回滚、也不发销毁"的实现通过；只判第三条会让一个"发销毁但不回滚"的实现通过。
    /// </para>
    /// <para>
    /// <b>两条监听器的顺序是判据的一部分。</b> 第一条必须**先**跑过，第二条才抛——
    /// 否则"部分交付"这件事根本没发生。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RollsBackTheEntryAndPairsAPartiallyDeliveredCreationWhenAListenerThrows()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var lifecycle = new List<string>();
        harness.Ctx.On(AgentEventNames.Created, args => Record("created", args, lifecycle));
        harness.Ctx.On(AgentEventNames.Created, _ => throw new InvalidOperationException("creation veto"));
        harness.Ctx.On(AgentEventNames.Disposed, args => Record("disposed", args, lifecycle));

        var registration = service.Register(new TestAgent("vetoed"));
        var vetoed = await Assert.ThrowsAsync<InvalidOperationException>(() => registration.Settled);
        Assert.Equal("creation veto", vetoed.Message);

        Assert.Null(service.Get(new SessionId("vetoed")));
        Assert.Empty(service.List());
        Assert.Equal(["created:vetoed", "disposed:vetoed"], lifecycle);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>异步创建失败照样回滚，而销毁监听器的两种失败都被接住、分开记一句。</summary>
    /// <remarks>
    /// <para>
    /// <b>四个方向各有一个监听器，少一个就有一条路测不到。</b>
    /// 创建侧：抛的任务（让创建失败）＋ 后面那个（必须**不**跑，串行遇到失败就停）。
    /// 销毁侧：同步抛、返回失败的任务、以及最后那个好监听器（它跑过就说明前面两个没饿死它）。
    /// </para>
    /// <para>
    /// <b>两句警告的措辞不同（<c>threw</c> / <c>rejected</c>），顺序也要对。</b>
    /// 上游对 <c>Error</c> 做 <c>String()</c> 得到 <c>Error: 消息</c>，本仓照这个形状写（`C251` 定的口径）。
    /// 断言之前让出一次线程，照上游 <c>await Promise.resolve()</c> 的做法：拒绝**能**被延后观察，
    /// 那句警告晚一个回合落地是允许的，而"哪一句在前"不是。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RollsBackAnAsynchronousCreationRejectionAndContainsEveryDisposalListenerFailure()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var warnings = new WarningSink();
        harness.Ctx.Logger.AddSink(warnings);
        var heard = new List<string>();

        harness.Ctx.On(
            AgentEventNames.Created,
            _ => Task.FromException(new InvalidOperationException("created async")));
        harness.Ctx.On(AgentEventNames.Created, _ => Add(heard, "unreachable"));
        harness.Ctx.On(AgentEventNames.Disposed, _ => throw new InvalidOperationException("disposed sync"));
        harness.Ctx.On(
            AgentEventNames.Disposed,
            _ => Task.FromException(new InvalidOperationException("disposed async")));
        harness.Ctx.On(AgentEventNames.Disposed, args => Record("live", args, heard));

        var registration = service.Register(new TestAgent("contained"));
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => registration.Settled);
        Assert.Equal("created async", rejected.Message);
        await Task.Yield();

        Assert.Equal(["live:contained"], heard);
        Assert.Empty(service.List());
        Assert.Equal(
            [
                "agent \"contained\": agent/disposed listener threw: Error: disposed sync",
                "agent \"contained\": agent/disposed listener rejected: Error: disposed async",
            ],
            warnings.Messages);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>创建监听器逐个被等：下一个要等上一个跑完，登记完成要等全部跑完。</summary>
    /// <remarks>
    /// <para>
    /// <b>四个观测点按顺序钉住整条串行链。</b> 第一个监听器把自己挂住之后，
    /// 顺序必须是"只有它开过头"；放行之后必须恰好是 "第一个收尾 → 第二个 → 登记完成"。
    /// 只判"最后都跑了"会让一个并行分发的实现通过，而那正是这条用例要防的。
    /// </para>
    /// <para>
    /// <b>分发还没收尾时第二次 <c>announce</c> 必须拒。</b> 上游在同一个窗口里判这件事，
    /// 它靠的是 <c>announcing</c> 标记写在分发之前——本仓一样，而这条断言是那个标记唯一的判据。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AwaitsEachCreationListenerBeforeTheNextListenerAndRegistrationCompletion()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        harness.Ctx.On(
            AgentEventNames.Created,
            args =>
            {
                order.Add("first:start");
                entered.TrySetResult();
                return HoldAsync(release.Task, order);
            });
        harness.Ctx.On(AgentEventNames.Created, _ => Add(order, "second"));

        var agent = new TestAgent("serial");
        var registration = service.Register(agent);
        var ready = MarkReadyAsync(registration.Settled, order);

        await entered.Task;
        Assert.Equal(["first:start"], order);

        var twice = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.AnnounceAsync(agent, SessionStartSource.Startup));
        Assert.Contains("already announced", twice.Message, StringComparison.Ordinal);

        release.TrySetResult();
        await ready;
        Assert.Equal(["first:start", "first:end", "second", "ready"], order);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>插入与公告是两步；重复撤下是空操作，未公告的插入不发销毁。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游这条的名字里有一半在这里没有牙齿（实测，不是推测）。</b> 它叫
    /// <c>stale/idempotent detach cannot remove a replacement</c>，做法是撤下第一条、插进替代者、
    /// **再撤一次第一条**。可是那个撤下闭包是<b>单发</b>的（<c>entered</c> 翻成假就再进不去），
    /// 所以第三次调用在到 <c>DetachEntered</c> 之前就返回了——把条目身份判定换成"按 id 删"
    /// （变异 M1）**照样全绿**。上游自己也把那一行标成 <c>v8 ignore next</c>
    /// （注释是"<c>enter()</c> 在单发能力还活着时会拒掉替代者"）。
    /// </para>
    /// <para>
    /// <b>于是这条判据真正的牙齿在别处：</b>① 插入是插入、公告是公告（<c>enter</c> 之后一条边都没有）；
    /// ② 重复撤下是空操作（第二次不抛、不重复发销毁）；③ 未公告的插入被撤下时**不发**销毁边
    /// （替代者从头到尾没被公告，生命周期列表不该多出一条）；④ <c>announce</c> 只认**那一个对象**
    /// （同一个 id 换了对象 ⇒ <c>not live</c>）。M2 / M14 各自红，M1 绿是诊断值。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task SeparatesEntryFromAnnouncementAndAStaleDetachCannotRemoveAReplacement()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var lifecycle = new List<string>();
        harness.Ctx.On(AgentEventNames.Created, args => Record("created", args, lifecycle));
        harness.Ctx.On(AgentEventNames.Disposed, args => Record("disposed", args, lifecycle));

        var first = new TestAgent("split");
        var detachFirst = service.Enter(first, null);
        Assert.Empty(lifecycle);

        await service.AnnounceAsync(first, SessionStartSource.Startup);
        var twice = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.AnnounceAsync(first, SessionStartSource.Startup));
        Assert.Contains("already announced", twice.Message, StringComparison.Ordinal);

        detachFirst();
        detachFirst();
        Assert.Null(service.Get(first.Id));

        var replacement = new TestAgent("split");
        var detachReplacement = service.Enter(replacement, null);
        detachFirst();
        Assert.Same(replacement, service.Get(replacement.Id));

        // 代理 id 对得上、对象对不上：那不是"这一条"，所以拒。
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.AnnounceAsync(first, SessionStartSource.Startup));
        Assert.Contains("not live", stale.Message, StringComparison.Ordinal);

        detachReplacement();
        Assert.Null(service.Get(replacement.Id));
        Assert.Equal(["created:split", "disposed:split"], lifecycle);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>创建监听器里要求撤下：可见性与销毁都推迟到这次串行分发收尾。</summary>
    /// <remarks>
    /// <b>三个时刻都要判"还看得见"。</b> 撤下之后同一个监听器里、下一个监听器里，
    /// <c>get</c> 都必须仍然返回那个代理——而销毁边必须排在**所有**创建监听器之后。
    /// 一个"立刻删"的实现会让第三、四个观测点变成假；一个"删了但先发销毁"的实现
    /// 会让顺序变成 <c>disposed</c> 在 <c>second</c> 之前。
    /// </remarks>
    [Fact]
    public async Task DefersADetachRequestedByACreationListenerUntilThatDispatchUnwinds()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var order = new List<string>();
        var agent = new TestAgent("reentrant");
        Action? detach = null;

        harness.Ctx.On(
            AgentEventNames.Created,
            _ =>
            {
                order.Add($"first:{Live(service, agent)}");
                detach!();
                order.Add($"after-detach:{Live(service, agent)}");
                return null;
            });
        harness.Ctx.On(AgentEventNames.Created, _ =>
        {
            order.Add($"second:{Live(service, agent)}");
            return null;
        });
        harness.Ctx.On(AgentEventNames.Disposed, _ =>
        {
            order.Add("disposed");
            return null;
        });

        detach = service.Enter(agent, null);
        await service.AnnounceAsync(agent, SessionStartSource.Startup);

        Assert.Equal(
            ["first:true", "after-detach:true", "second:true", "disposed"],
            order);
        Assert.Null(service.Get(agent.Id));

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>没有工厂时那条拒是以任务形式来的；有了工厂就**原样**转交调用方的上下文。</summary>
    /// <remarks>
    /// <para>
    /// <b>转交的是调用方那个上下文，不是注册表自己的。</b> 上游靠 cordis 的 <c>this.ctx</c> 重绑
    /// （`C247` 那一族），本仓显式传。这条判据的牙齿在 <c>Assert.NotSame(root, inner)</c> 这个前置上：
    /// 两个上下文要是同一个对象，"传对了"就无从判起。
    /// </para>
    /// <para>
    /// <b>父代理两处都必须是空的。</b> 上游判 <c>parentAgent</c> 是 <c>undefined</c>——
    /// 本仓是 <see langword="null"/>，"没人给"与"给了空"在这里都只能是它（`C258`：选项只到两格）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RequiresAFactoryAndDelegatesThroughTheCallingContext()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var (owner, inner) = await StartChildAsync(harness.Ctx);
        Assert.NotSame(harness.Ctx, inner);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateAsync(inner, new CreateAgentOptions { SessionId = new SessionId("s") }));
        Assert.Equal(AgentRegistry.NoFactoryMessage, missing.Message);

        var factory = new StubFactory();
        service.SetFactory(factory, inner);

        await service.CreateAsync(inner, new CreateAgentOptions { SessionId = new SessionId("create-s") });
        await service.ResumeAsync(inner, new ResumeAgentOptions { ResumeSessionId = new SessionId("resume-s") });

        Assert.Same(inner, Assert.Single(factory.Creates).OwnerCtx);
        Assert.Same(inner, Assert.Single(factory.Resumes).OwnerCtx);
        Assert.Null(Assert.Single(factory.Creates).Options.ParentAgent);
        Assert.Null(Assert.Single(factory.Resumes).Options.ParentAgent);

        await Promptly(owner.DisposeAsync());
        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>运行时父在选项里，与调用方上下文是两件事。</summary>
    /// <remarks>
    /// <b>两个断言互相做对照。</b> 只有"父在选项里"会让一个"也把 owner 当成父"的实现通过；
    /// 只有"owner 是调用方"会让一个"父丢了"的实现通过。一起判才说明这两格没有串。
    /// </remarks>
    [Fact]
    public async Task KeepsTheRuntimeParentInOptionsSeparatelyFromTheCallerContext()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var factory = new StubFactory();
        service.SetFactory(factory);

        var parent = new TestAgent("parent");
        var registration = service.Register(parent);
        await Promptly(registration.Settled);

        await service.CreateAsync(
            harness.Ctx,
            new CreateAgentOptions { SessionId = new SessionId("child"), ParentAgent = parent });

        var call = Assert.Single(factory.Creates);
        Assert.Same(parent, call.Options.ParentAgent);
        Assert.Same(harness.Ctx, call.OwnerCtx);
        Assert.NotSame(parent.Ctx, call.OwnerCtx);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>第二个工厂登记不上；而槽跟着**登记它的那个 fiber** 一起清空（HMR）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条是 `C261` 唯一的判据。</b> 上游的 <c>setFactory</c> 走 <c>this.ctx.effect</c>，而
    /// <c>this.ctx</c> 按访问上下文重绑——于是插件卸载时槽自动清空。本仓没有重绑，
    /// 如果 effect 挂在注册表自己的 fiber 上，那个槽会活到整个服务卸载，
    /// 而症状是"热重载之后旧工厂还在，新工厂登记不上"：**不报错**，只是创建出来的代理归了别人。
    /// </para>
    /// <para>
    /// <b>顺序是判据的一半。</b> 先判"卸载前能创建"（正对照），再判"卸载后拒"——
    /// 只判后者会让一个"从来没有工厂"的实现通过。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RejectsASecondFactoryAndClearsTheSlotWithItsOwner()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var (owner, inner) = await StartChildAsync(harness.Ctx);

        service.SetFactory(new StubFactory(), inner);
        var duplicate = Assert.Throws<InvalidOperationException>(
            () => service.SetFactory(new StubFactory(), inner));
        Assert.Contains("already registered", duplicate.Message, StringComparison.Ordinal);

        // 正对照：卸载之前创建是通的。
        Assert.NotNull(await service.CreateAsync(
            harness.Ctx,
            new CreateAgentOptions { SessionId = new SessionId("before-s") }));

        await Promptly(owner.DisposeAsync());

        var after = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateAsync(
                harness.Ctx,
                new CreateAgentOptions { SessionId = new SessionId("after-s") }));
        Assert.Equal(AgentRegistry.NoFactoryMessage, after.Message);

        // 槽真空了：同一层还能再登记一个。
        service.SetFactory(new StubFactory());
        Assert.NotNull(await service.ResumeAsync(
            harness.Ctx,
            new ResumeAgentOptions { ResumeSessionId = new SessionId("after-s") }));

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>工厂槽里就是**那一个**对象：没有折回、没有包装，撤下之后槽是真空的。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游那条改方向（`C260`）。</b> 它判"已经是 traced proxy 的服务被折回原对象"
    /// （<c>symbols.original</c>），为的是"不要叠两层代理"。本仓没有 traced proxy，
    /// 也没有任何会包一层的路径，所以"折回"这件事无可观测。
    /// </para>
    /// <para>
    /// <b>换判的是那条用例真想防的事：登记进去的东西被换掉、或者槽里留着幽灵。</b>
    /// 两个不同的工厂实例：登记哪个就只调哪个（另一个一次都不该被调到），
    /// 而销毁句柄之后再登记另一个必须能成——后一条会抓住"槽没清"与"槽被清成别人的"两种错。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DelegatesToTheExactRegisteredFactoryAndLeavesNoGhostInTheSlot()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var first = new StubFactory();
        var second = new StubFactory();

        var slot = service.SetFactory(first);
        await service.CreateAsync(harness.Ctx, new CreateAgentOptions { SessionId = new SessionId("c1") });
        await service.ResumeAsync(harness.Ctx, new ResumeAgentOptions { ResumeSessionId = new SessionId("r1") });

        Assert.Single(first.Creates);
        Assert.Single(first.Resumes);
        Assert.Empty(second.Creates);
        Assert.Empty(second.Resumes);

        await slot.DisposeAsync();
        service.SetFactory(second);
        await service.CreateAsync(harness.Ctx, new CreateAgentOptions { SessionId = new SessionId("c2") });

        Assert.Single(first.Creates);
        Assert.Single(second.Creates);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>取消的入参类型就是那一套封闭的"为什么"。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游那条是编译期的类型相等，本仓把它钉在元数据上。</b>
    /// <c>expectTypeOf&lt;Parameters&lt;Agent['cancel']&gt;[0]&gt;().toEqualTypeOf&lt;AgentCancelCause&gt;()</c>
    /// 想保的是"这里传不了 <c>string</c>、传不了 <c>object</c>、也传不了别的近似类型"——
    /// 在 C# 里那件事本来就编译期成立，会**悄悄退步**的只有两处：参数类型被放宽
    /// （比如改成 <c>object</c> 好让调用方省事），或者有人插了第三个位置参数。
    /// 两处都只有元数据判得出来，源码文本判不出来（§169 的同一条纪律）。
    /// </para>
    /// </remarks>
    [Fact]
    public void ExposesTheClosedTypedCancellationCauseAtTheAgentSeam()
    {
        var cancel = typeof(IAgent).GetMethod(nameof(IAgent.Cancel));
        Assert.NotNull(cancel);

        var parameters = cancel.GetParameters();
        Assert.Equal(2, parameters.Length);
        Assert.Equal(typeof(AgentCancelCause), parameters[0].ParameterType);
        Assert.Equal(typeof(CancelOptions), parameters[1].ParameterType);
        Assert.True(parameters[1].IsOptional);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>把一条生命周期边记成 <c>前缀:id</c>（两个载荷都继承同一个基类，所以一次转型就够）。</summary>
    private static object? Record(string prefix, object?[] args, List<string> into)
    {
        into.Add($"{prefix}:{((AgentEventPayload)args[0]!).Agent.Id.Value}");
        return null;
    }

    /// <summary>记一句话（"本该跑/不该跑"的标记，与载荷无关）。</summary>
    private static object? Add(List<string> into, string text)
    {
        into.Add(text);
        return null;
    }

    /// <summary>那个代理现在还是不是表里**那一个**。</summary>
    private static string Live(AgentRegistry service, IAgent agent) =>
        ReferenceEquals(service.Get(agent.Id), agent) ? "true" : "false";

    /// <summary>一个真的会挂住的创建监听器：等 <paramref name="gate"/>，然后记账。</summary>
    private static async Task<object?> HoldAsync(Task gate, List<string> order)
    {
        await gate;
        order.Add("first:end");
        return null;
    }

    /// <summary>登记完成的观测点（上游的 <c>ready</c>）。</summary>
    private static async Task MarkReadyAsync(Task settled, List<string> order)
    {
        await settled;
        order.Add("ready");
    }

    /// <summary>装好的一个注册表 fiber。</summary>
    private sealed record Harness(Context Ctx, AgentRegistry Service, Fiber Fiber);

    private static async Task<Harness> StartAsync()
    {
        var ctx = new Context();
        var fiber = ctx.Plugin(AgentRegistry.Plugin);
        await fiber.AwaitAsync();
        var service = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));
        return new Harness(ctx, service, fiber);
    }

    /// <summary>开一个真插件 fiber，返回它的上下文（"访问 <c>agents</c> 的那一层"）。</summary>
    /// <remarks>
    /// <b>必须是真 fiber。</b> 上游那些用例靠 <c>ctx.plugin(...)</c> 造"调用方那一层"，
    /// 因为 cordis 的 <c>this.ctx</c> 会重绑到它；本仓显式收 <c>caller</c>，
    /// 于是这条夹具就是那个 <c>caller</c> 的来源——换成根上下文就等于不判归属。
    /// </remarks>
    private static async Task<(Fiber Fiber, Context Inner)> StartChildAsync(Context ctx)
    {
        Context? inner = null;
        var fiber = ctx.Plugin(new Plugin(
            (child, _) =>
            {
                inner = child;
                return Effect.None.Instance;
            },
            "agent-registry-tests.caller"));
        await fiber.AwaitAsync();
        return (fiber, Assert.IsType<Context>(inner));
    }

    /// <summary>让"挂住"变成一条失败的断言，而不是等到 xunit 的整轮超时。</summary>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, winner);
        await task;
    }

    /// <summary>只记调用的工厂替身（上游 <c>stubFactory()</c>）。</summary>
    private sealed class StubFactory : AgentFactory
    {
        public List<(Context OwnerCtx, CreateAgentOptions Options)> Creates { get; } = [];

        public List<(Context OwnerCtx, ResumeAgentOptions Options)> Resumes { get; } = [];

        public Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options)
        {
            Creates.Add((ownerCtx, options));
            return Task.FromResult(new AgentHandle(
                new TestAgent(options.SessionId.Value),
                () => Task.CompletedTask));
        }

        public Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options)
        {
            Resumes.Add((ownerCtx, options));
            return Task.FromResult(new AgentHandle(
                new TestAgent(options.ResumeSessionId.Value),
                () => Task.CompletedTask));
        }
    }
}
