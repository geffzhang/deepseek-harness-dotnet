namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Json;
using Dsh.Session.Persistence;
using Dsh.Session.Persistence.Jsonl;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 早期工厂：身份从哪来、重复身份怎么办、失败之后留下什么
/// （上游 <c>resume.spec.ts</c> 的 <c>:124</c>／<c>:143</c>／<c>:152</c>／<c>:162</c>／
/// <c>:258</c>／<c>:300</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组判的是"创建这条路的<b>入口</b>形状"，不是"会话跑起来没有"。</b>
/// 上游六条全部落在 <c>ctx.agents.create</c>／<c>ctx.agents.resume</c> 的调用方视角：
/// 给什么身份、失败之后世界是什么样子。它们与 <see cref="AgentLoopFactoryTests"/>
/// （工厂本体的生命周期）不是同一件事：那一组判"进程内怎么装配"，这一组判
/// "<b>调用方看到的那份世界</b>长什么样"。
/// </para>
/// <para>
/// <b>三条真后端、两条替身，理由各不相同。</b>
/// <c>:162</c>／<c>:300</c> 要看**盘上**有没有东西 ⇒ 挂真 JSONL 后端；
/// <c>:258</c> 要让后端的 <c>create</c> 抛错 ⇒ 本仓 <see cref="SessionPersistence"/> 是
/// <b>抽象类</b>（<c>CreateAsync</c>／<c>OpenAsync</c> 都是 <c>public abstract</c>），
/// 没有 JS 那样的 <c>vi.spyOn</c> 可用 ⇒ 只能用继承抽象类的测试替身
/// （同形先例：<see cref="RollbackCloseTests"/> 的 <c>ScriptedPersistence</c>）；
/// <c>:124</c> 要让一个<b>非 Error</b> 的值从发布里冒出来 ⇒ 只能靠委托的返回值形状。
/// </para>
/// <para>
/// <b>⚠️ <c>:124</c> 在 C# 里只能落一半，这是语言级硬边界（<c>C369</c>）。</b>
/// 上游那一格是 <c>rejects.toBe(failure)</c>——断言<b>抛出的就是那个对象本身</b>
///（JS 可以 <c>throw</c> 任意值；上游用一个 <c>throwUnknown</c> 抛
/// <c>{ source: 'resume' }</c> 这个普通对象）。C# 的 <c>throw</c> 只接受 <see cref="Exception"/>
/// 派生（实测 <c>CS0266</c>：不能把 <see cref="object"/> 隐式转成 <see cref="Exception"/>）。
/// 上游这条路的形状是<b>原样透出</b>——<c>session/src</c> 的 <c>announce</c> 注释明写
/// "Synchronous throws intentionally propagate and veto publication"，
/// 只有<b>异步返回值</b>上的拒绝才被 <c>String(error)</c> 归一化记一条警告；
/// 本仓的 <see cref="SessionStore.Announce"/> 与它同形（同步抛错外溢否决发布、
/// 异步拒绝走 <c>Observe</c> 记警告）。
/// 上游的 <c>String(error)</c> 归一化只出现在<b>取消路径</b>（<c>raceAbort</c> 把
/// non-Error 的 <c>signal.reason</c> 包成 <c>new Error(..., { cause })</c>），
/// <b>不在</b>发布失败这条路上 ⇒ 本仓这里也不该归一化。
/// 本仓的等价落法是：
/// <b>用一个自定义异常承载那个 payload，并断言"异常原样透出、且异常里带着那个 payload"</b>，
/// 再补一格"调用方拿到的是<b>同一个</b>异常实例"（对应上游 <c>toBe</c> 的引用相等语义）。
/// 剩下的"能把一个裸对象抛出来"在 CLR 上<b>不可达</b>，按上游盲区记在差异账里。
/// </para>
/// <para>
/// <b>⚠️ 替身里"物化"那条规则必须与真后端一致。</b>
/// <c>create</c> 只登记、第一次成功的追加才落盘——少了这一条，上游
/// "追加失败之后 <c>open</c> 报 not found"与"setup 失败之后 <c>stat</c> 是 undefined"
/// 这两格<b>永远绿</b>（替身会把一个不存在的会话当成存在）。
/// </para>
/// </remarks>
public sealed class EarlyFactoryTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    private static SessionId Sid(string raw) => new(raw);

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 发布失败要原样透出，而且回滚之后写所有权已经放掉（上游 <c>:124</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游那两格。</b> <c>expect(ctx.agents.resume({...})).rejects.toBe(failure)</c>
    /// ＋ <c>expect(ctx.sessionPersistence.open(sessionId,'write'))</c> **成功**
    /// （"Rollback closed the write handle: write ownership is claimable again"）。
    /// 中间那两格（两个注册表都没有那个 id）在本仓同形。
    /// </para>
    /// <para>
    /// <b>⚠️ 第一格在本仓只能落一半（见类头注的 <c>C369</c>）。</b> 上游抛的是
    /// <c>{ source: 'resume' }</c> 这个<b>裸对象</b>，断言的是引用相等；
    /// CLR 抛不出裸对象 ⇒ 本仓用一个携带 payload 的异常，并断言
    /// <b>①异常原样透出（不是被包装过的）②异常里带着那个 payload
    /// ③注册表里那个 id 被摘掉了 ④写所有权还能再抢到</b>。
    /// 引用相等那一半（"就是同一个实例"）由 <c>Assert.Same</c> 保住。
    /// </para>
    /// <para>
    /// <b>为什么这格不是"随便抛一个异常"。</b> 一个把发布失败<b>包装</b>成别的异常的
    /// 实现会让调用方分不清"发布失败了"与"别的地方失败了"；一个<b>吞掉</b>它的实现
    /// 会让调用方以为创建成功。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResumePublicationFailureSurfacesTheOriginalAndReleasesTheWriteHandle()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("unknown-resume-failure-s");
        await SeedStoredSessionAsync(root.Path, sessionId);

        var stack = await MountAsync(root.Path);
        var failure = new PublicationFailure(new Dictionary<string, string> { ["source"] = "resume" });
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            throw failure;
        });

        var caught = await Assert.ThrowsAsync<PublicationFailure>(() =>
            stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
            {
                ResumeSessionId = sessionId,
                AgentOptions = Mock,
            }));

        // 上游 `rejects.toBe(failure)`：同一实例，不许被包装、不许被替换。
        Assert.Same(failure, caught);
        // ⚠️ 本仓补的那一格：payload 原样带出来（CLR 上"抛裸对象"不可达，见 C369）。
        Assert.Equal("resume", caught.Payload["source"]);

        Assert.Null(stack.Agents.Get(Sid("unknown-resume-failure")));
        Assert.Null(stack.Sessions.Get(sessionId));

        // 上游那格："Rollback closed the write handle: write ownership is claimable again."
        var reopened = await stack.Backend.OpenAsync(sessionId, SessionAccess.Write);
        Assert.Equal(SessionAccess.Write, reopened.Access);
        await reopened.CloseAsync();

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 创建用<b>调用方给的</b>会话身份与元数据，不是自己拼一个（上游 <c>:143</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游标题点名的就是那件事：</b>
    /// <c>createAgent uses the caller-supplied sessionId (not ${id}-session)</c>。
    /// 一个"按代理 id 再拼一个后缀"的实现会让调用方拿不到它自己给的那个身份——
    /// 而 ACP 桥那一层正是靠"注册表与日志共用同一个活身份"把两边对上的。
    /// </para>
    /// <para>
    /// <b>上游两格断言逐字照抄：</b>
    /// <c>expect(agent.session.id).toBe('custom-session')</c> ＋
    /// <c>expect(agent.session.header.cwd).toBe('/w')</c>。
    /// 第二格是主体：<b>调用方给的 <c>meta</c> 要落到活会话的头上</b>，
    /// 而不只是落进某个准备期的临时对象。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task CreateAgentUsesTheCallerSuppliedSessionIdAndMeta()
    {
        using var root = TempRoot.Create();
        var stack = await MountAsync(root.Path);

        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("custom-session"),
            Meta = new SessionCreationMeta { Cwd = "/w" },
            AgentOptions = Mock,
        });

        var session = Assert.IsType<ReactLoopAgent>(handle.Agent).Session;
        Assert.Equal("custom-session", session.Id.Value);
        Assert.Equal("/w", session.Header.Cwd);

        await handle.Dispose();
        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 重复身份被拒，而且不会留下一个孤儿会话（上游 <c>:152</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游三格。</b> 第二次创建 <c>rejects.toThrow(/already exists/)</c> ＋
    /// <c>expect(ctx.sessions.list()).toHaveLength(1)</c>。
    /// 第三格是重点：<b>被拒的那次不能多造一个会话出来</b>——一个"先造再查重"的实现
    /// 会留下两个会话条目（第二个没人管），而那个孤儿会话后来会撞上别的错误。
    /// </para>
    /// <para>
    /// <b>为什么这条不是 <see cref="AgentLoopFactoryTests"/> 里那条的重复。</b>
    /// 那一组判的是<b>并发</b>创建：两个调用方同时用同一个 id，只有一个赢家。
    /// 这一条判的是<b>顺序</b>创建：第一个已经活着，第二个被明确拒绝——
    /// 走的是完全不同的代码路径（没有仲裁，是注册表里已经有了一个）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task CreateAgentRejectsADuplicateIdentityWithoutOrphaningASession()
    {
        using var root = TempRoot.Create();
        var stack = await MountAsync(root.Path);
        var sessionId = Sid("sess-a");

        var first = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = sessionId,
                AgentOptions = Mock,
            }));
        Assert.Matches("already exists", error.Message);

        // 上游那格：被拒的那次没有多造一个会话。
        Assert.Single(stack.Sessions.List());
        Assert.Single(stack.Agents.List());

        await first.Dispose();
        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 建出来的代理把种子与活回合都耐久地写在自己的句柄上（上游 <c>:162</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游六格断言逐字照抄：</b>
    /// <c>expect(seqs).toEqual(seqs.map((_, index) =&gt; index))</c>、
    /// <c>expect(stored.slice(0, 2).map(e =&gt; e.type)).toEqual(['turn/start','turn/end'])</c>、
    /// <c>expect(stored[2]?.type).toBe('session/end-seed')</c>、
    /// <c>expect(turnStarts.map(...)).toEqual([1, 2])</c>、
    /// <c>expect(stored.some(e =&gt; e.type === 'turn/end' &amp;&amp; e.data.turn === 2)).toBe(true)</c>、
    /// <c>expect(JSON.stringify(stored)).toContain('stored')</c>。
    /// </para>
    /// <para>
    /// <b>为什么必须挂真后端。</b> 最后一格判的是"模型说过的话真的落到盘上了"——
    /// 内存替身自己攒一份事件列表就能绿，而那恰恰是上游要排除的
    /// （上游那个后端是 <c>JsonlSessionPersistence</c>，真文件）。
    /// </para>
    /// <para>
    /// <b>第三格（<c>session/end-seed</c>）是主体。</b> 种子是"构造期播种"，
    /// 它**不**经 <c>session/event</c> 重新发出来 ⇒ 它由发布提交点上的
    /// <c>appendUnstoredSuffix</c> 补写。一个不补的实现会让盘上少了那条边界标记，
    /// 于是后来的恢复分不清"种子到哪结束"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle()
    {
        using var root = TempRoot.Create();
        var stack = await MountAsync(root.Path);
        var sessionId = Sid("durable-create");

        var seed = new List<SessionEvent>
        {
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
        };

        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            Seed = seed,
            Meta = new SessionCreationMeta { Cwd = "/w" },
            AgentOptions = Mock,
        });

        // 等空闲要"先挂监听器再入队"（§248）：Followup 异步起驱动器，
        // 先入队再等会看见一个"尚未起驱"的已完成任务。
        var idle = ArmIdle(stack.Ctx, handle.Agent);
        handle.Agent.Followup(Messages.CreateUserMessage([new TextBlock("q")]));
        await idle;

        await handle.Dispose();

        var stored = await ReadStoredAsync(stack, sessionId);

        // 上游第一格：序号连续、没有空洞。
        Assert.Equal(
            Enumerable.Range(0, stored.Count).Select(index => (long)index).ToArray(),
            stored.Select(entry => entry.Seq.Value).ToArray());

        // 上游第二、三格：构造期的种子在前，边界标记第三。
        Assert.Equal<IEnumerable<string>>(
            ["turn/start", "turn/end"],
            stored.Take(2).Select(entry => entry.Type));
        Assert.Equal("session/end-seed", stored[2].Type);

        // 上游第四、五格：回合号从 1 走到 2，第二个回合有收尾。
        var turnStarts = stored
            .Where(entry => entry is TurnStartEvent)
            .Select(entry => ((TurnStartEvent)entry).Turn)
            .ToArray();
        Assert.Equal([1L, 2L], turnStarts);
        Assert.Contains(stored, entry => entry is TurnEndEvent { Turn: 2 });

        // 上游第六格：模型说过的话真的落到盘上了。
        // ⚠️ 本仓补的这一格回到**物理字节**：上游那格是 `JSON.stringify(stored)`，
        // 本仓没有同一个等价物 ⇒ 直接回物理文件（更贴近"真的落盘了"这件事本身）。
        var logs = Directory.GetFiles(root.Path, "*.jsonl", SearchOption.AllDirectories);
        Assert.Single(logs);
        var physical = await File.ReadAllTextAsync(logs[0]);
        Assert.Contains("stored", physical, StringComparison.Ordinal);

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 存储层的创建失败要把那个新身份整个回滚掉（上游 <c>:258</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游四格。</b> <c>rejects.toThrow('backend create failed')</c> ＋两个注册表都没有那个 id
    /// ＋<b>"The identity was fully released: the same id creates cleanly afterwards"</b>。
    /// 最后一格是主体：一个把身份半放掉（注册表摘了但别的地方还占着）的实现
    /// 会让<b>同一个 id 再也建不出来</b>——而这个 id 往往是调用方刚拿到手的。
    /// </para>
    /// <para>
    /// <b>故障注入怎么做。</b> 上游是 <c>vi.spyOn(ctx.sessionPersistence,'create')</c>；
    /// 本仓 <see cref="SessionPersistence"/> 是抽象类 ⇒ 用继承它的替身，
    /// 在 <c>CreateAsync</c> 里按开关抛错（同形先例见 <see cref="RollbackCloseTests"/>）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AStoredSessionCreateFailureRollsTheFreshIdentityBack()
    {
        var stack = await StartAsync("backend create failed");
        var sessionId = Sid("create-backend-fail");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = sessionId,
                AgentOptions = Mock,
            }));
        Assert.Equal("backend create failed", error.Message);

        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        // 上游那格：身份整个放掉了，同一个 id 之后能再建。
        var retry = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });
        await retry.Dispose();

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 发布之前的装配失败不留盘上残留，那个 id 还能再建（上游 <c>:300</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游三格。</b> <c>rejects.toThrow('setup refused')</c> ＋
    /// <c>expect(ctx.sessionPersistence.stat(sessionId)).resolves.toBeUndefined()</c> ＋
    /// <b>同一个 id 带 seed 再建成功、<c>stat</c> 有定义</b>。
    /// </para>
    /// <para>
    /// <b>第二格是主体，而且它判的是"种子存到哪儿"。</b>
    /// 上游注释点了名：<b>"The seed is stored only at the publication commit point"</b>——
    /// 装配失败时那次尝试<b>什么都没物化</b>，所以盘上那个 id 根本不存在。
    /// 一个"创建时就先把种子写下去"的实现会让这一格红（<c>stat</c> 有定义了），
    /// 而它的危害是：一个从没发布过的会话在盘上留下了记录。
    /// </para>
    /// <para>
    /// <b>这一条挂真后端。</b> <c>stat</c> 的"存在／不存在"是<b>物理</b>事实
    /// （真后端查的是磁盘上的日志），替身自己说了算 ⇒ 挂真后端才有意义。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ASetupFailureBeforePublicationLeavesNoStoredResidueAndTheIdCreatesAgain()
    {
        using var root = TempRoot.Create();
        var stack = await MountAsync(root.Path);
        var sessionId = Sid("setup-fail-no-residue");

        var seed = new List<SessionEvent>
        {
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = sessionId,
                Seed = seed,
                AgentOptions = Mock,
                Setup = (_, _) =>
                {
                    throw new InvalidOperationException("setup refused");
                },            }));
        Assert.Equal("setup refused", error.Message);

        // 上游那格：盘上什么都没有。
        Assert.Null(await stack.Backend.StatAsync(sessionId));

        // 上游第三格：同一个 id 带 seed 再建成功，而且这次它真的在盘上了。
        var retry = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            Seed = seed,
            AgentOptions = Mock,
        });
        Assert.NotNull(await stack.Backend.StatAsync(sessionId));

        await retry.Dispose();
        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>等价于上游 <c>seedStoredSession</c>：经持久化接缝写两条存量事件，然后关句柄。</summary>
    private static async Task SeedStoredSessionAsync(string root, SessionId id)
    {
        var stack = await MountAsync(root);
        var session = stack.Sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync(
        [
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
        ]);
        await handle.CloseAsync();

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>等价于上游 <c>readStoredEvents</c>：用一个读句柄读回物理校验过的日志。</summary>
    private static async Task<IReadOnlyList<SessionEvent>> ReadStoredAsync(Stack stack, SessionId id)
    {
        var read = await stack.Backend.OpenAsync(id, SessionAccess.Read);
        var result = await read.ReadAsync();
        await read.CloseAsync();
        return result.Events;
    }

    /// <summary>先挂监听器再入队，等代理回到空闲（上游 <c>waitForIdle</c> 的订阅顺序）。</summary>
    private static Task ArmIdle(Context ctx, IAgent agent)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ctx.On(AgentEventNames.Status, args =>
        {
            var payload = (AgentStatusPayload)args[0]!;
            if (ReferenceEquals(payload.Agent, agent) && payload.Status == AgentStatus.Idle)
            {
                idle.TrySetResult();
            }

            return null;
        });
        return Promptly(idle.Task);
    }

    /// <summary>有界等待：挂住的判据在整份报数里长得像超时（§213）。</summary>
    private static async Task Promptly(Task task)
    {
        await (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)))).ConfigureAwait(false);
        await task;
    }

    /// <summary>装好的栈；后端是<b>真</b> JSONL 服务，不是替身。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        SessionPersistence Backend);

    /// <summary>按上游 <c>mountPersistentHarness</c> 的顺序装一整套服务；<paramref name="root"/> 决定盘在哪。</summary>
    private static async Task<Stack> MountAsync(string root)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new TextAdapter("stored"));

        // 后端装在 loop 之前：拆 root 时先排干活代理，写句柄还开着（上游顶部注释）。
        var backend = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(root), new CatalogFormat());
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = [] },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        return new Stack(ctx, loop, sessions, agents, backend);
    }

    /// <summary>装好的栈，但持久化后端是一个<b>会失败的替身</b>（上游 <c>:258</c>）。</summary>
    private static async Task<Stack> StartAsync(string createFailureMessage)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        // 替身自己注册成 `sessionPersistence`（构造即 Provide），所以要在 ctx 之后建。
        var backend = new FailingCreatePersistence(ctx, createFailureMessage);

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new TextAdapter("ok"));
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = [] },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        return new Stack(ctx, loop, sessions, agents, backend);
    }

    /// <summary>
    /// 创建时失败的持久化替身：把上游 <c>vi.spyOn(ctx.sessionPersistence,'create')</c> 那一步
    /// 换成本仓能表达的形式（抽象类没有可替换点，<c>C370</c>）。
    /// </summary>
    /// <remarks>
    /// <b>只失败一次。</b> 上游那格是 <c>mockRejectedValueOnce</c> —— 它把"后端创建失败"
    /// 这件事<b>只注入一次</b>，于是后面那次"同一个 id 再建成功"真的能走通。
    /// 替身若每次都失败，那次重试就永远建不出来，判据变成死断言。
    /// </remarks>
    private sealed class FailingCreatePersistence : SessionPersistence
    {
        private readonly string _message;
        private bool _failed;

        public FailingCreatePersistence(Context ctx, string message)
            : base(ctx)
        {
            _message = message;
        }

        /// <inheritdoc />
        public override Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default)
        {
            if (!_failed)
            {
                _failed = true;
                throw new InvalidOperationException(_message);
            }

            // 失败过一次之后，后续创建走一条"成功但什么都不记"的最小实现：
            // 这一格只判"身份放掉了、同一 id 能再建"，不判存储内容。
            return Task.FromResult<ISessionHandle>(new MinimalHandle(header.Id));
        }

        /// <inheritdoc />
        public override Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default) =>
            throw new SessionPersistenceNotFoundException(id);

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<SessionPersistenceSnapshot?>(null);

        /// <inheritdoc />
        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionPersistenceSnapshot>>([]);
    }

    /// <summary>
    /// 替身成功那次给的最小写句柄：这一格只判"身份放掉了、同一 id 能再建"，
    /// 不判存储内容 ⇒ 追加与读都是空操作。
    /// </summary>
    private sealed class MinimalHandle : ISessionHandle
    {
        public MinimalHandle(SessionId id)
        {
            Id = id;
            Header = new SessionHeader
            {
                Id = id,
                CreatedAt = 1_700_000_000_000,
                Cwd = "/w",
                IsSeeded = false,
            };
        }

        /// <inheritdoc />
        public SessionId Id { get; }

        /// <inheritdoc />
        public SessionHeader Header { get; }

        /// <inheritdoc />
        public SessionLogOffset InheritedEventCount { get; } = new(0);

        /// <inheritdoc />
        public SessionAccess Access => SessionAccess.Write;

        /// <inheritdoc />
        public Task<SessionHandleReadResult> ReadAsync(
            long offset = 0,
            long? length = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SessionHandleReadResult(SessionSeedEventState.Detached, []));

        /// <inheritdoc />
        public Task AppendAsync(IReadOnlyList<SessionEvent> events, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        /// <inheritdoc />
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task CloseAsync() => Task.CompletedTask;

        /// <inheritdoc />
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// 发布失败时抛出的异常，携带上游那个裸对象的 payload
    /// （上游 <c>{ source: 'resume' }</c>）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要有它。</b> CLR 抛不出裸对象（<c>CS0266</c>），
    /// 而上游那一格要的正是"原样透出" ⇒ 用一个携带 payload 的异常把那条语义保住。
    /// </remarks>
    private sealed class PublicationFailure : Exception
    {
        public PublicationFailure(IReadOnlyDictionary<string, string> payload)
            : base("session publication failed")
        {
            Payload = payload;
        }

        /// <summary>上游那个裸对象的等价物。</summary>
        public IReadOnlyDictionary<string, string> Payload { get; }
    }

    /// <summary>立刻说一句话然后正常收尾的假适配器。</summary>
    private sealed class TextAdapter(string reply) : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new TextDeltaChunk(0, reply);
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    /// <summary>一条用例一个目录（上游 <c>mkdtemp</c> ＋ <c>afterEach</c> 的合体）。</summary>
    private sealed class TempRoot : IDisposable
    {
        private TempRoot(string path) => Path = path;

        /// <summary>目录的绝对路径。</summary>
        public string Path { get; }

        /// <summary>建一个临时目录。</summary>
        /// <returns>句柄。</returns>
        public static TempRoot Create()
        {
            var path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "dsh-early-factory-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return new TempRoot(path);
        }

        /// <summary>删掉整个目录；清理失败不算用例失败。</summary>
        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// 把真实格式目录接到后端上（<c>C367</c>）。与
    /// <c>Dsh.Session.Persistence.Jsonl.Tests/CatalogGenerationFormatAdapter</c> 同形。
    /// </summary>
    private sealed class CatalogFormat : IJsonlGenerationFormatAdapter
    {
        /// <inheritdoc />
        public int CurrentVersion { get; } = (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;

        /// <inheritdoc />
        public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
            ChildrenCatalog.Create([]).CreateRestore(
                header,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Recoverable, SessionFormatValidation.Transformed));

        /// <inheritdoc />
        public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);

        /// <inheritdoc />
        public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event);
    }
}
