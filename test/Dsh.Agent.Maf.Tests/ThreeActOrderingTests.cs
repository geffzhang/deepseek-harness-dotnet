namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// <c>C027</c> 关闭内置函数调用循环的**契约护栏**：截断回合内工具执行次数 = 0。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片不假装已经实现了三幕剧编排。</b> `DshAgent` 目前只把 `IChatClient` 的流
/// 逐条投影成 `AgentResponseUpdate`，没有工具执行路径。所以判据钉的不是「零执行」这个
/// 恒真结论，而是它的**可观察后果**；三条按观察点拆开、互不重复：
/// T1 **只钉**「整条流只有一次 `GetStreamingResponseAsync` 请求」——
/// `FunctionInvokingChatClient` 的核心行为正是「执行工具后再问一次模型」；
/// T2 **只钉**「三档 `FunctionCallContent` 源序逐位 + 零 `FunctionResultContent`」，
/// 它同时承担「工具调用确实在场」的正对照，排除「因为没工具调用所以零执行」；
/// T3 **只钉**「截断/正常两档的 `FinishReason` 与工具调用内容逐字不丢」。
/// 拆开后 M1（自动第二次请求）只红 T1，M2/M3 只红 T2+T3 —— 判别性可验。
/// </para>
/// <para>
/// <b>属性组合 ≠ 固定单点</b>：T2 三档源序逐位，T3 截断/正常两档对比，
/// 都用逐位相等而不是只比条数。
/// </para>
/// </remarks>
public sealed class ThreeActOrderingTests
{
    [Fact]
    public async Task ATruncatedTurnExecutesNoToolsAndMakesNoSecondRequest()
    {
        var client = new ToolCallScriptClient([
            CallUpdate("call-A", "probe-tool"),
            FinishUpdate(ChatFinishReason.Length),
        ]);
        var agent = new DshAgent(client);

        var updates = await Collect(agent);

        // 本条**只钉单次请求**：`FunctionInvokingChatClient` 的核心行为是
        // 「执行工具后再问一次模型」。正对照：流真的跑过了，不是被废掉。
        // 工具调用确实在场的正对照放到 T2（源序逐位）；finish 不丢放到 T3（两档对比）。
        Assert.NotEmpty(updates);
        Assert.Equal(1, client.StreamRequests);
    }

    [Fact]
    public async Task ToolCallsKeepTheirSourceOrderAndAreNeverTurnedIntoResults()
    {
        // 三档源序逐位；源序不是完成序，外壳不许重排也不许合成结果。
        var client = new ToolCallScriptClient([
            CallUpdate("call-A", "tool"),
            CallUpdate("call-B", "tool"),
            CallUpdate("call-C", "tool"),
            FinishUpdate(ChatFinishReason.ToolCalls),
        ]);
        var agent = new DshAgent(client);

        var updates = await Collect(agent);
        var ids = updates.SelectMany(update => update.Contents)
            .OfType<FunctionCallContent>()
            .Select(call => call.CallId)
            .ToArray();

        // 正对照：三档工具调用真的都在流里（不是「因为没工具所以零执行」）。
        Assert.Equal(new[] { "call-A", "call-B", "call-C" }, ids);
        Assert.DoesNotContain(
            updates.SelectMany(update => update.Contents),
            content => content is FunctionResultContent);
    }

    [Fact]
    public async Task TheShellLeavesToolCallsAloneForBothStopAndLength()
    {
        // 两档属性组合：外壳不因「截断」这一档改写内容或吞掉结束原因。
        var shapes = new List<string>();
        foreach (var finish in new[] { ChatFinishReason.Length, ChatFinishReason.Stop })
        {
            var client = new ToolCallScriptClient([
                CallUpdate("call-X", "probe-tool"),
                FinishUpdate(finish),
            ]);
            var agent = new DshAgent(client);
            var updates = await Collect(agent);

            var call = Assert.Single(updates.SelectMany(update => update.Contents)
                .OfType<FunctionCallContent>());
            Assert.Equal("call-X", call.CallId);
            Assert.DoesNotContain(
                updates.SelectMany(update => update.Contents),
                content => content is FunctionResultContent);
            shapes.Add(call.CallId + "|" + (updates[^1].FinishReason?.ToString() ?? "<null>"));
        }

        Assert.Equal(2, shapes.Count);
        Assert.Equal(shapes[0].Split('|')[0], shapes[1].Split('|')[0]);
        Assert.DoesNotContain("<null>", shapes[0]);
        Assert.DoesNotContain("<null>", shapes[1]);
    }

    private static async Task<List<AgentResponseUpdate>> Collect(DshAgent agent)
    {
        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync("probe"))
        {
            updates.Add(update);
        }

        Assert.NotEmpty(updates);
        return updates;
    }

    private static ChatResponseUpdate CallUpdate(string callId, string name) =>
        new(ChatRole.Assistant, new List<AIContent>
        {
            new FunctionCallContent(callId, name, new Dictionary<string, object?>()),
        });

    private static ChatResponseUpdate FinishUpdate(ChatFinishReason reason) =>
        new() { FinishReason = reason };

    /// <summary>
    /// 脚本化模型流：记录请求次数；第二次请求直接返回空流，
    /// 免得「内置循环」变异把判据拖进无限递归（有界，不靠超时假绿）。
    /// </summary>
    private sealed class ToolCallScriptClient(
        IReadOnlyList<ChatResponseUpdate> updates) : IChatClient
    {
        public int StreamRequests { get; private set; }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            StreamRequests++;
            if (StreamRequests > 1)
            {
                yield break;
            }

            foreach (var update in updates)
            {
                yield return update;
            }

            await Task.CompletedTask;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "the non-streaming path must not be used by the streaming shell");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
