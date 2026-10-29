namespace Dsh.Session.Projection.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Schema;

/// <summary>
/// `Dsh.Session.Projection` 的活驱动半边（上游 <c>registry.spec.ts</c> 的 <c>describe('SessionProjectionRegistry drive')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 29 个 <c>it</c>（一个 <c>describe</c>），B3.1i 吃 22 个、落成这里的 26 条用例。</b>
/// 多出来的 4 条是本仓自己补的判据（通知路径也要校验视图、快照的键子集、
/// <c>cachedSnapshot</c> 只读已物化的 cell、监听器的 disposer）——上游那 4 件事没有独立用例，
/// 而它们各自有一条能静默错的路径。剩 7 条：<b>6 条</b>持久化读阶梯
/// （<c>viewCheckpoint</c> / <c>restore</c> / <c>hydrate</c>）⇒ 本片后半（`B3.1j`），
/// <b>1 条</b> generator effect（<c>yield</c> 出来的 disposer 在 composite 里继续活着）⇒ `B3.1i2`。
/// </para>
/// <para>
/// <b>上游用 <c>test/mark</c> 当整值事件，本仓用 <c>turn/start</c> 的 <c>Turn</c>。</b>
/// 本仓的事件词表是闭类型（62 种 <c>Kind</c>，`C110`），加不进第三方的测试事件。
/// 换成的这一对（`turn/start` 当整值、`step/start` 当无关事件）保留了被观察的那两件事：
/// 整值单元"最后一条赢"、无关事件"返回同一个引用"。
/// </para>
/// </remarks>
public sealed class SessionProjectionRegistryTests
{
    // ---- 驱动与快照 ---------------------------------------------------------

    /// <summary>注册的单元会在每条已提交事件上推进，快照给出当前值与水位。</summary>
    [Fact]
    public async Task DrivesARegisteredUnitOverCommittedEventsAndSnapshotsTheCurrentValue()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());

        Harness.Mark(rig.Session, 1);
        Harness.Mark(rig.Session, 2);

        var snapshot = rig.Projections.Snapshot(rig.Session);
        Assert.Equal("""{"marks":["2"]}""", Harness.Text(snapshot.Values["test/marks"]));
        Assert.Equal(rig.Session.Seq.Value - 1, snapshot.AsOfSeq);
    }

    /// <summary>单元在事件流过之后才注册：cell 惰性折整份日志，之后照常走活驱动。</summary>
    /// <remarks>
    /// <b>这条判据分两半，缺一半就漏掉一种错法。</b> 前半（注册前的事件被折进来）能抓住
    /// "惰性建立时只看新事件"；后半（惰性建好之后继续推进）能抓住"惰性建立之后
    /// <c>observedSeq</c> 没设对、下一次驱动把旧事件重放一遍"。两半都在同一个用例里，
    /// 因为它们是同一条路径的前后两段。
    /// </remarks>
    [Fact]
    public async Task BuildsTheCellLazilyFromTheFullLogForAUnitRegisteredAfterEventsFlowed()
    {
        var rig = await Harness.StartAsync();
        Harness.Mark(rig.Session, 10);

        rig.Projections.Register(new WholeValueUnit());

        Assert.Equal("""{"marks":["10"]}""", Harness.Text(rig.Projections.Snapshot(rig.Session).Values["test/marks"]));

        Harness.Mark(rig.Session, 11);
        Assert.Equal("""{"marks":["11"]}""", Harness.Text(rig.Projections.Snapshot(rig.Session).Values["test/marks"]));
    }

    /// <summary>空日志：值是 <c>init</c> 派生的，水位是 <c>-1</c>。</summary>
    /// <remarks>
    /// <b><c>-1</c> 不是"没有值"，是"最后一条事件的序号"在空日志上的取值。</b>
    /// 写成 <c>0</c> 会让第一帧和"只有一条事件"的帧一模一样，而两者的语义差别是
    /// "什么也没有"与"有一条"。上游专门为这一格写了一条用例。
    /// </remarks>
    [Fact]
    public async Task ServesInitDerivedStateAndAsOfSeqMinusOneForAnEmptyLog()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());

        var snapshot = rig.Projections.Snapshot(rig.Session);

        Assert.Equal(-1, snapshot.AsOfSeq);
        Assert.Equal("""{"marks":[]}""", Harness.Text(snapshot.Values["test/marks"]));
    }

    /// <summary>精确的 fork 继承切口会喂进 <c>init</c>（活驱动、<c>restore</c>、<c>hydrate</c> 三条路）。</summary>
    /// <remarks>
    /// <b>三条路各走一次，是因为它们是三处独立的 <c>Init</c> 调用点。</b>
    /// 活驱动在 <c>BuildCell</c> 里给、<c>Restore</c> 在"行不可用"那一支给、<c>Hydrate</c> 走的是
    /// <c>Restore</c> 那条（自己不调 <c>init</c>）——但只要有人把 <c>Hydrate</c> 改成"从零折"，
    /// 第三格就会露出来。少了后两条，这个参数被读错只会在"重启之后投影少了一段"里出现。
    /// </remarks>
    [Fact]
    public async Task SuppliesTheExactInheritedCutToLiveRestoredAndHydratedProjectionInitialization()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new InheritedCutUnit());

        var inherited = new SessionEvent[]
        {
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new StepStartEvent(1, 1) { Seq = new SessionSeq(1), Time = 2 },
        };
        var session = rig.Store.Create(
            id: new SessionId("projection-cut"),
            options: new CreateSessionOptions
            {
                Seed = inherited,
                InheritedEventCount = new SessionLogOffset(inherited.Length),
                Meta = new SessionCreationMeta { IsSeeded = true },
            });

        // ① 活驱动：cell 是惰性折出来的。
        Assert.True(rig.Projections.TryGetState(session, "test/cut", out var state));
        Assert.Equal(inherited.Length, state!.GetValue<long>());

        // ② 冷读：空检查点 + 整份日志，继承切口必须原样传下去。
        var restored = rig.Projections.Restore(
            ProjectionCheckpoint.Empty,
            inherited,
            new SessionLogOffset(0),
            session.Header,
            session.InheritedEventCount);
        Assert.Equal(inherited.Length, restored.Checkpoint.Row("test/cut")!.Value!.GetValue<long>());

        // ③ 装载：一个准备好的会话（不是存储公告出来的），装完再读。
        var prepared = Session.Create(
            new SessionId("projection-cut-prepared"),
            inherited,
            session.Header with { Id = new SessionId("projection-cut-prepared") },
            session.InheritedEventCount);
        Assert.Equal(1L, rig.Projections.Hydrate(
            prepared, ProjectionCheckpoint.Empty, inherited, new SessionLogOffset(0)).AsOfSeq);
        Assert.True(rig.Projections.TryGetState(prepared, "test/cut", out var hydrated));
        Assert.Equal(inherited.Length, hydrated!.GetValue<long>());
    }

    /// <summary>同一个单元在两个会话上各有各的水位（cell 是与会话一一对应的）。</summary>
    /// <remarks>
    /// <b>这一条防的是"把水位记在单元上"。</b> 一个单元服务所有会话，若是单元级水位，
    /// 第二个会话的第一条事件会被判成"已经过过了"而整条丢掉——症状是"某个会话的投影少了一条"，
    /// 而单会话用例全绿。
    /// </remarks>
    [Fact]
    public async Task DrivesIndependentlyPerSession()
    {
        var rig = await Harness.StartAsync();
        var other = rig.Store.Create();
        rig.Projections.Register(new WholeValueUnit());

        Harness.Mark(rig.Session, 1);
        Harness.Mark(other, 2);

        Assert.Equal("""{"marks":["1"]}""", Harness.Text(rig.Projections.Snapshot(rig.Session).Values["test/marks"]));
        Assert.Equal("""{"marks":["2"]}""", Harness.Text(rig.Projections.Snapshot(other).Values["test/marks"]));
    }

    // ---- 变化通知 -----------------------------------------------------------

    /// <summary>通知带校验过的视图与造成变化的序号；不关心的事件不通知。</summary>
    [Fact]
    public async Task NotifiesOnChangedWithTheValidatedViewAndTheCausingSeqAndSkipsSameReferenceApplies()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());

        var seen = new List<(string Key, string? Value, long Seq, SessionId SessionId)>();
        rig.Projections.OnChanged((session, key, value, seq) =>
            seen.Add((key, Harness.Text(value), seq.Value, session.Id)));

        var caused = Harness.Mark(rig.Session, 1);

        // 无关事件：apply 返回同一个引用 ⇒ 一条通知都没有。
        Harness.Step(rig.Session, 1);

        var single = Assert.Single(seen);
        Assert.Equal("test/marks", single.Key);
        Assert.Equal("""{"marks":["1"]}""", single.Value);
        Assert.Equal(caused.Seq.Value, single.Seq);
        Assert.Equal(rig.Session.Id, single.SessionId);
    }

    /// <summary>没有监听器时一次视图都不算。</summary>
    /// <remarks>
    /// <b>这不是优化，是契约的一部分。</b> 视图可能是昂贵的派生（投影整段对话、算摘要），
    /// 而"没人在看"在客户端断开时是常态。判据必须落在 <b>view 的调用次数</b>上：
    /// 只看"通知没发出去"是判不住的——算了不发也满足那一条。
    /// </remarks>
    [Fact]
    public async Task DoesNotComputeAViewWhileNoChangeListenerExists()
    {
        var rig = await Harness.StartAsync();
        var unit = new StableViewUnit();
        rig.Projections.Register(unit);

        Harness.Step(rig.Session, 1);
        Harness.Step(rig.Session, 2);

        Assert.True(rig.Projections.TryGetState(rig.Session, "test/stable-view", out var state));
        Assert.Equal(2, state!.AsObject()["revision"]!.GetValue<long>());
        Assert.Equal(0, unit.ViewCalls);
    }

    /// <summary>第一份观察到的视图会发出去，之后同引用的视图被压掉。</summary>
    [Fact]
    public async Task PublishesTheFirstObservedViewAndSuppressesLaterSameReferenceViews()
    {
        var rig = await Harness.StartAsync();
        var unit = new StableViewUnit();
        rig.Projections.Register(unit);

        var seen = new List<string?>();
        rig.Projections.OnChanged((_, key, value, _) =>
        {
            if (key == "test/stable-view")
            {
                seen.Add(Harness.Text(value));
            }
        });

        Harness.Step(rig.Session, 1);
        Harness.Step(rig.Session, 2);

        Assert.Equal(["""{"marks":[]}"""], seen);
        Assert.Equal(2, unit.ViewCalls);

        // 换值的事件（上游 `test/mark`）⇒ 视图是另一个实例 ⇒ 一条新通知。
        Harness.Mark(rig.Session, 3);
        Assert.Equal(["""{"marks":[]}""", """{"marks":["3"]}"""], seen);
        Assert.Equal(3, unit.ViewCalls);
    }

    /// <summary>监听器断开期间发生的变化，会在下一个监听器接上后发出第一份视图。</summary>
    /// <remarks>
    /// <b>"上一份可比视图"必须跟着状态一起轮转。</b> 变化的瞬间要把当前格提到上一格、
    /// 把当前格清空；否则监听器接上之后算出来的视图会和一条**过期的**上一格比较，
    /// 于是本该发出的通知被压掉（或者反过来，发出一条"变化"其实没变）。
    /// </remarks>
    [Fact]
    public async Task PublishesTheFirstViewAfterAnUnobservedStateChange()
    {
        var rig = await Harness.StartAsync();
        var unit = new StableViewUnit();
        rig.Projections.Register(unit);

        var first = new List<string?>();
        var stop = rig.Projections.OnChanged((_, key, value, _) =>
        {
            if (key == "test/stable-view")
            {
                first.Add(Harness.Text(value));
            }
        });

        Harness.Step(rig.Session, 1);
        stop();
        Harness.Step(rig.Session, 2);
        Assert.Equal(1, unit.ViewCalls);

        var resumed = new List<string?>();
        rig.Projections.OnChanged((_, key, value, _) =>
        {
            if (key == "test/stable-view")
            {
                resumed.Add(Harness.Text(value));
            }
        });
        Harness.Step(rig.Session, 3);

        Assert.Equal(["""{"marks":[]}"""], first);
        Assert.Equal(["""{"marks":[]}"""], resumed);
        Assert.Equal(2, unit.ViewCalls);
    }

    /// <summary>四状态身份序列的穷举：960 个场景，与上游的期望值逐位一致。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条用例是这一片最容易被"简化"掉的一条，也是最不该简化的一条。</b>
    /// 上游把"状态序列 × 视图身份序列 × 初始基线是否已知 × 三段监听器开关"枚举了 960 种，
    /// 期望值在循环里**按同一套规则重算一遍**再比对。它抓的是"视图缓冲轮转"这一类错误：
    /// 少轮转一次、多留一格、把"没算"当成"没变"，每一种都只在某些序列上红。
    /// </para>
    /// <para>
    /// <b>本仓的构造差异。</b> 上游用"状态对象身份 → 视图实例"的弱表；本仓状态是
    /// <see cref="JsonNode"/>，节点身份天然可比，但"两个不同状态共用同一个视图实例"这件事
    /// 需要显式表达 ⇒ 状态里带一个 <c>index</c> 字段，视图用下标去取同一个实例。
    /// 要对齐的是<b>身份序列</b>，不是"怎么造出身份"。
    /// </para>
    /// <para>
    /// <c>checked == 960</c> 这一格同时是自检：枚举生成器写错（少一种受限增长串）时条数先变，
    /// 而不是让 960 个场景悄悄少跑几个、然后"零不一致"通过。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task MatchesEveryFourStateIdentitySequenceAcrossListenerGapsAndRawViewIdentities()
    {
        var stateSequences = new int[][]
        {
            [0, 0, 0, 0],
            [0, 0, 0, 1],
            [0, 0, 1, 0],
            [0, 0, 1, 1],
            [0, 0, 1, 2],
            [0, 1, 0, 0],
            [0, 1, 0, 1],
            [0, 1, 0, 2],
            [0, 1, 1, 0],
            [0, 1, 1, 1],
            [0, 1, 1, 2],
            [0, 1, 2, 0],
            [0, 1, 2, 1],
            [0, 1, 2, 2],
            [0, 1, 2, 3],
        };

        var rig = await Harness.StartAsync();
        var matrix = new MatrixUnit();
        rig.Projections.Register(matrix);

        var failures = new List<string>();
        var mismatchCount = 0;
        var checkedScenarios = 0;

        foreach (var stateSequence in stateSequences)
        {
            var stateCount = stateSequence.Max() + 1;
            foreach (var viewSequence in IdentitySequences(stateCount))
            {
                foreach (var baselineKnown in new[] { false, true })
                {
                    for (var listenerMask = 0; listenerMask < 8; listenerMask++)
                    {
                        var scenario = checkedScenarios.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        checkedScenarios += 1;

                        // 每个状态一个节点，每个视图身份一个实例（同一身份的多个状态共用一个实例）。
                        matrix.Reset(stateSequence, viewSequence);

                        var session = rig.Store.Create();
                        var notifications = new List<long>();
                        Action? stop = null;
                        void SetListening(bool listening)
                        {
                            if (listening && stop is null)
                            {
                                stop = rig.Projections.OnChanged((changed, key, _, seq) =>
                                {
                                    if (ReferenceEquals(changed, session) && key == MatrixUnit.MatrixKey)
                                    {
                                        notifications.Add(seq.Value);
                                    }
                                });
                            }
                            else if (!listening && stop is not null)
                            {
                                stop();
                                stop = null;
                            }
                        }

                        SetListening(baselineKnown);
                        Harness.Mark(session, matrix.Token(scenario, 0));
                        matrix.ClearCalls();
                        notifications.Clear();

                        var expectedViews = new List<int>();
                        var expectedNotifications = new List<long>();
                        int? comparable = baselineKnown
                            ? viewSequence[stateSequence[0]]
                            : null;
                        for (var index = 1; index < stateSequence.Length; index++)
                        {
                            var listening = (listenerMask & (1 << (index - 1))) != 0;
                            SetListening(listening);
                            var changed = stateSequence[index] != stateSequence[index - 1];
                            if (changed)
                            {
                                if (listening)
                                {
                                    var current = viewSequence[stateSequence[index]];
                                    expectedViews.Add(current);
                                    if (comparable is null || comparable.Value != current)
                                    {
                                        expectedNotifications.Add(index);
                                    }

                                    comparable = current;
                                }
                                else
                                {
                                    comparable = null;
                                }
                            }

                            Harness.Mark(session, matrix.Token(scenario, index));
                        }

                        SetListening(false);

                        if (!matrix.ViewCalls.SequenceEqual(expectedViews)
                            || !notifications.SequenceEqual(expectedNotifications))
                        {
                            mismatchCount += 1;
                            if (failures.Count < 5)
                            {
                                failures.Add(
                                    $"state [{string.Join(',', stateSequence)}] view [{string.Join(',', viewSequence)}] " +
                                    $"baseline {(baselineKnown ? "known" : "unknown")} listeners {listenerMask}: " +
                                    $"views [{string.Join(',', matrix.ViewCalls)}] expected [{string.Join(',', expectedViews)}], " +
                                    $"notifications [{string.Join(',', notifications)}] expected [{string.Join(',', expectedNotifications)}]");
                            }
                        }

                        matrix.ClearCalls();
                    }
                }
            }
        }

        Assert.Equal(960, checkedScenarios);
        Assert.Equal(0, mismatchCount);
        Assert.Empty(failures);
    }

    // ---- 注册生命周期 -------------------------------------------------------

    /// <summary>同一个键的两个注册者共享一个单元。</summary>
    [Fact]
    public async Task SharesOneUnitBetweenRegistrantsOfTheSameKey()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new WholeValueUnit());

        Harness.Mark(rig.Session, 1);

        Assert.Equal("""{"marks":["1"]}""", Harness.Text(rig.Projections.Snapshot(rig.Session).Values["test/marks"]));
    }

    /// <summary>共享的单元活到最后一个注册者释放为止。</summary>
    /// <remarks>
    /// <b>这条判据防的是"第一个注册者独占 disposer"。</b> 一个 agent preset 里同一个工具包
    /// 会被挂 N 次，于是 N 个会话在同一个键上各注册一次；没有引用计数的话，
    /// 第一个会话结束就把投影从**别的**会话上摘掉了——症状是"另一个会话突然读不到这个键"，
    /// 而且只在多会话时出现。
    /// </remarks>
    [Fact]
    public async Task KeepsTheUnitUntilTheLastRegistrantReleasesIt()
    {
        var rig = await Harness.StartAsync();
        var first = rig.Projections.Register(new WholeValueUnit());
        var second = rig.Projections.Register(new WholeValueUnit());

        first();
        Assert.True(rig.Projections.TryGetState(rig.Session, "test/marks", out _));

        second();
        Assert.False(rig.Projections.TryGetState(rig.Session, "test/marks", out _));
    }

    /// <summary>同一个键不许按另一个 <c>stateVersion</c> 共享。</summary>
    /// <remarks>
    /// <b>两个版本的折叠语义不同，共享同一个 cell 会让值变成两种语义的混合物。</b>
    /// 上游的报错文案点名了两个版本号，本仓照抄那个形状——排障的人拿到这句话就能定位到
    /// "哪个包的哪个单元与另一个包撞了键"。
    /// </remarks>
    [Fact]
    public async Task RefusesToShareAKeyAcrossAStateVersionChange()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());

        var error = Assert.Throws<InvalidOperationException>(
            () => rig.Projections.Register(new VersionTwoUnit()));

        Assert.Equal(
            "session projection key \"test/marks\" is already registered at stateVersion 1; " +
            "refusing to share it with stateVersion 2",
            error.Message);
    }

    /// <summary>负的 <c>stateVersion</c> 在注册时就被拒（连 effect 都不建）。</summary>
    [Fact]
    public async Task RejectsANegativeStateVersionAtRegisterTime()
    {
        var rig = await Harness.StartAsync();

        var error = Assert.Throws<InvalidOperationException>(
            () => rig.Projections.Register(new NegativeVersionUnit()));

        Assert.Equal("session projection \"test/negative\" stateVersion must be a non-negative integer, got -1", error.Message);
        Assert.False(rig.Projections.TryGetState(rig.Session, "test/negative", out _));
    }

    /// <summary>disposer 摘掉键连同它的 cell，并且这个键可以再注册回来。</summary>
    /// <remarks>
    /// <b>"可以再注册回来"是这一条的后半句。</b> 只判"摘掉了"会放过一种错法：把单元格清空
    /// 却留着注册项（或留着旧 cell 的水位），于是再注册时新单元拿到一个旧水位、
    /// 从中间开始折。
    /// </remarks>
    [Fact]
    public async Task RegisterDisposerRemovesTheKeyWithItsCellsAndFreesItForReregistration()
    {
        var rig = await Harness.StartAsync();
        var dispose = rig.Projections.Register(new WholeValueUnit());
        Harness.Mark(rig.Session, 1);

        dispose();

        Assert.False(rig.Projections.TryGetState(rig.Session, "test/marks", out _));
        Assert.Empty(rig.Projections.Snapshot(rig.Session).Values);

        rig.Projections.Register(new WholeValueUnit());
        Assert.Equal("""{"marks":["1"]}""", Harness.Text(rig.Projections.Snapshot(rig.Session).Values["test/marks"]));
    }

    /// <summary>注册与订阅跟着"递进来的那条 fiber"走：它一卸载，键与通知一起消失（HMR）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这判的是"注册是 effect"那句话，不是 disposer。</b> 卸载插件时没人会去调
    /// <see cref="SessionProjectionRegistry.Register"/> 返回的那个 <see cref="Action"/>——
    /// 框架只是把 fiber 拆了。归错了 fiber 的症状是**静默**的：键还在、客户端继续读到一个
    /// 本不该存在的值，而单会话用例全绿。
    /// </para>
    /// <para>
    /// <b>⚠️ 判据必须包含"卸载之后新事件不再通知"与"快照里没有这个键"两件事。</b>
    /// 只看快照的话，"键摘了但监听器还挂着"照样绿；只看通知的话，
    /// "监听器摘了但键还在"照样绿——两件事在 <c>Register</c>/<c>OnChanged</c> 里是两个 effect。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RegistrationsAndListenersFollowTheOwningFiber()
    {
        var rig = await Harness.StartAsync();
        var seen = new List<string>();

        var fiber = rig.Ctx.Plugin(new Plugin((inner, _) =>
        {
            rig.Projections.Register(new WholeValueUnit(), inner);
            rig.Projections.OnChanged((_, key, _, _) => seen.Add(key), inner);
            return Effect.None.Instance;
        }, "projection-owner"));
        await fiber.AwaitAsync();

        Harness.Mark(rig.Session, 1);
        Assert.Equal(["test/marks"], seen);

        await fiber.DisposeAsync();
        Harness.Mark(rig.Session, 2);

        Assert.Equal(["test/marks"], seen);
        Assert.Empty(rig.Projections.Snapshot(rig.Session).Values);
    }

    /// <summary>复合体里 yield 出来的清理，在复合体自己用完之前不会把注册摘掉。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游这一条是 <c>inner.effect(function* () { yield register(...); yield () =&gt; 观察 })</c>。</b>
    /// 要判的是<b>顺序</b>：观察那一格必须还在注册活着的时候跑，而卸载跑完之后注册必须已经没了。
    /// </para>
    /// <para>
    /// <b>本仓为什么能直接照搬（而不是像 <c>C233</c> 原先猜的"没有对应形状"）：</b>
    /// 插件体返回的清理条目由 <c>CollectBodyAsync</c> 收集，而那一步发生在 <b>body 返回之后</b>
    /// ⇒ 它们比 body 执行期间建的 effect 更靠 <c>_disposables</c> 的栈顶，于是先被拆。
    /// 观察者恰好在这一批里，而 <c>register</c> 的句柄在下一批 ⇒ 观察者看得到活值。
    /// 这不是"碰巧"：入栈序由两段代码的位置决定（<c>Fiber.Effect</c> 里 <c>Push</c> 在 body 之前，
    /// <c>CollectBodyAsync</c> 在 body 之后），连跑 15 次结果一致。
    /// </para>
    /// <para>
    /// <b>同一批内部也是逆序，但走的不是 <c>EffectHandle</c>。</b> 插件体这一路里
    /// <c>CollectBodyAsync</c> 对 <c>Effect.Disposers</c> 是<b>逐条</b> <c>Push(new DisposerSlot(fn))</c>，
    /// 一个 <c>EffectHandle</c> 都不建；逆序来自 <c>DisposableList.Clear()</c> 返回<b>逆序快照</b>，
    /// 加上 <c>UnloadAsync</c> 的 <c>Task.WhenAll</c> 按快照序同步启动那些全同步的条目。
    /// 于是"后写的先跑"——正是上游 <c>yield</c> 的语义。
    /// </para>
    /// <para>
    /// <b>⚠️ 这条的牙齿挂在哪一层，是我先判错一次的。</b> 第一版变异照着"看起来最像"的那层把
    /// <c>EffectHandle</c> 的倒序循环改成正序，<b>跑绿</b>——因为这条路里没有任何 <c>EffectHandle</c>
    /// 装着两条以上（<c>register</c> 的句柄永远只有一条）。改成 <c>DisposableList.Clear()</c> 之后
    /// 才红（§172 的 M16 / M17 是这一对）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task KeepsAYieldedRegistrationLiveUntilTheCompositeFinishesUsingIt()
    {
        var rig = await Harness.StartAsync();
        string? observed = null;

        var fiber = rig.Ctx.Plugin(new Plugin((inner, _) =>
        {
            var release = rig.Projections.Register(new WholeValueUnit(), inner);
            return new Effect.Disposers(
            [
                // 第一个 yield：注册的清理。
                () =>
                {
                    release();
                    return ValueTask.CompletedTask;
                },
                // 第二个 yield：观察者。逆序执行 ⇒ 它先跑，注册还在。
                () =>
                {
                    _ = rig.Projections.TryGetState(rig.Session, "test/marks", out var state);
                    observed = Harness.Text(state);
                    return ValueTask.CompletedTask;
                },
            ]);
        }, "projection-yield"));
        await fiber.AwaitAsync();

        Harness.Mark(rig.Session, 1);
        await fiber.DisposeAsync();

        Assert.Equal("""{"marks":["1"]}""", observed);
        Assert.False(rig.Projections.TryGetState(rig.Session, "test/marks", out _));
    }

    /// <summary>监听的 disposer 之后不再收到通知。</summary>
    [Fact]
    public async Task ListenerDisposerStopsNotifications()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());

        var seen = 0;
        var stop = rig.Projections.OnChanged((_, _, _, _) => seen += 1);
        Harness.Mark(rig.Session, 1);
        Assert.Equal(1, seen);

        stop();
        Harness.Mark(rig.Session, 2);
        Assert.Equal(1, seen);
    }

    // ---- 快照的取舍面 -------------------------------------------------------

    /// <summary>快照只含客户端可见单元，纯宿主单元不出现在 <c>Values</c> 里。</summary>
    /// <remarks>
    /// <b>但纯宿主单元照样被驱动。</b> 这条判据要同时看两件事：<c>Values</c> 里没有它的键，
    /// 而它的状态确实推进了（<c>TryGetState</c> 读到 1）。只看前半句会放过"根本没算它"。
    /// </remarks>
    [Fact]
    public async Task UpdatesHostOnlyUnitsWithoutPublishingThemToWireListeners()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new CountingUnit());

        var changedKeys = new List<string>();
        rig.Projections.OnChanged((_, key, _, _) => changedKeys.Add(key));

        Harness.Step(rig.Session, 1);

        Assert.Empty(changedKeys);
        Assert.True(rig.Projections.TryGetState(rig.Session, "test/count", out var count));
        Assert.Equal(1, count!.GetValue<long>());

        var values = rig.Projections.Snapshot(rig.Session).Values;
        Assert.Equal(["test/marks"], values.Keys);
    }

    /// <summary>快照可以只要几个键，但状态物化仍然是全量的。</summary>
    /// <remarks>
    /// <b>"只挑几个键"是取舍，不是省事。</b> 一个客户端只关心它那张卡片时不该付别的视图的钱，
    /// 但水位一致要求所有单元都被折到同一个位置——否则 <c>asOfSeq</c> 说的是"大家都到了"，
    /// 而实际有的单元还停在更早的位置。
    /// </remarks>
    [Fact]
    public async Task SnapshotAcceptsAKeySubsetButStillMaterialisesEveryState()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new CountingUnit());
        Harness.Step(rig.Session, 1);

        var values = rig.Projections.Snapshot(rig.Session, ["test/count"]).Values;

        Assert.Empty(values);
        Assert.True(rig.Projections.TryGetState(rig.Session, "test/count", out var count));
        Assert.Equal(1, count!.GetValue<long>());
    }

    /// <summary>没被选中的键也照样被物化——下次 <c>CachedSnapshot</c> 就能直接给它。</summary>
    /// <remarks>
    /// <para>
    /// <b>"水位一致"这句话只有这样才判得出来。</b> 只看被选中的那个键的值是不够的：
    /// 少物化一个键时，被选中的键的值照样正确、<c>asOfSeq</c> 照样是同一个数。
    /// 观测量必须换成"另一个键有没有被物化"，而 <c>CachedSnapshot</c> 正好是它的探针——
    /// 按定义它**不折历史**，能给出一行就说明别人已经折过了。
    /// </para>
    /// <para>
    /// <b>⚠️ 第二个单元必须注册在事件**之后**。</b> 注册在事件之前的单元由活驱动顺手建 cell，
    /// 于是"快照物化"这一格根本不起作用——第一版就这么写的，删掉 <c>MaterializeCells</c>
    /// 照样绿（M12）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task SnapshotMaterialisesEveryStateEvenForUnselectedKeys()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        Harness.Mark(rig.Session, 1);

        // 事件流过之后才注册：它的 cell 现在还不存在。
        rig.Projections.Register(new StableViewUnit());

        var values = rig.Projections.Snapshot(rig.Session, ["test/marks"]).Values;
        Assert.Equal(["test/marks"], values.Keys);

        var cached = rig.Projections.CachedSnapshot(rig.Session);
        Assert.NotNull(cached);
        Assert.Equal(
            ["test/marks", "test/stable-view"],
            cached!.Values.Keys.OrderBy(static key => key, StringComparer.Ordinal));
    }

    /// <summary>缓存快照只给已物化的 cell，缺的键省掉；一个都没有时整份缺席。</summary>
    [Fact]
    public async Task CachedSnapshotServesOnlyMaterialisedCellsAndOmitsMissingOnes()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());

        Assert.Null(rig.Projections.CachedSnapshot(rig.Session));

        Harness.Mark(rig.Session, 1);
        Assert.True(rig.Projections.TryGetState(rig.Session, "test/marks", out _));

        rig.Projections.Register(new CountingUnit());
        var cached = rig.Projections.CachedSnapshot(rig.Session);

        Assert.NotNull(cached);
        Assert.Equal(["test/marks"], cached!.Values.Keys);
        Assert.Equal(rig.Session.Seq.Value - 1, cached.AsOfSeq);
    }

    // ---- 检查点 -------------------------------------------------------------

    /// <summary>检查点给每个持久化单元一行：版本、水位、状态。</summary>
    [Fact]
    public async Task CheckpointsEveryUnitWithItsStateVersionAndWatermark()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new CountingUnit());
        Harness.Mark(rig.Session, 7);

        var checkpoint = rig.Projections.Checkpoint(rig.Session);

        Assert.Equal(1, checkpoint.Row("test/marks")!.Ver);
        Assert.Equal(0, checkpoint.Row("test/marks")!.Seq);
        Assert.Equal("""{"marks":["7"]}""", Harness.Text(checkpoint.Row("test/marks")!.Value));
        Assert.Equal(1, checkpoint.Row("test/count")!.Ver);
        Assert.Equal("1", Harness.Text(checkpoint.Row("test/count")!.Value));
    }

    /// <summary>检查点里的状态是脱离的拷贝：改它不会污染水位缓存。</summary>
    /// <remarks>
    /// <b>"拷贝"这件事必须用可变对象判。</b> 判据是"改了检查点里的值，下一次快照仍然是原值"——
    /// 而不是"它看起来相等"。上游为此专门写了这条用例，因为拿活动引用是**静默**的：
    /// 快照照样正确，直到某一次调用方顺手改了一下，之后的每一个帧都错了。
    /// </remarks>
    [Fact]
    public async Task CheckpointStatesAreDetachedClones()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        Harness.Mark(rig.Session, 1);

        var checkpoint = rig.Projections.Checkpoint(rig.Session);
        var value = checkpoint.Row("test/marks")!.Value!.AsObject();
        value["marks"]!.AsArray().Add("tampered");

        Assert.Equal("""{"marks":["1"]}""", Harness.Text(rig.Projections.Snapshot(rig.Session).Values["test/marks"]));
    }

    /// <summary><c>restoreFloor</c> 锚在最低可用水位上；行缺席或版本不符时落到 0。</summary>
    /// <remarks>
    /// <para>
    /// <b>那个"低一条"是给尾部读留的余量。</b> 从锚点读回来的空尾部会让末端落在所有水位之下，
    /// 于是还原能判出"日志被截短到某行水位以下"、改走整份重读。写成"正好等于水位 + 1"
    /// 在读回来的尾巴上分不出"日志没了"和"日志到这儿刚好结束"。
    /// </para>
    /// <para>
    /// <b>落到 0 那一档必须拿"另一个键的水位很高"来判。</b> 写成
    /// <c>("test/count", 1, 0)</c> 时它自己就会被算成 0，于是"版本不符把锚点拽到 0"
    /// 与"某个键本来就是 0"两种情况给出同一个数——判据分不清是哪一条在起作用。
    /// 这里让 count 的水位是 5、错的是 marks 的版本号。
    /// </para>
    /// <para>
    /// 四格一起判：一个单元都没注册（整份缺席）、两行都可用（取小的）、一行版本不符（落 0）、
    /// 刚建出来的 <c>-1</c> 行（落 0）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RestoreFloorAnchorsOneBelowTheLowestUsableWatermark()
    {
        var rig = await Harness.StartAsync();

        // 一个单元都没注册：没有读的必要——restore 反正会给出空值。
        Assert.Null(rig.Projections.RestoreFloor(ProjectionCheckpoint.Empty));

        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new CountingUnit());

        // 两行都可用 ⇒ 取低的那条（count 的 5）。锚点**就落在水位上**：
        // "比第一个还需要的事件（6）低一条"，于是读回来的尾巴能证明 seq 5 还在。
        Assert.Equal(5L, rig.Projections.RestoreFloor(Checkpoint(("test/marks", 1, 10), ("test/count", 1, 5)))!.Value.Value);

        // 版本不符 ⇒ 那个键必须整份重折 ⇒ 把锚点拽到 0，即便另一行水位是 5。
        Assert.Equal(0L, rig.Projections.RestoreFloor(Checkpoint(("test/marks", 2, 10), ("test/count", 1, 5)))!.Value.Value);

        // 一行缺席与版本不符同一档。
        Assert.Equal(0L, rig.Projections.RestoreFloor(Checkpoint(("test/marks", 1, 5)))!.Value.Value);

        // 刚建出来的行水位是 -1（"一条都没折过"），同样要从 0 读起。
        Assert.Equal(0L, rig.Projections.RestoreFloor(Checkpoint(("test/marks", 1, -1), ("test/count", 1, -1)))!.Value.Value);
    }

    // ---- 读阶梯：viewCheckpoint / restore / hydrate --------------------------

    /// <summary>尾部读：能行起步的从行起步，行不可用的键在 <c>baseSeq &gt; 0</c> 时拒绝而不是静默重折。</summary>
    /// <remarks>
    /// <para>
    /// <b>"拒绝"这一格是整条阶梯的安全阀。</b> 从 <c>init</c> 重折只在整份日志上成立；
    /// 从尾巴重折等于把前缀丢掉，而丢前缀既不会报错也不会让水位对不上——它只会给出一个偏小的值。
    /// 所以行不可用 + 中途起读必须抛，让调用方改从 0 读。
    /// </para>
    /// <para>
    /// 后半段判的是另一件事：<b>整份重读时那两个键走的是两条不同的路</b>
    /// （marks 从行起步、count 版本不符从 <c>init</c> 起步），最后落到同一个切点 4 上。
    /// 只判"不抛"会让"两行都被当成可用"（于是 count 从 3 接着数出 5 而碰巧也是 5）与
    /// "两行都被丢掉"（marks 从 init 折出 ["4"]，也是 ["4"]）都绿——所以这里两个键的
    /// <b>刷新后行</b>都要断，而 count 的 5 只能由"从 0 折了 5 条"得到。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RestoreFoldsTheTailPastEachUsableRowAndRefoldsFromInitOnVersionMismatch()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new CountingUnit());

        var tail = new SessionEvent[] { Turn(4, 3), Step(4) };

        // count 那行的状态故意写成 99：万一实现忽略了版本号、把它当可用行接着折，
        // 得到的会是 99 + 2 = 101 而不是重折出来的 5——这样"版本"这一条才有判据。
        var rows = Rows(
            ("test/marks", 1, 2, WholeValueUnit.Marks(2)),
            ("test/count", 99, 2, JsonValue.Create(99L)));

        var refused = Assert.Throws<InvalidOperationException>(
            () => rig.Projections.Restore(rows, tail, new SessionLogOffset(3), RestoreHeader, new SessionLogOffset(0)));
        Assert.Contains("re-read from seq 0", refused.Message, StringComparison.Ordinal);

        var full = new SessionEvent[] { Turn(1, 0), Turn(2, 1), Turn(3, 2), Turn(4, 3), Step(4) };
        var restored = rig.Projections.Restore(rows, full, new SessionLogOffset(0), RestoreHeader, new SessionLogOffset(0));

        Assert.Equal(4L, restored.Snapshot.AsOfSeq);
        Assert.Equal("""{"marks":["4"]}""", Harness.Text(restored.Snapshot.Values["test/marks"]));
        Assert.False(restored.Snapshot.Values.ContainsKey("test/count"));

        // 中间缺一条事件：供给的那段日志不完整，必须抛而不是默默跳过。
        // （上游没有这条用例，但那段代码带着一条独立的规则，没判据就等于没有。
        //  两个行都必须可用，否则先抛的是"重读"那句，这条就判不到缺号。）
        var gap = Assert.Throws<InvalidOperationException>(
            () => rig.Projections.Restore(
                Rows(("test/marks", 1, 2, WholeValueUnit.Marks(2)), ("test/count", 1, 2, JsonValue.Create(3L))),
                [Turn(4, 3), Step(5)],
                new SessionLogOffset(3),
                RestoreHeader,
                new SessionLogOffset(0)));
        Assert.Contains("missing seq 4", gap.Message, StringComparison.Ordinal);

        // 刷新后的行落在被服务的那个切点上，可以直接写回磁盘。
        var marksRow = restored.Checkpoint.Row("test/marks")!;
        Assert.Equal(1, marksRow.Ver);
        Assert.Equal(4L, marksRow.Seq);
        Assert.Equal("""{"marks":["4"]}""", Harness.Text(marksRow.Value));

        var countRow = restored.Checkpoint.Row("test/count")!;
        Assert.Equal(1, countRow.Ver);
        Assert.Equal(4L, countRow.Seq);
        Assert.Equal("5", Harness.Text(countRow.Value));
    }

    /// <summary>后缀读只在自己那一行水位之上折；空尾部给出 <c>baseSeq - 1</c> 这个精确切点。</summary>
    /// <remarks>
    /// <para>
    /// <b>seq 3 故意用一条会改整值的事件。</b> 上游这里放的是 <c>turn/start</c>（对整值单元是个
    /// 空操作），于是"起点算成 0、把已经覆盖过的事件再折一遍"与"起点算对、一次都不折"
    /// 给出同一个 marks——那一格没有牙齿。换成本仓的 <c>TurnStartEvent(7)</c> 之后，
    /// 起点算错会让 marks 变成 <c>["7"]</c>，这条当场红。
    /// </para>
    /// <para>
    /// <b>空尾部那一格判的是切点本身。</b> <c>asOfSeq</c> 写成 <c>baseSeq</c> 或"最后一条事件的
    /// 序号"在非空尾部上一样，只有空尾部能分开：它必须是 <c>baseSeq - 1</c>。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RestoreOverASuffixFoldsOnlyPastEachRowWatermarkAndServesAnExactEmptyTailCut()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new CountingUnit());

        var rows = Rows(
            ("test/marks", 1, 4, WholeValueUnit.Marks(9)),
            ("test/count", 1, 2, JsonValue.Create(3L)));
        var tail = new SessionEvent[] { Turn(7, 3), Step(4) };

        var restored = rig.Projections.Restore(rows, tail, new SessionLogOffset(3), RestoreHeader, new SessionLogOffset(0));
        Assert.Equal(4L, restored.Snapshot.AsOfSeq);

        // marks 的水位已经是 4：一个事件都不该再折。
        Assert.Equal("""{"marks":["9"]}""", Harness.Text(restored.Snapshot.Values["test/marks"]));

        // count 恰好折 seq 3、4 两条（3 + 2 = 5），而它依旧只属于宿主。
        var countRow = restored.Checkpoint.Row("test/count")!;
        Assert.Equal(1, countRow.Ver);
        Assert.Equal(4L, countRow.Seq);
        Assert.Equal("5", Harness.Text(countRow.Value));
        Assert.False(restored.Snapshot.Values.ContainsKey("test/count"));

        // 空尾部（检查点就是当前）：切点落在 baseSeq - 1。
        var current = rig.Projections.Restore(
            Rows(("test/marks", 1, 4, WholeValueUnit.Marks(9)), ("test/count", 1, 4, JsonValue.Create(5L))),
            [],
            new SessionLogOffset(5),
            RestoreHeader,
            new SessionLogOffset(0));

        Assert.Equal(4L, current.Snapshot.AsOfSeq);
        Assert.False(current.Snapshot.Values.ContainsKey("test/count"));
        Assert.Equal("5", Harness.Text(current.Checkpoint.Row("test/count")!.Value));

        // 行比锚点还老（水位在供给的那段之前）：同样不可用，同样要整份重读。
        // 这一格与"越过末端"是两个方向，只判一个方向时另一个方向的守卫删了不会红。
        var older = Assert.Throws<InvalidOperationException>(
            () => rig.Projections.Restore(
                Rows(("test/marks", 1, 0, WholeValueUnit.Marks(9)), ("test/count", 1, 0, JsonValue.Create(5L))),
                tail,
                new SessionLogOffset(3),
                RestoreHeader,
                new SessionLogOffset(0)));
        Assert.Contains("re-read from seq 0", older.Message, StringComparison.Ordinal);
    }

    /// <summary>零 I/O 那一级：版本对得上的行直接给视图，版本不符的键缺席。</summary>
    /// <remarks>
    /// <para>
    /// <b>空检查点那一格不是凑数。</b> "一个键都没有"必须给出<b>空表</b>而不是
    /// "每个键都没值"或抛错——冷启动的消费者靠这个区别决定"等一会儿"还是"这个能力没装"。
    /// </para>
    /// <para>
    /// <b>那行版本不符的必须是**有视图**的单元。</b> 第一版把版本不符的那格放在纯宿主单元上，
    /// 于是它在"没有 wire 就跳过"那一步就走了——版本判定被删掉这条照样绿（实测 M1 就绿在这里）。
    /// 判据必须让被删的那条规则成为**唯一**能造成"键缺席"的原因。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ViewCheckpointServesVersionMatchingRowsWithoutAnyLog()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new StableViewUnit());

        var values = rig.Projections.ViewCheckpoint(Rows(
            ("test/marks", 1, 4, WholeValueUnit.Marks(9)),
            ("test/stable-view", 99, 4, new JsonObject { ["revision"] = 0L, ["token"] = null })));

        var only = Assert.Single(values);
        Assert.Equal("test/marks", only.Key);
        Assert.Equal("""{"marks":["9"]}""", Harness.Text(only.Value));

        Assert.Empty(rig.Projections.ViewCheckpoint(ProjectionCheckpoint.Empty));
    }

    /// <summary>纯宿主状态两个方向都被排除在视图之外，但它的检查点行照旧保留。</summary>
    /// <remarks>
    /// <para>
    /// <b>两个方向要分开判：</b>"值里没有它"与"行还在"是两句不同的话。
    /// 只判前者的话，把 <c>wire</c> 的判据错加在写侧（于是纯宿主单元干脆不被检查点）
    /// 这条照样绿——而那种错会让宿主状态每次冷启动都从零重折。
    /// </para>
    /// <para>
    /// 这里 <c>restore</c> 走的是空尾部：行可用、一个事件都不折，于是"排除"这件事
    /// 只可能来自 <c>wire</c> 那条分界，与折叠无关。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ViewCheckpointAndRestoreExcludeHostOnlyStateWhileRetainingItsCheckpoint()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());
        rig.Projections.Register(new CountingUnit());

        var rows = Rows(
            ("test/marks", 1, 4, WholeValueUnit.Marks(9)),
            ("test/count", 1, 4, JsonValue.Create(5L)));

        var only = Assert.Single(rig.Projections.ViewCheckpoint(rows));
        Assert.Equal("test/marks", only.Key);

        var restored = rig.Projections.Restore(rows, [], new SessionLogOffset(5), RestoreHeader, new SessionLogOffset(0));
        var served = Assert.Single(restored.Snapshot.Values);
        Assert.Equal("test/marks", served.Key);
        Assert.Equal("""{"marks":["9"]}""", Harness.Text(served.Value));

        var countRow = restored.Checkpoint.Row("test/count")!;
        Assert.Equal(4L, countRow.Seq);
        Assert.Equal("5", Harness.Text(countRow.Value));
    }

    /// <summary>版本对得上但状态已经不合约的行：零 I/O 那一级跳过，冷读那边炸出来。</summary>
    /// <remarks>
    /// <para>
    /// <b>同一个坏行在两级上的去处不同，这不是不一致。</b> 零 I/O 那一级的契约是
    /// "旧但永远不错"⇒ 跳过；冷读的契约是"折出来的就是当前值"⇒ 它没有别的选择，
    /// 只能抛（跳过会得到一个与日志无关的值，那比抛更糟）。
    /// </para>
    /// <para>
    /// <b>这里必须挑一个"状态合约比视图合约更严"的单元。</b> 整值单元（<c>WholeValueUnit</c>）
    /// 的视图合约恰好覆盖它的状态合约，于是"状态校验被删掉"与"把状态直接丢给视图校验"
    /// 会抛出同一句话——那种夹具下这条用例判不出是哪一个 <c>parse</c> 在起作用。
    /// <c>StableViewUnit</c> 的状态带着 <c>revision</c>（负数不合法），而它的视图对
    /// <c>revision</c> 一无所知：状态校验被跳过时视图照样合格，于是"该抛没抛"当场露出来。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RejectsVersionMatchingRowsWhoseStateNoLongerMatchesTheSchema()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new StableViewUnit());

        var drifted = Rows((
            "test/stable-view",
            1,
            2,
            new JsonObject { ["revision"] = -1L, ["token"] = null }));

        Assert.Empty(rig.Projections.ViewCheckpoint(drifted));

        var error = Assert.Throws<InvalidOperationException>(
            () => rig.Projections.Restore(drifted, [], new SessionLogOffset(3), RestoreHeader, new SessionLogOffset(0)));
        Assert.Contains("failed its schema", error.Message, StringComparison.Ordinal);
    }

    /// <summary>行声称的事件数超过供给的末端（日志被截短）⇒ 拒绝，让调用方整份重读。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是"锚点比自己低一条"唯一被用到的地方。</b> 从锚点读回来的空尾部会让末端落在
    /// 水位之下，于是"日志被崩溃修复截短到某行水位以下"与"日志刚好在这里结束"才分得开。
    /// 三格连起来判：完好日志（行可用、值不动）、截短后的空尾部（拒绝）、整份重读（丢行重折）。
    /// </para>
    /// <para>
    /// 中间那格必须断言"拒绝"而<b>不是</b>"值不对"：如果实现把越界的行当可用，
    /// 它会照样给出 10 并且一切看起来正常——那是这条用例存在的全部理由。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RestoreRejectsARowClaimingEventsPastTheSuppliedLogEnd()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new CountingUnit());
        var rows = Rows(("test/count", 1, 9, JsonValue.Create(10L)));

        // 锚点就落在水位上：完好的日志必须还能给出 seq 9。
        Assert.Equal(9L, rig.Projections.RestoreFloor(rows)!.Value.Value);

        var anchored = rig.Projections.Restore(
            rows, [Step(9)], new SessionLogOffset(9), RestoreHeader, new SessionLogOffset(0));
        Assert.Empty(anchored.Snapshot.Values);
        Assert.Equal("10", Harness.Text(anchored.Checkpoint.Row("test/count")!.Value));

        // 截短到更少事件 ⇒ 空尾部 ⇒ 行越过被证明的末端 ⇒ 拒绝。
        var refused = Assert.Throws<InvalidOperationException>(
            () => rig.Projections.Restore(rows, [], new SessionLogOffset(9), RestoreHeader, new SessionLogOffset(0)));
        Assert.Contains("re-read from seq 0", refused.Message, StringComparison.Ordinal);

        // 整份重读：丢掉越界的行，从 init 重折。
        var reread = rig.Projections.Restore(
            rows, [Turn(1, 0), Step(1)], new SessionLogOffset(0), RestoreHeader, new SessionLogOffset(0));
        Assert.Equal(1L, reread.Snapshot.AsOfSeq);
        Assert.Empty(reread.Snapshot.Values);

        var countRow = reread.Checkpoint.Row("test/count")!;
        Assert.Equal(1L, countRow.Seq);
        Assert.Equal("2", Harness.Text(countRow.Value));
    }

    /// <summary>装载不许把已经更靠前的 cell 退回去。</summary>
    /// <remarks>
    /// <para>
    /// <b>这一格只能靠 <c>cachedSnapshot</c> 判。</b> <c>TryGetState</c> 会先把 cell 推进到会话游标，
    /// 于是"退回去又被重新推进"与"根本没退"给出同一个值——两种实现合成结果一样时，
    /// 观测量必须换成中间产物（这里就是 cell 自己的水位）。
    /// </para>
    /// <para>
    /// 上游有同样的守卫，但没有用例（它只在"并发路径下发布先跑了一步"时才起作用）；
    /// 没有判据的守卫就是可以被删掉的守卫。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task HydrateNeverRollsAnAlreadyFurtherCellBack()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new WholeValueUnit());

        var events = new SessionEvent[] { Turn(1, 0), Turn(2, 1) };
        var prepared = Session.Create(
            new SessionId("projection-hydrate-back"),
            events,
            RestoreHeader with { Id = new SessionId("projection-hydrate-back") },
            new SessionLogOffset(0));

        // 先装到末端。
        Assert.Equal(1L, rig.Projections.Hydrate(
            prepared, ProjectionCheckpoint.Empty, events, new SessionLogOffset(0)).AsOfSeq);
        var cached = rig.Projections.CachedSnapshot(prepared)!;
        Assert.Equal(1L, cached.AsOfSeq);
        Assert.Equal("""{"marks":["2"]}""", Harness.Text(cached.Values["test/marks"]));

        // 再装一次更早的切点：装载给的是那个切点上的值，但 cell 已经更靠前，不许被覆盖。
        Assert.Equal(0L, rig.Projections.Hydrate(
            prepared, ProjectionCheckpoint.Empty, [events[0]], new SessionLogOffset(0)).AsOfSeq);
        var after = rig.Projections.CachedSnapshot(prepared)!;
        Assert.Equal(1L, after.AsOfSeq);
        Assert.Equal("""{"marks":["2"]}""", Harness.Text(after.Values["test/marks"]));
    }

    /// <summary>视图违反自己的 schema 时炸出来，而不是静默变成"没有这个键"。</summary>
    /// <remarks>
    /// <b>这是"两种完全不同的故障"。</b> "键没有值"意味着这个能力不存在（客户端该退化成降级界面），
    /// 而"单元的视图写错了"是本仓的 bug（该在第一次跑到时就炸）。把它吞掉会让那个 bug
    /// 一直伪装成"这个功能没装"。
    /// </remarks>
    [Fact]
    public async Task FailsLoudWhenAUnitViewViolatesItsOwnSchema()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new BadViewUnit());
        Harness.Mark(rig.Session, 1);

        var error = Assert.Throws<InvalidOperationException>(() => rig.Projections.Snapshot(rig.Session));
        Assert.Contains("failed its schema", error.Message, StringComparison.Ordinal);
    }

    /// <summary>变化通知这条路上也校验视图：违约的值一次都不会到达监听器。</summary>
    /// <remarks>
    /// <para>
    /// <b>快照那条用例判不到这里：</b> 它是另一条代码路径（<c>ViewCell</c> 而不是 <c>Drive</c>）。
    /// 两条路径各写一次 <c>parse</c> 时，删掉通知那一侧不会让快照那条变红。
    /// </para>
    /// <para>
    /// <b>⚠️ 这里的观测量只能是"监听器一次都没被调用"，不能是"抛出来了"。</b>
    /// 提交点之后的观察者失败会被会话存储一律吞掉（那条契约本身有用例：事件已经进了日志，
    /// 把它变回失败只会让调用方以为"没记上"），于是这个异常走不出 <c>Append</c>。
    /// 而"没被调用"这一格是**有牙**的：把 <c>parse</c> 删掉之后，监听器会收到那个不合法的
    /// <c>42</c>，这条就红。
    /// </para>
    /// <para>
    /// 后半句判"吞掉"的另一面：事件照样提交了。少了它，这条用例在"整个 <c>Append</c>
    /// 因为投影炸掉而没记上"时也会绿。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task KeepsAnInvalidViewAwayFromTheChangeFeedWithoutLosingTheEvent()
    {
        var rig = await Harness.StartAsync();
        rig.Projections.Register(new BadViewUnit());

        var delivered = 0;
        rig.Projections.OnChanged((_, _, _, _) => delivered += 1);

        Harness.Mark(rig.Session, 1);

        Assert.Equal(0, delivered);
        Assert.Single(rig.Session.SnapshotEvents());
    }

    // ---- 夹具 ---------------------------------------------------------------

    /// <summary>造一份检查点（行里的值随序号造，只够 <c>restoreFloor</c> 那种只看序号的判据用）。</summary>
    /// <param name="rows">键、版本、序号。</param>
    /// <returns>检查点。</returns>
    private static ProjectionCheckpoint Checkpoint(params (string Key, int Ver, long Seq)[] rows)
    {
        var map = new Dictionary<string, ProjectionCheckpointRow>(StringComparer.Ordinal);
        foreach (var (key, ver, seq) in rows)
        {
            map[key] = new ProjectionCheckpointRow(ver, seq, JsonValue.Create(seq));
        }

        return new ProjectionCheckpoint(map);
    }

    /// <summary>造一份带真实状态的检查点（读阶梯用）。</summary>
    /// <param name="rows">键、版本、序号、状态。</param>
    /// <returns>检查点。</returns>
    private static ProjectionCheckpoint Rows(params (string Key, int Ver, long Seq, JsonNode? Value)[] rows)
    {
        var map = new Dictionary<string, ProjectionCheckpointRow>(StringComparer.Ordinal);
        foreach (var (key, ver, seq, value) in rows)
        {
            map[key] = new ProjectionCheckpointRow(ver, seq, value);
        }

        return new ProjectionCheckpoint(map);
    }

    /// <summary>冷读用的会话头（上游 <c>RESTORE_HEADER</c>）。</summary>
    private static SessionHeader RestoreHeader { get; } = new()
    {
        Id = new SessionId("projection-restore"),
        CreatedAt = 0,
        IsSeeded = false,
    };

    /// <summary>一条"整值"事件（<c>turn/start</c>，整值单元认它）。</summary>
    /// <param name="turn">整值。</param>
    /// <param name="seq">序号。</param>
    /// <returns>事件。</returns>
    private static TurnStartEvent Turn(long turn, long seq) =>
        new(turn) { Seq = new SessionSeq(seq), Time = seq };

    /// <summary>一条"与整值无关"的事件（<c>step/start</c>，整值单元返回同一个引用）。</summary>
    /// <param name="seq">序号。</param>
    /// <returns>事件。</returns>
    private static StepStartEvent Step(long seq) =>
        new(0, seq) { Seq = new SessionSeq(seq), Time = seq };

    /// <summary>受限增长串：长度 <paramref name="length"/>、每项不超过"已出现最大值 + 1"。</summary>
    /// <param name="length">长度（含固定的首项 0）。</param>
    /// <returns>全部序列。</returns>
    private static List<int[]> IdentitySequences(int length)
    {
        var sequences = new List<int[]>();
        Visit([0], 0);
        return sequences;

        void Visit(List<int> sequence, int highest)
        {
            if (sequence.Count == length)
            {
                sequences.Add([.. sequence]);
                return;
            }

            for (var value = 0; value <= highest + 1; value++)
            {
                sequence.Add(value);
                Visit(sequence, Math.Max(highest, value));
                sequence.RemoveAt(sequence.Count - 1);
            }
        }
    }

    /// <summary>永远返回不合格视图的单元。</summary>
    /// <remarks>
    /// <b>状态必须真的每次变。</b> 视图只在"状态变了"之后才计算；<c>Apply</c> 返回同一个引用时
    /// 这条用例根本走不到 <c>parse</c>，于是"通知路径校验不校验"这格永远是绿的。
    /// </remarks>
    private sealed class BadViewUnit : ProjectionUnit
    {
        public override string Key => "test/bad-view";

        public override IConfigSchema StateSchema => Schemas.NonNegativeInteger;

        public override int StateVersion => 1;

        public override ProjectionWire Wire { get; } = new(Schemas.Marks, static _ => JsonValue.Create(42));

        public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => JsonValue.Create(0L);

        public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) =>
            sessionEvent is TurnStartEvent ? JsonValue.Create(state!.GetValue<long>() + 1) : state;
    }

    /// <summary>与 <see cref="WholeValueUnit"/> 同键、不同版本的单元。</summary>
    /// <remarks>
    /// 折叠语义（<c>Init</c>/<c>Apply</c>）**故意与它完全相同**：这样"被拒"只可能来自
    /// 版本号不同这一件事，而不是两个单元碰巧行为不一样。
    /// </remarks>
    private sealed class VersionTwoUnit : ProjectionUnit
    {
        public override string Key => "test/marks";

        public override IConfigSchema StateSchema => Schemas.NullableMarks;

        public override int StateVersion => 2;

        public override ProjectionWire Wire { get; } = new(Schemas.Marks, static state => state ?? WholeValueUnit.EmptyMarks());

        public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => null;

        public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) =>
            sessionEvent is TurnStartEvent turn ? WholeValueUnit.Marks(turn.Turn) : state;
    }

    /// <summary>负版本的单元。</summary>
    private sealed class NegativeVersionUnit : ProjectionUnit
    {
        public override string Key => "test/negative";

        public override IConfigSchema StateSchema => Schemas.NonNegativeInteger;

        public override int StateVersion => -1;

        public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => JsonValue.Create(0);

        public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) => state;
    }

    /// <summary>矩阵用的单元：状态是"身份节点"，视图是"视图身份"对应的那个实例。</summary>
    /// <remarks>
    /// <para>
    /// 上游那张表是 <c>stateByEvent: Map&lt;token, state&gt;</c> 与 <c>viewByState: Map&lt;state, view&gt;</c>；
    /// 本仓状态是 <see cref="JsonNode"/>、不能当字典键（相等是引用相等、哈希是实现细节），
    /// 于是换成两张下标表：<c>事件下标 → 状态下标</c> 与 <c>状态下标 → 视图身份下标</c>。
    /// </para>
    /// <para>
    /// <b>事件下标到状态下标的映射不能省。</b> 状态序列 <c>[0,1,2,1]</c> 的第 4 条事件该落到
    /// <c>states[1]</c>，而不是 <c>states[3]</c>。写成"事件下标即状态下标"时，
    /// 只有前三个状态都相等的那几种序列碰巧对得上——960 格里会错 404 格。
    /// </para>
    /// </remarks>
    private sealed class MatrixUnit : ProjectionUnit
    {
        public const string MatrixKey = "test/marks";

        private JsonObject _initial = new();
        private JsonObject[] _states = [];
        private JsonObject[] _views = [];
        private int[] _viewIndexByState = [];

        public List<int> ViewCalls { get; } = [];

        public override string Key => MatrixKey;

        public override IConfigSchema StateSchema => Schemas.Stable;

        public override int StateVersion => 1;

        public override ProjectionWire Wire => new(Schemas.Marks, View);

        /// <summary>场景键：让每条事件都能唯一地指到一个状态。</summary>
        /// <param name="scenario">场景号。</param>
        /// <param name="index">事件下标。</param>
        /// <returns>这条事件携带的 token。</returns>
        public long Token(string scenario, int index) =>
            (long.Parse(scenario, System.Globalization.CultureInfo.InvariantCulture) * 100) + index;

        /// <summary>换一个场景：重建状态节点、视图实例与两张下标表。</summary>
        /// <param name="stateSequence">事件下标 → 状态下标。</param>
        /// <param name="viewSequence">状态下标 → 视图身份下标。</param>
        public void Reset(int[] stateSequence, int[] viewSequence)
        {
            var stateCount = stateSequence.Max() + 1;

            // 初始状态必须是**另一个**节点：上游的 initialState 不属于状态表，
            // 于是第一条事件一定算"变了"。让它与 states[0] 同一引用会把
            // "首条事件是否变化"这一格悄悄改成"否"，随后每一格的上一格都是空的。
            _initial = new JsonObject { ["index"] = -1L, ["revision"] = 0L, ["token"] = "initial", ["marks"] = new JsonArray() };

            _states = new JsonObject[stateCount];
            for (var index = 0; index < stateCount; index++)
            {
                _states[index] = new JsonObject
                {
                    ["index"] = (long)index,
                    ["revision"] = 0L,
                    ["token"] = "state-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["marks"] = new JsonArray(),
                };
            }

            var viewCount = viewSequence.Max() + 1;
            _views = new JsonObject[viewCount];
            for (var index = 0; index < viewCount; index++)
            {
                _views[index] = new JsonObject { ["marks"] = new JsonArray() };
            }

            _viewIndexByState = new int[stateCount];
            for (var index = 0; index < stateCount; index++)
            {
                _viewIndexByState[index] = viewSequence[index];
            }

            _stateIndexByEvent = stateSequence;
        }

        private int[] _stateIndexByEvent = [];

        public void ClearCalls() => ViewCalls.Clear();

        public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => _initial;

        public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
        {
            if (sessionEvent is not TurnStartEvent turn)
            {
                return state;
            }

            // token = 场景号 * 100 + 事件下标（下标最多 3，低两位够用）。
            var eventIndex = (int)(turn.Turn % 100);
            return eventIndex < _stateIndexByEvent.Length ? _states[_stateIndexByEvent[eventIndex]] : state;
        }

        private JsonNode View(JsonNode? state)
        {
            var index = (int)state!.AsObject()["index"]!.GetValue<long>();
            if (index < 0)
            {
                throw new InvalidOperationException("test state lacks a raw view");
            }

            ViewCalls.Add(_viewIndexByState[index]);
            return _views[_viewIndexByState[index]];
        }
    }
}
