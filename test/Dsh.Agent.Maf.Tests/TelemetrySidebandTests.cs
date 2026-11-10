namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// §342 —— D4 装饰链／遥测旁带性的三条判据（验收 310 / 311）。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **探针先行（§305）**：临时空子类实测 1.28.0 的 <c>AIAgentBuilder</c>
/// 在 MAF 主包（不是 Abstractions），<c>DelegatingAIAgent</c> 无额外抽象成员、
/// <c>InnerAgent</c> 是 protected；<c>Use(A).Use(B).Build()</c> 的链是
/// <c>A &gt; B &gt; inner</c>（第一个 Use 在最外层）。1.23 线的
/// <c>AgentHooks</c>／<c>OpenTelemetryAgent</c>／<c>LoggingAgent</c> 本版本没有。
/// 探针跑完即删。
/// </para>
/// <para>
/// ⚠️ **判重**：全仓此前没有任何 <c>AIAgentBuilder</c>／<c>DelegatingAIAgent</c>／
/// 遥测 sink 实现；`D4` 在差异账里**没有条目**（按不新增号只记于 roadmap）。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉装配形状/嵌套顺序、T2 只钉开与关的
/// 行为事件序列逐位一致、T3 只钉装饰链不吞 inner 的具名拒绝；
/// 每条配成功路径正对照。
/// </para>
/// </remarks>
public sealed class TelemetrySidebandTests
{
    [Fact]
    public void ADecoratorChainNestsInDeclarationOrder()
    {
        var inner = new DshAgent();
        var sink = new InMemoryMafTelemetrySink();

        var enabled = MafTelemetrySideband.Compose(inner, sink, true);
        var disabled = MafTelemetrySideband.Compose(inner, sink, false);

        // 本条**只钉装配形状**：开档恰好一层、内层就是原 agent；关档原样返回。
        var decorator = Assert.IsType<MafTelemetryDecorator>(enabled);
        Assert.Same(inner, decorator.Wrapped);
        Assert.Same(inner, disabled);

        // 验收 310：builder 的声明顺序＝从外到内（探针实测）。
        var built = new AIAgentBuilder(inner)
            .Use(agent => new OuterA(agent))
            .Use(agent => new OuterB(agent))
            .Build();
        Assert.Equal(["OuterA", "OuterB", "DshAgent"], Chain(built));
    }

    [Fact]
    public async Task TelemetryIsASidebandAndNeverChangesBehavior()
    {
        var sink = new InMemoryMafTelemetrySink();
        var inner = new DshAgent(new ScriptedChatClient(["one", "two"]));
        var on = MafTelemetrySideband.Compose(inner, sink, true);
        var off = MafTelemetrySideband.Compose(inner, new InMemoryMafTelemetrySink(), false);

        var offTexts = await Collect(off);
        var onTexts = await Collect(on);

        // 正对照：两档都真的跑出了完整序列。
        Assert.Equal(["one", "two"], offTexts);
        // 本条**只钉旁带性**：开/关遥测，行为事件序列逐条一致。
        Assert.Equal(offTexts, onTexts);
        // 正对照：开档确实在观测，且事件序列本身也逐位可判。
        Assert.Equal(["run:start", "update", "update", "run:end"], sink.Events);
    }

    [Fact]
    public async Task ADecoratorNeverTurnsTheInnerRefusalIntoABehaviorBranch()
    {
        var inner = new DshAgent();
        var sink = new InMemoryMafTelemetrySink();
        var decorated = MafTelemetrySideband.Compose(inner, sink, true);

        // 正对照：未装饰的骨架本来就会抛这条具名拒绝。
        var bare = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await inner.RunAsync("probe"); });

        // 本条**只钉**装饰链不吞异常、不把 inner 的结局变成自己的行为分支。
        var refusal = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await decorated.RunAsync("probe"); });
        Assert.Equal(bare.Message, refusal.Message);
        Assert.Contains("DshAgent.RunCoreAsync", refusal.Message);
    }

    private static IReadOnlyList<string> Chain(AIAgent agent)
    {
        var names = new List<string>();
        AIAgent? cursor = agent;
        while (cursor is not null)
        {
            names.Add(cursor.GetType().Name);
            cursor = cursor switch
            {
                OuterA a => a.Wrapped,
                OuterB b => b.Wrapped,
                _ => null,
            };
        }

        return names;
    }

    private static async Task<List<string>> Collect(AIAgent agent)
    {
        var texts = new List<string>();
        await foreach (var update in agent.RunStreamingAsync("probe"))
        {
            texts.Add(update.Text ?? string.Empty);
        }

        return texts;
    }

    private sealed class OuterA(AIAgent inner) : DelegatingAIAgent(inner)
    {
        public AIAgent Wrapped => InnerAgent;
    }

    private sealed class OuterB(AIAgent inner) : DelegatingAIAgent(inner)
    {
        public AIAgent Wrapped => InnerAgent;
    }

    /// <summary>固定的模型流替身：两个文本 chunk，非流入口带哨兵。</summary>
    private sealed class ScriptedChatClient(IReadOnlyList<string> texts) : IChatClient
    {
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var text in texts)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, text);
            }

            await Task.CompletedTask;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("non-stream sentinel");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
