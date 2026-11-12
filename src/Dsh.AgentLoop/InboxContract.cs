namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>代理待处理输入的完整取值（上游 <c>InboxState</c>）。</summary>
/// <param name="NextTurn">逐个回合消费的排队提示。</param>
/// <param name="NextStep">下一个步边界消费的输入。</param>
/// <remarks>
/// <para>
/// <b>两条列表的先后是契约，不是排版。</b> <c>claim</c> 的产出顺序是
/// "先 next-step，再那条排队的 turn"；重复身份的报错文案取的是**先撞上的那一条**，
/// 而扫描顺序是**整份状态的自然顺序**（<c>next-turn</c> 恒在前、<c>next-step</c> 恒在后，
/// 与这次改的是哪一条无关）。这两处都靠这里的字段顺序说清楚。
/// </para>
/// <para>
/// <b>它是"读一次"的快照，不是活视图。</b> 上游 <c>stateOf</c> 返回的是投影内部那个活对象，
/// 读两次可能拿到两个不同的值；本仓的状态是 JSON 树，读一次就解码一份新的。
/// 差别登记的落点是 `C238`（每次读要解码 ⇒ 别在热路径上每步都读整份）。
/// </para>
/// </remarks>
public sealed record InboxState(IReadOnlyList<UserMessage> NextTurn, IReadOnlyList<UserMessage> NextStep)
{
    /// <summary>两条都空的取值。</summary>
    /// <remarks>
    /// <b>这是一份只读常量，不能当"初始状态"用。</b> 投影单元的 <c>Init</c> 必须每次造新的
    /// JSON 树——把一个共享的可变 <c>JsonNode</c> 交给两个会话，改一个等于改全部。
    /// </remarks>
    public static InboxState Empty { get; } = new([], []);
}

/// <summary>代理的待处理输入（上游 <c>Inbox</c> 契约）。</summary>
/// <remarks>
/// <para>
/// <b>每一次改动都先落日志、再发通知。</b> 上游把这条写在事件映射的注释里：
/// "The session-projection registry applies the committed event before
/// <c>Session.append()</c> returns; Inbox live notifications follow that commit."
/// 于是监听器读到投影状态时，那条改动已经在里面了（B3.2 的第一条与第四条判据判的就是它）。
/// </para>
/// <para>
/// <b>坐标归一化只在写侧做一次。</b> <c>splice</c> 收的是调用方给的原始坐标
/// （可以是负数、可以越界），落进日志的永远是归一化之后的
/// <see cref="AgentInboxSplicedEvent.Start"/>；读侧（折叠）只认归一化过的值，
/// 越界一律按"这条日志坏了"拒。
/// </para>
/// </remarks>
public interface IInbox
{
    /// <summary>逐个回合消费的排队提示。</summary>
    IReadOnlyList<UserMessage> NextTurn { get; }

    /// <summary>下一个步边界消费的输入。</summary>
    IReadOnlyList<UserMessage> NextStep { get; }

    /// <summary>两条列表里是否有活。</summary>
    bool HasPending { get; }

    /// <summary>把两条列表都清空，按<b>先 next-step 后 next-turn</b> 的顺序落两条取消事件。</summary>
    void Clear();

    /// <summary>取走这一步该用的那一批。</summary>
    /// <param name="target">这次边界是否也消费一条排队的回合。</param>
    /// <param name="turn">这批消息归哪个回合。</param>
    /// <returns>先是 next-step 的全部，再（可选）那条排队的 turn。</returns>
    IReadOnlyList<UserMessage> Claim(InboxTarget target, long turn);

    /// <summary>往一条列表尾部追加一条消息。</summary>
    /// <param name="target">目标列表。</param>
    /// <param name="message">消息。</param>
    void Append(InboxTarget target, UserMessage message);

    /// <summary>往一条列表头部插入一条消息。</summary>
    /// <param name="target">目标列表。</param>
    /// <param name="message">消息。</param>
    void Prepend(InboxTarget target, UserMessage message);

    /// <summary>按身份就地替换一条待处理消息。</summary>
    /// <param name="messageId">被替换消息的身份。</param>
    /// <param name="newMessage">新消息。</param>
    /// <returns>那条消息是否还在待处理队列里。</returns>
    bool Replace(MessageId messageId, UserMessage newMessage);

    /// <summary>按身份删掉一条待处理消息。</summary>
    /// <param name="messageId">身份。</param>
    /// <returns>那条消息是否还在待处理队列里。</returns>
    bool Remove(MessageId messageId);

    /// <summary>按数组语义改动一条列表，并把归一化后的结果落进日志。</summary>
    /// <param name="target">目标列表。</param>
    /// <param name="start">起点；负数从尾部数。</param>
    /// <param name="deleteCount">最多删几条。</param>
    /// <param name="inserted">插进这个位置的消息。</param>
    /// <returns>这次改动删掉的消息。</returns>
    IReadOnlyList<UserMessage> Splice(
        InboxTarget target,
        int start,
        int deleteCount,
        IReadOnlyList<UserMessage> inserted);
}

/// <summary>代理级通知的去处（上游 <c>agentEvents(ctx, agent)</c> 的 <c>emit</c> 那一半）。</summary>
/// <remarks>
/// <para>
/// <b>只暴露 <c>emit</c>，因为这一片只用得到它。</b> 上游同一个对象上还有 <c>serial</c> 与
/// <c>waterfall</c>（串行、可被拦截的分发），它们属于循环本体与工具调用那几片；
/// 现在就把三个方法都声明出来，等于给两个**没有任何调用点**的方法留下"已经接好了"的假象。
/// </para>
/// <para>
/// <b>载荷是"消息 ＋ 可选的回合号"。</b> 上游载荷恒带 <c>agent</c> 主体并按 carrier 过滤监听器；
/// 本仓还没有 <c>Agent</c> 类型（B3.5），于是这里只送消息与回合号（`C239`）。
/// ⚠️ 【§381 时效标注】上两句是 §215 的时点理由，按 §337 留作历史：<c>Agent</c> 类型与
/// <see cref="AgentEvents"/> 早已落地（§238／§250），<c>AgentEventDispatch</c> 自 §381 起
/// 把主体盖进强类型载荷。本接口的方法签名仍是"消息 ＋ 可选回合号"，是<b>为了让调用方
/// 填不了主体</b>（<c>C250</c>），不是因为造不出主体。仍缺的两格是 carrier 过滤与
/// <c>threw</c>／<c>rejected</c> 两句失败日志（<c>C251</c> 明确取舍保留
/// <c>EmitContained</c> 的 <c>failed</c> ＋ 全量异常）。
/// ⚠️ 【§382 时效标注】上两句按 §337 留作历史：carrier 过滤已在 §382 落地
/// （<c>AgentEventDispatch</c> 改用 <c>AgentEvents.Carrier(agent).Admits</c> 过滤后的上下文，
/// 失败通道与文案一字没动 ⇒ 与 <c>C251</c> 无关，不需要授权）；
/// <c>C239</c> 只剩 <c>threw</c>／<c>rejected</c> 一格，需用户授权才可推翻 <c>C251</c>。
/// </para>
/// </remarks>
public interface IAgentEventDispatch
{
    /// <summary>发一条代理级通知；监听器的异常**不影响**调用方。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="message">消息。</param>
    /// <param name="turn">回合号；只有 <c>claimed</c> 带它。</param>
    void Emit(string name, UserMessage message, long? turn = null);
}
