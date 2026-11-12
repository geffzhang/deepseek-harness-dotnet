namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;

/// <summary>
/// §382 —— `agent/inbox/*` 三条通知按 agent carrier 过滤（上游
/// <c>runtime-types.ts</c> 里那三条声明的 <c>this: Scoped&lt;Agent&gt;</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么 §381 的 511 条判据一条都抓不到这一格。</b> `ScopedCarrier.Admits` 对
/// **未打标**监听器一律放行，而既有 inbox 监听器全挂在根 `Context` 上；
/// 把分发上下文换成 `ctx.Filtered(AgentEvents.Carrier(agent).Admits)` 之后它们
/// **全部照绿**。只有把监听器挂进 `Scope.Mint(root, agent)` 那种带标签的作用域，
/// 「谁该收到、谁不该收到」才成为可观察后果。
/// </para>
/// <para>
/// <b>本片不动 `C251`。</b> 分发仍是 `EmitContained`，失败仍是 `failed` +
/// `Logger.Error(exception)`。`C251` 锁的是失败文案与全量异常，和「按哪个键过滤监听器」
/// 是两件事 —— §381 收尾把这两格一起算进「需用户授权推翻 `C251`」是过度保守，
/// 本片逐格重判后收掉 carrier 过滤这一格。
/// </para>
/// <para>
/// <b>否定断言一律配「监听器确实在册」的正对照。</b> 每个打标作用域各发一个
/// **不同名字**的 probe 事件：只判「没收到通知」时，「整条分发被废掉」或
/// 「作用域注册压根没生效」都会全绿。probe 用不同名字是为了避免 probe 自己也
/// 被全局事件表串到别的作用域去。
/// </para>
/// </remarks>
public sealed class AgentInboxScopeTests
{
    private const string OwnProbe = "dsh-inbox-scope.probe.own";
    private const string OtherProbe = "dsh-inbox-scope.probe.other";
    private const string AncestorProbe = "dsh-inbox-scope.probe.ancestor";
    private const string ChildProbe = "dsh-inbox-scope.probe.child";
    private const string UnrelatedProbe = "dsh-inbox-scope.probe.unrelated";

    /// <summary>只有主体自己的作用域听见；另一个代理的作用域听不见，未打标监听器照收。</summary>
    /// <remarks>
    /// <b>三格是三个观察点。</b> ① 自己的作用域收到；② 另一个 agent 的打标作用域
    /// 收不到（这是 carrier 过滤唯一的牙齿）；③ 根 ctx 的未打标监听器仍收到
    /// （`ScopedCarrier.Admits` 的「全局」那一半）。三者缺一，
    /// 「过滤写成一律拒收」或「根本没过滤」都能全绿。
    /// </remarks>
    [Fact]
    public async Task OnlyTheAgentsOwnScopeHearsItsInboxAnnouncement()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var first = new TestAgent("scope-first", stack.Ctx);
        var second = new TestAgent("scope-second", stack.Ctx);
        var firstScope = Scope.Mint(stack.Ctx, first);
        var secondScope = Scope.Mint(stack.Ctx, second);

        var own = new List<AgentInboxInsertedPayload>();
        var other = new List<AgentInboxInsertedPayload>();
        var global = new List<AgentInboxInsertedPayload>();
        var ownProbes = 0;
        var otherProbes = 0;

        _ = firstScope.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            own.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
            return null;
        });
        _ = secondScope.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            other.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
            return null;
        });
        _ = firstScope.Ctx.On(OwnProbe, _ => { ownProbes++; return null; });
        _ = secondScope.Ctx.On(OtherProbe, _ => { otherProbes++; return null; });
        _ = stack.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            global.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
            return null;
        });

        var inbox = new ReactLoopInbox(
            stack.Projections,
            stack.NewSession("scope-inserted"),
            new AgentEventDispatch(stack.Ctx, first));
        var message = Harness.Message("scoped");
        inbox.Append(InboxTarget.NextTurn, message);

        // 正对照：两个打标作用域的监听器确实都注册成功了。
        firstScope.Ctx.Emit(OwnProbe);
        secondScope.Ctx.Emit(OtherProbe);
        Assert.Equal(1, ownProbes);
        Assert.Equal(1, otherProbes);

        var heard = Assert.Single(own);
        Assert.Empty(other);
        var globalHeard = Assert.Single(global);
        Assert.Same(first, heard.Agent);
        Assert.Same(first, globalHeard.Agent);
        Assert.Equal(Harness.Text(message), Harness.Text(heard.Message));
        Assert.Equal(Harness.Text(message), Harness.Text(globalHeard.Message));
    }

    /// <summary>准入沿父链向上：祖先作用域听见，子作用域与无关作用域听不见。</summary>
    /// <remarks>
    /// <b>方向是判据，不是附带说明。</b> `ScopedCarrier.Admits` 从派发键沿
    /// `ParentOf` 向上走，于是标在祖先上的监听器命中，标在后代上的不命中；
    /// 写反的症状不会抛异常，只是「某个观察者悄悄收不到」。
    /// 这里同时钉三档 + 未打标全局，各配独立 probe 在册正对照。
    /// </remarks>
    [Fact]
    public async Task AnAncestorScopeHearsTheAnnouncementButAChildScopeDoesNot()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var agent = new TestAgent("scope-chain", stack.Ctx);
        var ancestorKey = new object();
        var childKey = new object();
        var unrelatedKey = new object();

        // 事件准入沿链**向上**：agent 的父是 ancestorKey；childKey 的父是 agent。
        _ = ScopeGraph.Bind(agent, ancestorKey);
        var ancestorScope = Scope.Mint(stack.Ctx, ancestorKey);
        var childScope = Scope.Mint(stack.Ctx, childKey, agent);
        var unrelatedScope = Scope.Mint(stack.Ctx, unrelatedKey);

        var ancestorHeard = new List<AgentInboxInsertedPayload>();
        var childHeard = new List<AgentInboxInsertedPayload>();
        var unrelatedHeard = new List<AgentInboxInsertedPayload>();
        var globalHeard = new List<AgentInboxInsertedPayload>();
        var probes = new Dictionary<string, int>();

        void Watch(Context scoped, string probe, List<AgentInboxInsertedPayload> heard)
        {
            _ = scoped.On(AgentInboxEvents.Inserted, args =>
            {
                heard.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
                return null;
            });
            _ = scoped.On(probe, _ =>
            {
                probes[probe] = probes.GetValueOrDefault(probe) + 1;
                return null;
            });
        }

        Watch(ancestorScope.Ctx, AncestorProbe, ancestorHeard);
        Watch(childScope.Ctx, ChildProbe, childHeard);
        Watch(unrelatedScope.Ctx, UnrelatedProbe, unrelatedHeard);
        _ = stack.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            globalHeard.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
            return null;
        });

        var inbox = new ReactLoopInbox(
            stack.Projections,
            stack.NewSession("scope-chain-session"),
            new AgentEventDispatch(stack.Ctx, agent));
        inbox.Append(InboxTarget.NextTurn, Harness.Message("chain"));

        // 正对照：三个打标作用域的监听器都真的在册。
        ancestorScope.Ctx.Emit(AncestorProbe);
        childScope.Ctx.Emit(ChildProbe);
        unrelatedScope.Ctx.Emit(UnrelatedProbe);
        Assert.Equal(1, probes[AncestorProbe]);
        Assert.Equal(1, probes[ChildProbe]);
        Assert.Equal(1, probes[UnrelatedProbe]);

        Assert.Single(ancestorHeard);
        Assert.Empty(childHeard);
        Assert.Empty(unrelatedHeard);
        Assert.Single(globalHeard);
        Assert.All(ancestorHeard, payload => Assert.Same(agent, payload.Agent));
    }
}
