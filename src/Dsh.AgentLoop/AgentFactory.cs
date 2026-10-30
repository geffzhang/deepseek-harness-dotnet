namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Session;

/// <summary>一次会话生命周期为什么开始（上游 <c>SessionStartSource</c>）。</summary>
/// <remarks>
/// <para>
/// <b>封闭枚举，不是开放字符串。</b> 上游把它声明成四个字面量的联合，没有任何包往里加值；
/// 而 §180 的 <c>SessionActivity.Kind</c> 用开放字符串，是因为那一族**设计上**可扩展。
/// 两者的差别不在"进不进日志"，在"有没有第二个声明者"。
/// </para>
/// <para>
/// <b>它不进日志、也没有线格式契约。</b> 只出现在 <c>agent/created</c> 的载荷里，
/// 那条是注册表事件、不是会话事件——所以这里可以安心用枚举，
/// 而 <c>ArchivedTurnEnd</c> 那类落盘字面量必须逐字节照抄。
/// </para>
/// </remarks>
public enum SessionStartSource
{
    /// <summary>播种出来的新会话（配置启动时就是这一种）。</summary>
    Startup,

    /// <summary>在已持久化的会话上恢复。</summary>
    Resume,

    /// <summary>清空历史之后接着跑。</summary>
    Clear,

    /// <summary>压缩历史之后接着跑。</summary>
    Compact,
}

/// <summary>通过注册表工厂**创建**一个代理的选项（上游 <c>CreateAgentOptions</c>）。</summary>
/// <remarks>
/// <para>
/// <b>只到"身份 ＋ 运行时父"这两格（<c>C258</c>）。</b> 上游还有 <c>meta</c>／<c>inheritedEventCount</c>／
/// <c>seed</c>／<c>agentOptions</c>／<c>signal</c>／<c>setup</c> 六格，全部是**工厂那一侧**的组装输入，
/// 一条注册表判据都不碰它们。先写六格等于给没有调用方的 API 留位置，
/// 与 `C246` 拒绝加 `WaterfallAsync` 是同一条理由——等 `agent-loop` 那一片真要用时再补，
/// 那时它会有自己的判据。
/// </para>
/// <para>
/// <b><see cref="ParentAgent"/> 是运行时所有权，与调用方上下文是两件事。</b> 前者进选项，
/// 后者走 <see cref="AgentRegistry.CreateAsync"/> 的第一个参数：一个代理可以在 A 的上下文里
/// 被创建、却属于 B（或者谁都不属于，即根代理）。
/// </para>
/// </remarks>
public sealed record CreateAgentOptions
{
    /// <summary>活着的代理／会话身份（两者共用同一个值）。</summary>
    public required SessionId SessionId { get; init; }

    /// <summary>运行时父代理；省略表示这是一个根代理。</summary>
    public IAgent? ParentAgent { get; init; }
}

/// <summary>通过注册表工厂**恢复**一个代理的选项（上游 <c>ResumeAgentOptions</c>）。</summary>
/// <remarks>
/// <b>恢复与创建共用同一套所有权语义</b>：父代理在选项里，调用方上下文在参数里。
/// 持久化的 <c>parentSession</c> 谱系与这里的运行时父无关——一个恢复出来的分叉照样可以是根。
/// </remarks>
public sealed record ResumeAgentOptions
{
    /// <summary>要装载的持久化会话 id（装载后它同时是活代理的 id）。</summary>
    public required SessionId ResumeSessionId { get; init; }

    /// <summary>运行时父代理；省略表示这是一个根代理。</summary>
    public IAgent? ParentAgent { get; init; }
}

/// <summary>一个被拥有的代理加上它的销毁能力（上游 <c>AgentHandle</c>）。</summary>
/// <remarks>
/// <para>
/// <b>销毁是能力，不是便利。</b> 只有拿到这个句柄的消费者才能拆掉这个代理；
/// 工厂提供方之所以也算结构性拥有者，是因为被作用域化的代理依赖它的服务 API——
/// 提供方卸载时会停掉并排空它造出来的每一个活句柄。
/// </para>
/// <para>
/// <b><c>ctx.agents.get(id)</c> 只给裸代理。</b> 句柄只交给"创建它的那个消费者"，
/// 其他人（包括配置启动造出来的代理）拿不到销毁能力。
/// </para>
/// </remarks>
public sealed record AgentHandle(IAgent Agent, Func<Task> Dispose);

/// <summary>
/// 代理创建工厂：由实现驱动的那一侧（`@deepseek-ai/dsh-agent-loop`）通过
/// <see cref="AgentRegistry.SetFactory"/> 提供给注册表。
/// </summary>
/// <remarks>
/// <para>
/// <b>它留在 <c>agents</c> 的契约上，是为了让消费者不必依赖具体实现包。</b> 上游把这句话写在注释里：
/// ACP 桥这一层要能对着 <c>ctx.agents</c> 编程，而不是对着 <c>dsh-agent-loop</c>。
/// </para>
/// <para>
/// <b>注册表传给你的是**调用方**的上下文。</b> 实现必须把事务与生命周期挂到那个 owner 上，
/// **不能**从自己注册时的上下文反推所有权——这两者在"谁调的 create"与"谁注册的工厂"不同时
/// 会分叉，而分叉时按注册上下文归因是静默错的。
/// </para>
/// </remarks>
public interface AgentFactory
{
    /// <summary>在调用方给的会话 id 上创建一个新代理。</summary>
    /// <param name="ownerCtx">带着 <c>create</c> 调用方 fiber 与作用域的上下文；事务与活句柄都归它。</param>
    /// <param name="options">身份、可选运行时父。</param>
    /// <returns>两次创建公告都完成之后的活句柄。</returns>
    Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options);

    /// <summary>在一个已持久化的会话上恢复代理。</summary>
    /// <param name="ownerCtx">带着 <c>resume</c> 调用方 fiber 与作用域的上下文。</param>
    /// <param name="options">持久化身份、可选运行时父。</param>
    /// <returns>两次创建公告都完成之后的活句柄。</returns>
    Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options);
}
