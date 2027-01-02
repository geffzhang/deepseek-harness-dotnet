namespace Dsh.Desktop.Host.Tests;

using System.Text.Json;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Session;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

/// <summary>
/// 一条竖切（`C399` / P2.2b）：发一句 → 流式回显 → 一次 `read` → 结果卡片。
/// </summary>
/// <remarks>
/// <para>
/// <b>判的是真核心跑出来的一轮，不是视图层自己造的假事件。</b> 模型用脚本适配器替换，
/// 但工具执行、会话落盘、事件总线与卡片收窄全是真的——少了任何一环，这条判据都红。
/// </para>
/// <para>
/// <b>脚本两趟：</b>第一趟请求 `read`，第二趟收尾说一句话。工具调用那一趟带
/// `ToolCallsFinish`，第二趟带 `StopFinish`——终态写错会让循环在第一趟就停下来，
/// 症状是"卡片没有"，而真因在 finish 那一格。
/// </para>
/// </remarks>
public sealed class DesktopTurnRunnerTests
{
    [Fact]
    public async Task T2382OneTurnStreamsTextCallsReadAndNarrowsTheResultCard()
    {
        using var fixture = FileSystemFixture.Create("dsh-turn");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "a.txt"), "hello\nworld\n");

        var arguments = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["file_path"] = "a.txt",
        });
        var adapter = new TwoTurnAdapter([
            ToolCallScript("call-1", "read", arguments),
            _ => Yield(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "done"),
                new BlockEndChunk(0, new TextBlock("done")),
                new FinishChunk(StopFinish.Instance)),
        ]);

        var boot = await DesktopHost.StartAsync(
            fixture.Root,
            fixture.PathOf("config.json"),
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] });

        var agents = boot.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("agents is not mounted");
        var handle = await agents.CreateAsync(boot.Context, new CreateAgentOptions
        {
            SessionId = new SessionId("desk-turn"),
            AgentOptions = new AgentOptions { Provider = "mock", Model = "mock" },
            Meta = new SessionCreationMeta { Cwd = fixture.Root },
        });

        try
        {
            var runner = new DesktopTurnRunner(boot.Context, handle.Agent);
            await runner.SendAsync("读一下 a.txt");
            var events = runner.Events();

            // 五支都在场，而且顺序对：**卡片之前必须有对应的工具调用**。
            var callIndex = IndexOf(events, e => e is DesktopTurnEvent.ToolCall);
            var resultIndex = IndexOf(events, e => e is DesktopTurnEvent.ToolResult);
            Assert.True(callIndex >= 0, "模型请求的工具调用没到视图层");
            Assert.True(resultIndex > callIndex, "工具回执必须跟随它的调用");
            Assert.Contains(events, e => e is DesktopTurnEvent.TextDelta);
            Assert.Contains(events, e => e is DesktopTurnEvent.Completed);

            // ⚠️ **卡片为空先查工具有没有成功。** 第一次跑这里红成 `Card == null`，
            //    真因是脚本传了 `path` 而 read 的参数叫 `file_path`——失败结论没有 presentationMeta，
            //    于是卡片自然收窄不出来。把"落盘的 meta 非空"也钉住，判据才会指向真因。
            var persisted = handle.Agent.Session.SnapshotEvents().OfType<ToolResultEvent>().ToArray();
            Assert.Single(persisted);
            Assert.True(persisted[0].Meta is not null,
                "工具没成功时没有 presentationMeta，卡片自然为空——先钉这一格，判据才指向真因");

            // 卡片是**真的 ReadCard**，不是一句"某工具有结果"的字符串。
            // ⚠️ union 的运行时类型是**外层**，`OfType<事例>`／`Assert.IsType<事例>` 都取不到
            // （§680 在 `ToolResultView` 上已经踩过一次），只能逐项模式匹配。
            var result = events.OfType<DesktopTurnEvent>()
                .Select(e => e is DesktopTurnEvent.ToolResult found ? found : null)
                .SingleOrDefault(e => e is not null);
            Assert.NotNull(result);
            Assert.Equal("read", result.Name);
            // union 的运行时类型是外层 —— `Assert.IsType<事例>` 必然红（§680 的旧坑）。
            if (result.Card is not ToolResultView.ReadCard card)
            {
                throw new InvalidOperationException($"预期 ReadCard，实际 {result.Card}");
            }
            // 路径是**后端解析后的绝对规范路径**（fs-local 干的），不是模型给的相对串。
            Assert.EndsWith("a.txt", card.Path, StringComparison.Ordinal);
            Assert.True(Path.IsPathFullyQualified(card.Path), card.Path);
            Assert.Equal(["hello", "world"], card.Lines.Select(line => line.Text).ToArray());
            Assert.Equal(2, card.TotalLines);

            // 两趟模型调用：一趟要工具，一趟收尾——证明循环真的执行了工具并回头。
            Assert.Equal(2, adapter.Calls);
        }
        finally
        {
            await handle.Dispose();
        }
    }

    [Fact]
    public async Task T2386ARealWriteRoundTripsThroughTheLosslessJsonBoundary()
    {
        using var fixture = FileSystemFixture.Create("dsh-write");
        var arguments = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["file_path"] = "new.txt",
            ["content"] = "hello\n",
        });

        var (_, cards) = await RunOneToolTurnAsync(fixture, "write", arguments);
        var card = AssertDiffCard(cards, "write");
        Assert.Equal("Write new.txt", card.Title);

        // 判据不能只看卡片：**文件真的写进去了**。
        Assert.Equal("hello\n", await File.ReadAllTextAsync(Path.Combine(fixture.Root, "new.txt")));
    }

    [Fact]
    public async Task T2387ARealEditRoundTripsThroughTheLosslessJsonBoundary()
    {
        using var fixture = FileSystemFixture.Create("dsh-edit");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "a.txt"), "hello world\n");
        var arguments = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["file_path"] = "a.txt",
            ["old_string"] = "world",
            ["new_string"] = "there",
        });

        // `edit` 有"先读后写"的观测策略：没读过就不能改（FS_NOT_OBSERVED）。
        var readArgs = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["file_path"] = "a.txt",
        });
        var (_, cards) = await RunOneToolTurnAsync(
            fixture, "edit", arguments, prelude: [("read", readArgs)]);
        var card = AssertDiffCard(cards, "edit");
        Assert.Equal("Edit a.txt", card.Title);
        Assert.Equal("hello there\n", await File.ReadAllTextAsync(Path.Combine(fixture.Root, "a.txt")));
    }

    [Fact]
    public async Task T3349RealTurnCarriesToolCallIdsAndSettlesTheRunningCommandDetail()
    {
        using var fixture = FileSystemFixture.Create("dsh-approval-detail");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "a.txt"), "hello\n");
        // 关联调用的规则只看参数里的 command 字段（上游 bash 形状）；别的字段照常交给工具。
        var arguments = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["file_path"] = "a.txt",
            ["command"] = "pnpm test",
        });
        var adapter = new TwoTurnAdapter([
            ToolCallScript("call-1", "read", arguments),
            _ => Yield(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "done"),
                new BlockEndChunk(0, new TextBlock("done")),
                new FinishChunk(StopFinish.Instance)),
        ]);
        var boot = await DesktopHost.StartAsync(
            fixture.Root,
            fixture.PathOf("config.json"),
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] });
        var agents = boot.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var handle = await agents.CreateAsync(boot.Context, new CreateAgentOptions
        {
            SessionId = new SessionId("desk-approval-detail"),
            AgentOptions = new AgentOptions { Provider = "mock", Model = "mock" },
            Meta = new SessionCreationMeta { Cwd = fixture.Root },
        });
        try
        {
            var runner = new DesktopTurnRunner(boot.Context, handle.Agent);
            string? callId = null;
            string? resultCallId = null;
            string? detailWhileRunning = null;
            runner.Published += evt =>
            {
                switch (evt)
                {
                    case DesktopTurnEvent.ToolCall call:
                        callId = call.CallId;
                        // 调用已派发、回执未到：上游 chat 里根是 phase 'start'，ApprovalCommand 解析 command。
                        detailWhileRunning = DesktopApprovalCommand.DetailFor(runner.Events(), call.CallId);
                        break;
                    case DesktopTurnEvent.ToolResult result:
                        resultCallId = result.CallId;
                        break;
                }
            };

            await runner.SendAsync("读一下 a.txt");

            Assert.Equal("call-1", callId);
            Assert.Equal("call-1", resultCallId);
            Assert.Equal("pnpm test", detailWhileRunning);
            // 回执到场后该调用不再运行中 ⇒ 明细撤下（上游节点根转成 tool-result）。
            Assert.Null(DesktopApprovalCommand.DetailFor(runner.Events(), "call-1"));
        }
        finally
        {
            await handle.Dispose();
        }
    }

    /// <summary>跑一趟"调工具再收尾"的真回合，回传事件里的卡片。</summary>
    private static async Task<(IReadOnlyList<DesktopTurnEvent> Events, IReadOnlyList<ToolResultView> Cards)>
        RunOneToolTurnAsync(
            FileSystemFixture fixture,
            string name,
            string arguments,
            IReadOnlyList<(string Name, string Arguments)>? prelude = null)
    {
        var script = new List<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>>();
        var index = 0;
        foreach (var (preName, preArgs) in prelude ?? [])
        {
            script.Add(ToolCallScript($"call-pre-{index++}", preName, preArgs));
        }

        script.Add(ToolCallScript($"call-{name}", name, arguments));
        script.Add(_ => Yield(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "done"),
                new BlockEndChunk(0, new TextBlock("done")),
                new FinishChunk(StopFinish.Instance)));
        var adapter = new TwoTurnAdapter(script);
        var boot = await DesktopHost.StartAsync(
            fixture.Root,
            fixture.PathOf("config.json"),
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] });
        var agents = boot.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var handle = await agents.CreateAsync(boot.Context, new CreateAgentOptions
        {
            SessionId = new SessionId($"desk-{name}"),
            AgentOptions = new AgentOptions { Provider = "mock", Model = "mock" },
            Meta = new SessionCreationMeta { Cwd = fixture.Root },
        });
        try
        {
            var runner = new DesktopTurnRunner(boot.Context, handle.Agent);
            await runner.SendAsync($"调用 {name}");
            var events = runner.Events();
            var results = handle.Agent.Session.SnapshotEvents().OfType<ToolResultEvent>().ToArray();
            Assert.NotEmpty(results);
            foreach (var result in results)
            {
                Assert.True(result.Error is null,
                    $"{name} 结算失败：{result.Error} / {string.Join("|", result.Message.Content.Select(c => c.ToString()))}");
            }
            var cards = events.OfType<DesktopTurnEvent>()
                .Select(e => e is DesktopTurnEvent.ToolResult r ? r.Card : null)
                .Where(card => card is not null)
                .Select(card => (ToolResultView)card!)
                .ToArray();
            return (events, cards);
        }
        finally
        {
            await handle.Dispose();
        }
    }

    private static ToolResultView.DiffCard AssertDiffCard(
        IReadOnlyList<ToolResultView> cards, string name)
    {
        // union 的运行时类型是外层，只能按模式取事例。
        var expectedTitle = name == "write" ? "Write new.txt" : "Edit a.txt";
        if (cards.FirstOrDefault(card => card is ToolResultView.DiffCard) is not ToolResultView.DiffCard card)
        {
            throw new InvalidOperationException(
                $"{name} 应当产出 DiffCard（{expectedTitle}），实际 {string.Join(" | ", cards.Select(c => c.ToString()))}");
        }

        Assert.Equal(expectedTitle, card.Title);
        return card;
    }

    private static int IndexOf(
        IReadOnlyList<DesktopTurnEvent> events, Func<DesktopTurnEvent, bool> predicate)
    {
        for (var index = 0; index < events.Count; index++)
        {
            if (predicate(events[index]))
            {
                return index;
            }
        }

        return -1;
    }

    internal static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ToolCallScript(
        string rawId, string name, string arguments) =>
        _ => Yield(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId(rawId), name, arguments[..5]),
            new ToolCallDeltaChunk(0, new ToolCallId(rawId), null, arguments[5..]),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId(rawId), name, arguments)),
            new FinishChunk(ToolCallsFinish.Instance));

    internal static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            await Task.Yield();
            yield return chunk;
        }
    }

    /// <summary>逐趟消费脚本的假模型。</summary>
    internal sealed class TwoTurnAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) : LlmAdapter
    {
        private int _calls;

        /// <summary>模型被调用了几次。</summary>
        public int Calls => _calls;

        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var index = Math.Min(_calls++, script.Count - 1);
            return script[index](options);
        }
    }
}
