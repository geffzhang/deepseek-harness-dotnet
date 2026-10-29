namespace Dsh.Session.Projection.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Schema;

/// <summary>
/// `Dsh.Session.Projection` 的活驱动半边（上游 <c>registry.spec.ts</c> 的 <c>describe('SessionProjectionRegistry drive')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 31 个 <c>it</c>，这一片吃 20 个。</b> 另 11 个的下落：7 个是持久化读阶梯
/// （<c>viewCheckpoint</c> / <c>restore</c> / <c>hydrate</c>）⇒ B3.1j；
/// 4 个在本仓不可表达，理由逐条写在 <c>C233</c> 里（`test/mark` 这种自定义事件类型、
/// <c>ctx.effect</c> 的归属 fiber、generator effect 的"用完再释放"）。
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

    /// <summary>精确的 fork 继承切口会喂进 <c>init</c>（活驱动侧）。</summary>
    /// <remarks>
    /// 上游这一条同时判 <c>stateOf</c> / <c>restore</c> / <c>hydrate</c> 三条路径拿到同一个切口。
    /// 本仓这一片只判活驱动那条；另两条随 B3.1j 的读阶梯一起判，落点写在 §170。
    /// </remarks>
    [Fact]
    public async Task SuppliesTheExactInheritedCutToLiveProjectionInitialization()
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

        Assert.True(rig.Projections.TryGetState(session, "test/cut", out var state));
        Assert.Equal(inherited.Length, state!.GetValue<long>());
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

    private static ProjectionCheckpoint Checkpoint(params (string Key, int Ver, long Seq)[] rows)
    {
        var map = new Dictionary<string, ProjectionCheckpointRow>(StringComparer.Ordinal);
        foreach (var (key, ver, seq) in rows)
        {
            map[key] = new ProjectionCheckpointRow(ver, seq, JsonValue.Create(seq));
        }

        return new ProjectionCheckpoint(map);
    }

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
