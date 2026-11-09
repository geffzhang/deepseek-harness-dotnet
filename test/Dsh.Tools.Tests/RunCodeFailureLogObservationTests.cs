namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Ptc.Runtime;
using Dsh.Session;

/// <summary>
/// `run_code` 桥把一条被收住的失败记进注册表日志：坏监听器一条、
/// 每条派发各一条、耐久记录写失败是**另一条**不同文案的日志。
/// 差异账 <c>C324</c>（上游让无人观察的 Promise 拒绝冒到进程级）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第三十次回头重判，差异账 <c>gap</c> 逐格复核的第二片。</b>
/// §311 后上游 spec 支线余账归零，§312 换口径先数到格
/// （<c>differences.jsonl</c>：404 = 361 <c>accepted</c>／31 <c>gap</c>／12 <c>resolved</c>）
/// 并证伪了 <c>C363</c> 的「查不到子、标签」。<b><c>C324</c> 的 <c>decision</c>
/// 自己写着</b>「日志是唯一观测面——而这一面目前<b>没有判据</b>
/// （<c>MountedAsync</c> 没有可记录的日志接缝）」。按 §198，
/// 账本自承「这一面没判」就是选片信号。
/// </para>
/// <para>
/// <b>⚠️ 旧理由「没有可记录的日志接缝」被公开面证伪（与 §312 同款）：</b>
/// <c>Context.Logger</c> 是公开的 <c>LoggerService</c>，
/// <c>Errors</c> 是公开 <c>IReadOnlyList&lt;LogEntry&gt;</c> 快照、
/// <c>AddSink(ILogSink)</c>／<c>SinkCount</c> 公开，
/// <c>LogEntry</c> 本身是 <c>public sealed record LogEntry(LogLevel, string, Exception?)</c>
/// —— 一条失败日志的**级别、逐字文案、包装异常、原始 inner**全都能读。
/// 桥的 <c>_ctx</c> 就是 <c>RunCodeHarness.MountedAsync()</c> 交给夹具的那个根
/// <c>Context</c>（探针实测）：不存在「够不着的另一条日志接缝」。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305），五档实测形状</b>（临时 <c>_Probe313.cs</c>，
/// 跑完即删、未进 diff）：
/// ① 正常一趟：<c>errors=0 sink=0 settles=1</c>；
/// ② 坏 <c>tools/ptc-dispatch-log</c> 监听器：
/// <c>errors=1 sink=1 settles=1</c>，文案
/// <c>tool "echo" (call-1:ptc:1): tools/ptc-dispatch-log listener failed: spill backend down; logging the original settled content</c>、
/// inner 就是 <c>spill backend down</c>；
/// ③ 两次派发各抛一次：<c>errors=2 settles=2</c>，两条逐位对应
/// <c>call-1:ptc:1</c>／<c>call-1:ptc:2</c> 与 <c>spill #1</c>／<c>#2</c>；
/// ④ 监听器返回一个<b>没有日志编码</b>的 <c>ContentBlock</c> 子类且异步慢回：
/// <c>errors=1 sink=1 settles=0</c>，另一条文案
/// <c>run_code settle record failed: content block type "exotic" has no log encoding</c>，
/// 主流程仍 <c>Success</c>；
/// ⑤ 同一块<b>同步</b>返回：<c>errors=0 settles=0</c> ——
/// <c>TrackLogWork</c> 的 <c>ContinueWith</c> 抢先把已完成的 task 移出
/// <c>_logWork</c>，<c>DrainAsync</c> 没等到它，异常静默不记。
/// </para>
/// <para>
/// <b>⚠️ 不假装判 <c>WatchAsync</c> 的 flight 分支：</b>
/// <c>C324</c> 标题说的是「无人观察的 flight 异常」。但本仓当前装配下
/// <c>ToolRuntime.DispatchExecutionAsync</c> 的 <c>try/catch</c> 把环绕派发的
/// 异常全兜成 <c>DispatchOutcome(false, Failure)</c>，
/// <c>DispatchStagedAsync</c> 返回的两支都带非 null <c>Result</c> ⇒
/// <c>PendingDispatch.Flight</c> 不会 fault。
/// 按 §198「结构恒真 ≠ 没得判」「红不了先问这一刻有没有落差」，
/// 本片<b>改钉同一条桥上可达的两条日志路径</b>
/// （<c>ShapeDispatchLogAsync</c> 的 listener-failed 与
/// <c>DrainAsync</c> 的 settle-record-failed），
/// 并把「日志是唯一观测面」写成双向正对照；flight 那一支的不可达
/// 如实写在这里，不冒充已收口。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ToolRuntimeStagedTests.AThrowingListenerFallsBackToTheSettledContent</c>
/// 直接调 <c>ShapeDispatchLogAsync</c>，只判「返回原内容、调用没抛」（<b>单元判据</b>），
/// 从不读 <c>Logger.Errors</c>；
/// ② <c>PtcRunBridgeTests.ContainsAThrowingDispatchLogListener</c> 走真入口，
/// 只判「事件仍落盘、结果不是 Failure」，也从不读日志；
/// ③ <c>RunCodeBackpressureTests</c> 的三条判背压与 <c>Quietly</c> 窗口；
/// ④ <c>PtcRunBridgeTests.ReachesQuiescenceWhenTheRuntimeRejectsAfterStartingADispatch</c>
/// 只判收敛与 settle 事件在册（<c>C324</c> 的 decision 明写「判的是收敛，不是这条」）。
/// ⇒ 全仓没有「一条 <c>LogEntry</c> 的形状、数量、归属与解绑」这条观察点。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>head.flight.finally(…)</c> 之后不 <c>catch</c>，异常冒到
/// <c>unhandledRejection</c>；本仓记 <c>Logger.Error</c>。
/// <c>Logger.Errors</c> 快照 ＋ <c>ILogSink</c> 替身是这一面的测试侧等价物，
/// 只挂在<b>测试侧</b>，生产零改动、不新增差异号。
/// 「异常不冒到进程级」改钉「整条 <c>RunAsync</c> 仍 <c>Success</c>、
/// 会话里没有失败事件」。
/// </para>
/// <para>
/// <b>⚠️ 补格（否定断言必配成功路径正对照）：</b>
/// T1 判一条日志时同时判原内容仍落盘、整条 run 成功，并撤下 sink 后
/// <b>再触发一次</b>证明「解绑」不是「整条日志链被废掉」；
/// T2 用「两次派发 ⇒ 两条逐位对应」与「没有坏监听器 ⇒ 零日志但瀑布真跑过」
/// 两档对比（属性组合 ≠ 固定单点）；
/// T3 用「慢回 ⇒ 一条 settle 日志」与「同步回 ⇒ 零日志、事件也不落盘」
/// 两档对比，并与 T1 的文案逐字区分。
/// 所有等待都走 <c>RunCodeHarness.Within</c>（10 秒有界），
/// 不把「挂住」当成「慢」（§213／§225）。
/// </para>
/// </remarks>
public sealed class RunCodeFailureLogObservationTests
{
    private const string ListenerFailure = "spill backend down";

    private const string ListenerLogText =
        "tool \"echo\" (call-1:ptc:1): tools/ptc-dispatch-log listener failed: "
        + "spill backend down; logging the original settled content";

    private const string NoEncoding = "content block type \"exotic\" has no log encoding";

    private const string SettleLogText = "run_code settle record failed: " + NoEncoding;

    /// <summary>T1：坏监听器恰好留下一条公开日志，原内容照旧落盘，整趟 run 不失败。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task AThrowingDispatchLogListenerLeavesOneErrorInTheRegistryLog()
    {
        var setup = await RunCodeHarness.MountedAsync("log-observation-one");
        var sink = new RecordingSink();
        var undoSink = setup.Context.Logger.AddSink(sink);
        _ = setup.Context.On(
            ToolEvents.PtcDispatchLog,
            _ => throw new InvalidOperationException(ListenerFailure));
        setup.Runtime.Behavior = EchoOnce();

        var result = await RunCodeHarness.RunAsync(setup, "program", agent: setup.Agent);

        // 正对照：失败没有冒到进程级，也没有把这一次派发变成失败结论。
        Assert.False(result.Value is ToolExecutionResult.Failure, RunCodeHarness.TextOf(result));
        var entry = Assert.Single(setup.Context.Logger.Errors);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal(ListenerLogText, entry.Message);
        var wrapper = Assert.IsType<InvalidOperationException>(entry.Error);
        Assert.Equal(
            ListenerFailure,
            Assert.IsType<InvalidOperationException>(wrapper.InnerException).Message);

        // 第二个公开面：sink 收到的是同一条 LogEntry，不是另造的一份。
        Assert.Same(entry, Assert.Single(sink.Entries));

        // 收敛语义的正对照：坏监听器改不了落盘的那一份内容。
        var settle = Assert.Single(RunCodeHarness.Events(setup, "tool/ptc-dispatch"));
        Assert.Equal("echo:x", FirstLoggedText(settle));

        // 解绑：撤下 sink 之后**再触发一次**同样的失败，日志表增长而 sink 不增长。
        undoSink();
        _ = await RunCodeHarness.RunAsync(setup, "program", agent: setup.Agent, callId: "call-2");
        Assert.Equal(2, setup.Context.Logger.Errors.Count);
        Assert.Single(sink.Entries);
    }

    /// <summary>T2：每条失败的派发各得一条日志，逐位对应；没有坏监听器时零日志但瀑布真跑过。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task EachFailedDispatchListenerGetsItsOwnLogEntryWhileHealthyRunsStaySilent()
    {
        var failing = await RunCodeHarness.MountedAsync("log-observation-two");
        var listenerCalls = 0;
        _ = failing.Context.On(ToolEvents.PtcDispatchLog, _ =>
        {
            var ordinal = ++listenerCalls;
            throw new InvalidOperationException($"spill #{ordinal}");
        });
        failing.Runtime.Behavior = EchoTwice();

        var failed = await RunCodeHarness.RunAsync(failing, "program", agent: failing.Agent);

        Assert.False(failed.Value is ToolExecutionResult.Failure, RunCodeHarness.TextOf(failed));
        Assert.Equal(2, listenerCalls);
        var entries = failing.Context.Logger.Errors;
        Assert.Equal(2, entries.Count);
        Assert.Equal(
            [
                "tool \"echo\" (call-1:ptc:1): tools/ptc-dispatch-log listener failed: "
                    + "spill #1; logging the original settled content",
                "tool \"echo\" (call-1:ptc:2): tools/ptc-dispatch-log listener failed: "
                    + "spill #2; logging the original settled content",
            ],
            [.. entries.Select(entry => entry.Message)]);
        Assert.Equal(
            ["spill #1", "spill #2"],
            [.. entries.Select(entry =>
                Assert.IsType<InvalidOperationException>(
                    Assert.IsType<InvalidOperationException>(entry.Error).InnerException).Message)]);
        // 两条派发都仍落盘：失败被收住，不是「整条记录链被废掉」。
        Assert.Equal(2, RunCodeHarness.Events(failing, "tool/ptc-dispatch").Count);

        // 成功路径正对照：没有坏监听器 ⇒ 零日志，但瀑布确实跑过、事件照旧落盘。
        var healthy = await RunCodeHarness.MountedAsync("log-observation-healthy");
        var healthyCalls = 0;
        _ = healthy.Context.On(ToolEvents.PtcDispatchLog, args =>
        {
            healthyCalls++;
            return ((Func<object?>)args[^1]!)();
        });
        healthy.Runtime.Behavior = EchoOnce();

        var ok = await RunCodeHarness.RunAsync(healthy, "program", agent: healthy.Agent);

        Assert.False(ok.Value is ToolExecutionResult.Failure, RunCodeHarness.TextOf(ok));
        Assert.Equal(1, healthyCalls);
        Assert.Empty(healthy.Context.Logger.Errors);
        var healthySettle = Assert.Single(RunCodeHarness.Events(healthy, "tool/ptc-dispatch"));
        Assert.Equal("echo:x", FirstLoggedText(healthySettle));
    }

    /// <summary>T3：耐久记录写失败走的是**另一条**日志，且慢回／同步回两档后果不同。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task ASettleRecordFailureIsReportedAsADistinctErrorWithTheRunStillSucceeding()
    {
        var slow = await RunCodeHarness.MountedAsync("log-observation-settle");
        var sink = new RecordingSink();
        var undoSink = slow.Context.Logger.AddSink(sink);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = slow.Context.On(ToolEvents.PtcDispatchLog, args => UnencodableAfterDelay(args, entered));
        slow.Runtime.Behavior = async request =>
        {
            var call = request.Bindings[0].Functions["echo"];
            var value = await call(JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
            // 有界等监听器真的开工：否则「慢回」这一档没有起点，断言会靠时钟碰运气。
            await RunCodeHarness.Within(entered.Task, "the dispatch-log listener to start")
                .ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var settled = await RunCodeHarness.Within(
            RunCodeHarness.RunAsync(slow, "program", agent: slow.Agent),
            "the run with a failing settle record to finish");

        Assert.False(settled.Value is ToolExecutionResult.Failure, RunCodeHarness.TextOf(settled));
        var entry = Assert.Single(slow.Context.Logger.Errors);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal(SettleLogText, entry.Message);
        Assert.False(entry.Message.Contains("listener failed", StringComparison.Ordinal));
        Assert.Equal(
            NoEncoding,
            Assert.IsType<InvalidOperationException>(
                Assert.IsType<InvalidOperationException>(entry.Error).InnerException).Message);
        Assert.Same(entry, Assert.Single(sink.Entries));
        // 这一条记录没写成：日志是它唯一留下的痕迹。
        Assert.Empty(RunCodeHarness.Events(slow, "tool/ptc-dispatch"));
        undoSink();

        // 属性组合 ≠ 固定单点：同一块同步返回 ⇒ 零日志、事件也不落盘，run 仍成功。
        var immediate = await RunCodeHarness.MountedAsync("log-observation-immediate");
        _ = immediate.Context.On(
            ToolEvents.PtcDispatchLog,
            _ => new List<ContentBlock> { new ExoticBlock() });
        immediate.Runtime.Behavior = EchoOnce();

        var instant = await RunCodeHarness.RunAsync(immediate, "program", agent: immediate.Agent);

        Assert.False(instant.Value is ToolExecutionResult.Failure, RunCodeHarness.TextOf(instant));
        Assert.Empty(immediate.Context.Logger.Errors);
        Assert.Empty(RunCodeHarness.Events(immediate, "tool/ptc-dispatch"));
    }

    /// <summary>一条日志里第一块内容的文本（落盘用的是监听器改过的那一份）。</summary>
    /// <param name="settle">那条 <c>tool/ptc-dispatch</c>。</param>
    /// <returns>文本。</returns>
    private static object? FirstLoggedText(SessionEvent settle)
    {
        var content = Assert.IsAssignableFrom<IEnumerable<object?>>(
            RunCodeHarness.Data(settle)["content"]);
        return Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(content.First())["text"];
    }

    /// <summary>跑一趟 <c>echo</c> 的程序。</summary>
    /// <returns>可编程行为。</returns>
    private static Func<PtcRunRequest, Task<PtcRunResult>> EchoOnce() => async request =>
    {
        var call = request.Bindings[0].Functions["echo"];
        var value = await call(JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
        return new PtcRunResult([], value);
    };

    /// <summary>跑两趟 <c>echo</c> 的程序。</summary>
    /// <returns>可编程行为。</returns>
    private static Func<PtcRunRequest, Task<PtcRunResult>> EchoTwice() => async request =>
    {
        var echo = request.Bindings[0].Functions["echo"];
        _ = await echo(JsonNode.Parse("{\"value\":\"one\"}")).ConfigureAwait(false);
        _ = await echo(JsonNode.Parse("{\"value\":\"two\"}")).ConfigureAwait(false);
        return new PtcRunResult([], JsonValue.Create("done"));
    };

    /// <summary>异步慢回一个没有日志编码的块，让 <c>RecordAsync</c> 在 <c>drain</c> 期间抛。</summary>
    /// <param name="args">瀑布参数。</param>
    /// <param name="entered">监听器已开工的信号。</param>
    /// <returns>要写进日志的内容。</returns>
    private static async Task<IReadOnlyList<ContentBlock>> UnencodableAfterDelay(
        object?[] args,
        TaskCompletionSource entered)
    {
        entered.TrySetResult();
        // 80 ms 的窗口不是「等一会儿碰运气」：程序在 Behavior 里已经**有界等到**
        // entered，返回后立刻进 DrainAsync，而这里的 await 保证 RecordAsync 的 task
        // 此刻仍在 _logWork 里（同步返回会被 TrackLogWork 的 ContinueWith 抢先出池）。
        await Task.Delay(80).ConfigureAwait(false);
        var next = ((Func<object?>)args[^1]!)();
        var content = next is Task<object?> task ? await task.ConfigureAwait(false) : next;
        _ = content;
        return [new ExoticBlock()];
    }

    /// <summary><c>ContentBlock</c> 是公开抽象 record：<c>BlockJson</c> 的 default 臂不认它。</summary>
    private sealed record ExoticBlock : ContentBlock
    {
        /// <inheritdoc />
        public override string Type => "exotic";
    }

    /// <summary>测试侧的第二个日志观测面（<c>LoggerService.AddSink</c> 的公开替身）。</summary>
    private sealed class RecordingSink : ILogSink
    {
        /// <summary>收到的条目。</summary>
        public List<LogEntry> Entries { get; } = [];

        /// <inheritdoc />
        public void Write(LogEntry entry)
        {
            lock (Entries)
            {
                Entries.Add(entry);
            }
        }
    }
}
