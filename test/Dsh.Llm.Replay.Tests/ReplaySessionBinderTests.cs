namespace Dsh.Llm.Replay.Tests;

using Dsh.Ai;
using Dsh.Llm.Replay;
using Dsh.Session.Json;

/// <summary>
/// 会话绑定状态机的判据（§625）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它管的是"哪一次调用喂哪一条脚本"。</b> 一个场景可能录了多个会话（父＋子代理），
/// 而重放时这些会话是新生成的 id——所以必须按**首次调用的先后顺序**把新 id 绑到录下的脚本上。
/// </para>
/// <para>
/// <b>这组判据的重心在三处：</b>①匿名调用**共用**一条脚本；②错误信息里的 <c>#N</c> 是
/// **第几次调用**而不是数组下标；③`AssertConsumed` 的两条判据**互不影响、一起报**。
/// </para>
/// </remarks>
public sealed class ReplaySessionBinderTests
{
    private static ReplayEntry.ChunksEntry E(string text) =>
        new([new TextDeltaChunk(0, text)]);

    private static IReadOnlyList<ReplayEntry> Script(params string[] texts) =>
        [.. texts.Select(text => (ReplayEntry)E(text))];

    private static string TextOf(ReplayCall call) =>
        Assert.IsType<TextDeltaChunk>(
            Assert.IsType<ReplayEntry.ChunksEntry>(call.Entry).Chunks[0]).Text;

    [Fact]
    public void CallsWithoutASessionIdShareOneScript()
    {
        // ⚠️ **本片最要紧的一条。** 给每次匿名调用各绑一条脚本会让"单会话场景"
        //    在第二次调用时就撞上"脚本耗尽"——而那本来是完全正常的重放。
        var binder = new ReplaySessionBinder([Script("a", "b")]);

        Assert.Equal("a", TextOf(binder.Take(null)));
        Assert.Equal("b", TextOf(binder.Take(null)));
        Assert.Equal(1, binder.BoundScriptCount); // 只绑了一条
    }

    [Fact]
    public void DistinctSessionsClaimScriptsInFirstCallOrder()
    {
        var binder = new ReplaySessionBinder([Script("parent"), Script("child")]);

        Assert.Equal("parent", TextOf(binder.Take("s1")));
        Assert.Equal("child", TextOf(binder.Take("s2")));
        Assert.Equal(2, binder.BoundScriptCount);
    }

    [Fact]
    public void ASessionKeepsItsOwnCursor()
    {
        var binder = new ReplaySessionBinder([Script("a1", "a2"), Script("b1", "b2")]);

        Assert.Equal("a1", TextOf(binder.Take("s1")));
        Assert.Equal("b1", TextOf(binder.Take("s2")));
        Assert.Equal("a2", TextOf(binder.Take("s1")));
        Assert.Equal("b2", TextOf(binder.Take("s2")));
    }

    [Fact]
    public void AnUnrecordedSessionIsReportedNotThrown()
    {
        // ⚠️ 上游的注释：监听器**必须返回流，不能抛**。在绑定那一刻抛会让整个
        //    provider 的注册链断掉，而真正的问题只是"这一次调用没有脚本"。
        var binder = new ReplaySessionBinder([Script("only")]);

        Assert.NotNull(binder.Take("s1").Entry);
        var call = binder.Take("s2");

        Assert.Null(call.Entry);
        Assert.NotNull(call.Failure);
        Assert.Contains("unrecorded session", call.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void TheUnrecordedMessageCountsSessionsInHumanOrdinal()
    {
        // 录了 1 个会话，来第 2 个会话时 —— 信息里要说 "#2"（第 2 个），不是 "#1"（下标）。
        var binder = new ReplaySessionBinder([Script("only")]);
        _ = binder.Take("s1");

        var failure = binder.Take("s2").Failure!;

        Assert.Contains("#2", failure, StringComparison.Ordinal);
        Assert.Contains("recorded only 1 session(s)", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExhaustedScriptIsReportedWithTheCallOrdinal()
    {
        // ⚠️ 游标"先自增再取"，所以第 2 次调用越界时报的是 "#2"，不是 "index 1"。
        var binder = new ReplaySessionBinder([Script("only-one")]);
        _ = binder.Take("s1");

        var call = binder.Take("s1");

        Assert.Null(call.Entry);
        Assert.Contains("script exhausted", call.Failure!, StringComparison.Ordinal);
        Assert.Contains("model call #2", call.Failure, StringComparison.Ordinal);
        Assert.Contains("only 1", call.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertConsumedAcceptsAFullyDrivenFixture()
    {
        var binder = new ReplaySessionBinder([Script("a"), Script("b")]);
        _ = binder.Take("s1");
        _ = binder.Take("s2");

        binder.AssertConsumed();
    }

    [Fact]
    public void AssertConsumedReportsScriptsNeverBound()
    {
        // 场景录了 2 个会话，这次只跑了 1 个 —— 通常意味着某个子代理没被触发，
        // 而这套测试本来要测的就是它。
        var binder = new ReplaySessionBinder([Script("a"), Script("b")]);
        _ = binder.Take("s1");

        var error = Assert.Throws<InvalidOperationException>(binder.AssertConsumed);

        Assert.Contains("1 recorded script(s) never bound", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertConsumedReportsSessionsThatDidNotDrainTheirScript()
    {
        var binder = new ReplaySessionBinder([Script("a1", "a2")]);
        _ = binder.Take("s1");

        var error = Assert.Throws<InvalidOperationException>(binder.AssertConsumed);

        Assert.Contains("consumed 1/2 recorded call(s)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertConsumedNamesTheAnonymousSessionAsSuch()
    {
        // ⚠️ 匿名键含 NUL 字符，直接印出来会是一串不可见内容。
        var binder = new ReplaySessionBinder([Script("a1", "a2")]);
        _ = binder.Take(null);

        var error = Assert.Throws<InvalidOperationException>(binder.AssertConsumed);

        Assert.Contains("the anonymous session", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertConsumedReportsBothProblemsAtOnce()
    {
        // ⚠️ 两条判据**互不影响**，一次修好一个的循环很贵。
        var binder = new ReplaySessionBinder([Script("a1", "a2"), Script("b1")]);
        _ = binder.Take("s1");

        var error = Assert.Throws<InvalidOperationException>(binder.AssertConsumed);

        Assert.Contains("never bound", error.Message, StringComparison.Ordinal);
        Assert.Contains("consumed 1/2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LiveSessionIdsGrowAsSessionsBind()
    {
        // ⚠️ 令牌 {{session:N}} 要靠它解析，而子代理可能在后续调用里才绑上——
        //    所以每次都要拿最新那份，缓存住会让后面的令牌解析不出值。
        var binder = new ReplaySessionBinder([Script("a"), Script("b")]);

        var first = binder.Take("s1");
        Assert.Equal(["s1", null], first.LiveSessionIds!);

        var second = binder.Take("s2");
        Assert.Equal(["s1", "s2"], second.LiveSessionIds!);
    }

    [Fact]
    public void TheAnonymousKeyNeverPollutesLiveSessionIds()
    {
        var binder = new ReplaySessionBinder([Script("a")]);

        var call = binder.Take(null);

        Assert.Equal([null], call.LiveSessionIds!);
    }

    [Fact]
    public void AnEmptyScriptListAcceptsNoCalls()
    {
        var binder = new ReplaySessionBinder([]);

        var call = binder.Take("s1");

        Assert.NotNull(call.Failure);
        Assert.Contains("recorded only 0 session(s)", call.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void NullScriptsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new ReplaySessionBinder(null!));
    }
}
