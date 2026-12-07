namespace Dsh.Agent.Maf;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>dsh 的遥测旁带（D4）：只观测，不作为行为分支的判定点。</summary>
/// <remarks>
/// <para>
/// 设计文档 <c>07-agent-runtime-maf.md</c> D4：MAF 的装饰链只用于
/// 日志／OTel／调试观测；dsh 的**行为契约事件**走 <c>Dsh.Cordis</c> 五模式
/// （serial／bail／waterfall 的短路与环绕语义由那边锁定）。
/// 本类的装饰器因此只 <c>Record</c>，不吞 update、不改文本、不吞异常。
/// </para>
/// <para>
/// ⚠️ 1.28.0 里 <c>AIAgentBuilder</c> 在 MAF **主包**
/// （<c>Microsoft.Agents.AI</c>），不在 Abstractions；1.23 线的
/// <c>AgentHooks</c>／<c>OpenTelemetryAgent</c>／<c>LoggingAgent</c>
/// 在本版本 XML 里都不存在。本仓因此自建最小旁带装饰器
/// （继承 <c>DelegatingAIAgent</c>）并照 builder 的声明顺序装配。
/// </para>
/// <para>
/// ⚠️ **探针先行（§342）**：空子类实测 <c>DelegatingAIAgent</c> 无额外抽象成员、
/// <c>InnerAgent</c> 是 <c>protected</c>（外部读不到，需由装饰器自己暴露）；
/// <c>Use(A).Use(B).Build()</c> 的链是 <c>A &gt; B &gt; inner</c>
/// ——**第一个 Use 在最外层**。
/// </para>
/// </remarks>
public interface IMafTelemetrySink
{
    /// <summary>记一条观测事件（旁带，不参与行为判定）。</summary>
    void Record(string eventName);

    /// <summary>已记录事件的快照。</summary>
    IReadOnlyList<string> Events { get; }
}

/// <summary>进程内的观测事件收集器。</summary>
public sealed class InMemoryMafTelemetrySink : IMafTelemetrySink
{
    private readonly List<string> _events = [];

    /// <inheritdoc />
    public void Record(string eventName) => _events.Add(eventName);

    /// <inheritdoc />
    public IReadOnlyList<string> Events => _events.ToArray();
}

/// <summary>只记录流式回合边界、不改变任何行为的旁带装饰器。</summary>
public sealed class MafTelemetryDecorator(AIAgent inner, IMafTelemetrySink sink)
    : DelegatingAIAgent(inner)
{
    /// <summary>被装饰的下一层（<c>InnerAgent</c> 是 protected，由本类显式暴露）。</summary>
    public AIAgent Wrapped => InnerAgent;

    /// <inheritdoc />
    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        sink.Record("run:start");
        var response = await base
            .RunCoreAsync(messages, session, options, cancellationToken)
            .ConfigureAwait(false);
        sink.Record("run:end");
        return response;
    }

    /// <inheritdoc />
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        sink.Record("run:start");

        await foreach (var update in base
                           .RunCoreStreamingAsync(messages, session, options, cancellationToken)
                           .ConfigureAwait(false))
        {
            sink.Record("update");
            yield return update;
        }

        sink.Record("run:end");
    }
}

/// <summary>按声明顺序装配旁带装饰链（开／关遥测的显式入口）。</summary>
public static class MafTelemetrySideband
{
    /// <summary>开档用 <c>AIAgentBuilder</c> 装一层旁带装饰器；关档原样返回 inner。</summary>
    public static AIAgent Compose(AIAgent inner, IMafTelemetrySink sink, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(sink);

        if (!enabled)
        {
            return inner;
        }

        return new AIAgentBuilder(inner)
            .Use(agent => new MafTelemetryDecorator(agent, sink))
            .Build();
    }
}
