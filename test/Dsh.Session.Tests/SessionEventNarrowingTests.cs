namespace Dsh.Session.Tests;

using System.Runtime.CompilerServices;
using Dsh.Ai;

/// <summary>
/// 判别联合按类型窄化时，具名载荷读得到、每一种具体事件都命中自己的 switch 臂、
/// 未登记的类型被 default 臂拒绝
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c>
/// 的 <c>describe('discriminated SessionEvent narrows without casts')</c> <c>:750</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第二十八次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §310 收口 <c>:452</c> 后上游 spec 支线只剩 <c>:750</c> 一条，账本从 §303 起
/// 连写多次「编译期 <c>switch</c> 窄化、运行时只有两格断言、结构恒真 ⇒
/// 真·结构性差异」。本片逐格核到 <c>SessionEvents.cs</c> 的注释：它自己引用了
/// 上游那句 "so <c>switch (event.type)</c> narrows <c>event.data</c> without casts"，
/// 并写明本仓落成「抽象基类 ＋ 具名子类：<c>switch</c> 到子类之后载荷就是子类
/// 自己的字段，不需要向下转型，也<b>不存在判别字段与载荷不匹配的非法组合</b>」。
/// <b>旧判漏的是那条 <c>default</c> 臂</b>：上游
/// <c>default: throw new Error('wrong narrow')</c> 不是装饰，它是「判别联合穷尽性」
/// 的守门员；本仓 <c>SessionEventSnapshot.Capture</c> 的最后一道
/// <c>_ =&gt; throw new InvalidOperationException("... has no snapshot rule")</c>
/// 正是同一个守门员。⇒ <b>「编译期窄化」≠「运行时不可判」</b>，
/// 把那个 switch <b>真的跑一遍</b>就是可观察的等价后果。
/// </para>
/// <para>
/// <b>⚠️ 既有守卫判据留的洞（本片的独立观察点）：</b>
/// <c>SessionEventSnapshotTests.EveryEventTypeIsEitherDetachedOrExplicitlyDeclaredImmutable</c>
/// 比的是「反射出的具体类型集合」与两份<b>登记表</b>，而
/// <c>SessionEventSnapshot.cs</c> 的注释明说「switch 是行为，清单是判据……
/// 两份都在同一次修改里改，守卫用例抓的是<b>两边都没改</b>」——
/// 也就是「只改 switch 一边」这条缝没有任何用例钉过。
/// <c>SessionEventUnionTests</c> 判的是判别字段的字符串／词表／表面分层，
/// <c>StorageContractTests</c> 判的是持久化契约，都不跑 <c>Capture</c> 的 switch。
/// ⇒ 本片用 <c>RuntimeHelpers.GetUninitializedObject</c> 对<b>每一种</b>具体事件
/// 直接调 <c>Capture</c>（§247 反射封闭集先例），只问「有没有落到 default」，
/// 载荷合法性一概不管；再补一个未登记的子类判 default 真的有牙齿。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// <c>session.append('tool/call', {turn,step,callId,name,arguments})</c> ⇒
/// <c>Session.Append&lt;T&gt;(new ToolCallEvent(...))</c>（泛型返回 <c>T</c>，
/// 比上游<b>更强</b>：调用方本来就拿到具名类型）；
/// <c>const appended: SessionEvent = ...</c> ⇒ 显式宽化到 <c>SessionEvent</c> 再
/// <c>switch</c> 回 <c>ToolCallEvent</c>（本仓按 CLR 类型窄化，不按 <c>type</c> 字符串）；
/// <c>expect(appended.data.callId).toBe('c1')</c> ⇒ <c>CallId.Value == "c1"</c>；
/// <c>default: throw new Error('wrong narrow')</c> ⇒
/// <c>throw new InvalidOperationException("wrong narrow")</c>（T1）与
/// <c>Capture</c> 的 <c>has no snapshot rule</c>（T2／T3）。
/// ⚠️ 「编译期穷尽性」本身编译期才成立，本片不假装判它，改钉
/// 「switch 分支运行时全覆盖 ＋ default 臂有牙齿」这同一个后果。
/// </para>
/// <para>
/// <b>⚠️ 补格（否定断言必配成功路径正对照，§297／§302／§304–§310）：</b>
/// T1 除两格上游断言外补 <c>Assert.Same(appended, log[^1])</c>（append 返回值就是
/// 日志里那条）、<c>Seq == 0</c>、<c>Time &gt; 0</c>；T2 先判反射封闭集与登记表
/// <b>数量相等</b>的正对照，再逐类型钉「不落 default」；T3 判未登记类型被拒后
/// 补「<c>Append</c> 被拒且日志没长」的持久后果，再用已登记的
/// <c>ToolCallEvent</c> 真的 append 成功作正对照 —— 否则「整条 Capture 被废掉」
/// 也会绿。
/// </para>
/// </remarks>
public sealed class SessionEventNarrowingTests
{
    private static SessionId Sid(string value) => new(value);

    /// <summary>
    /// T1：上游两格一比一 —— 一次 append 的返回值宽化到 <c>SessionEvent</c> 之后，
    /// <c>switch</c> 窄化回 <c>ToolCallEvent</c> 读到具名载荷，且那就是日志里那条。
    /// </summary>
    [Fact]
    public void AnAppendedToolCallNarrowsBackToItsNamedPayloadWithoutCasts()
    {
        var session = Session.Create(Sid("narrow-tool-call"));
        var candidate = new ToolCallEvent(1, 1, new ToolCallId("c1"), "echo", "{}");

        // 上游 `const appended: SessionEvent = session.append(...)` 的显式宽化。
        SessionEvent appended = session.Append(candidate);
        switch (appended)
        {
            case ToolCallEvent call:
                Assert.Equal("c1", call.CallId.Value);
                Assert.Equal("echo", call.Name);
                Assert.Equal("{}", call.Arguments);
                // 期望值只抄上游字面量：拿本仓常量当期望值时，常量被改两边一起变会假绿。
                Assert.Equal("tool/call", call.Type);
                break;
            default:
                throw new InvalidOperationException("wrong narrow");
        }

        Assert.Same(appended, session.SnapshotEvents()[^1]);
        Assert.Equal(0L, appended.Seq.Value);
        Assert.True(appended.Time > 0);
    }

    /// <summary>
    /// T2：<b>每一种</b>具体事件类型都命中 <c>Capture</c> 的某条具名臂，
    /// 没有任何一种落到 default（上游 <c>switch</c> 穷尽性的运行时等价后果）。
    /// </summary>
    [Fact]
    public void EveryConcreteEventTypeHitsANamedSwitchArmInsteadOfTheDefault()
    {
        var concrete = typeof(SessionEvent).Assembly.GetTypes()
            .Where(type => typeof(SessionEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(concrete);

        var registered = SessionEventSnapshot.DetachedTypes
            .Concat(SessionEventSnapshot.ImmutableSurfaceTypes)
            .ToHashSet();

        // 正对照：反射封闭集与登记表数量相等，不是空集合把下面的循环假绿。
        Assert.Equal(registered.Count, concrete.Length);

        foreach (var type in concrete)
        {
            var evt = (SessionEvent)RuntimeHelpers.GetUninitializedObject(type);
            var error = Record.Exception(() => SessionEventSnapshot.Capture(evt, "probe"));

            // 未初始化的具名臂会因 null 载荷抛 NRE/ArgumentNullException；
            // 那恰好证明它**命中了具名臂**。唯一不许出现的，是 default 那条文案。
            Assert.False(
                error?.Message.Contains("has no snapshot rule", StringComparison.Ordinal) ?? false,
                $"{type.Name} fell through to the default arm: {error?.Message}");
        }
    }

    /// <summary>
    /// T3：default 臂真的有牙齿 —— 未登记的具体事件被拒、日志不长；
    /// 已登记的事件照常 append 成功（成功路径正对照）。
    /// </summary>
    [Fact]
    public void AnUnregisteredEventTypeIsRejectedByTheDefaultArm()
    {
        var unregistered = new UnregisteredEvent();
        var rejected = Assert.Throws<InvalidOperationException>(
            () => SessionEventSnapshot.Capture(unregistered, "probe"));
        Assert.Contains("has no snapshot rule", rejected.Message);
        Assert.Contains(nameof(UnregisteredEvent), rejected.Message);

        // 持久后果：经 `Session.Append` 也被拒，而且一条事件都没进日志。
        var session = Session.Create(Sid("narrow-default"));
        var before = session.SnapshotEvents().Count;
        _ = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = session.Append(unregistered);
        });
        Assert.Equal(before, session.SnapshotEvents().Count);

        // 正对照：整条 Capture 没被废掉，已登记的类型照常进日志。
        var known = session.Append(
            new ToolCallEvent(1, 1, new ToolCallId("c2"), "ok", "{}"));
        Assert.IsType<ToolCallEvent>(known);
        Assert.Same(known, session.SnapshotEvents()[^1]);
    }

    /// <summary>没有登记进任何清单的具体事件子类：用来让 default 臂真的走一次。</summary>
    private sealed record UnregisteredEvent : SessionEvent
    {
        /// <inheritdoc />
        public override string Type => "probe/unregistered";
    }
}
