namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>一次未提交的系统提示词表面操作（上游 <c>SystemPromptCommit</c>）。</summary>
/// <param name="Message">
/// 渲染好的提示词，或空内容：空的**头**表示"这一节不记提示词"，空的**尾**是休眠的。
/// </param>
/// <param name="SurfaceOp">
/// 新系统节点走 <see cref="SurfaceOp.Append"/>，其余情况是"替换掉某一个存活系统节点"。
/// </param>
/// <param name="SourceEventSeqs">
/// 替换时被遮蔽的那个节点；追加时为 <see langword="null"/>。
/// </param>
/// <remarks>
/// <para>
/// <b>上游把它写成 <c>intent: SurfaceIntent&lt;'system/message'&gt;</c>，本仓拆成两个字段。</b>
/// 上游那个条件类型的作用是"追加时 <c>sourceEventSeqs</c> 根本不可写"；
/// 本仓没有条件类型，于是用"替换时才有值"的约定表达同一件事。
/// </para>
/// <para>
/// <b>本仓不检查这两者是否配套</b>——检查在 <c>Session.Append</c> 那边（表面层）。
/// 在投影这一层提前拦会让两份判据打架，而真正说话算数的是表面层。
/// </para>
/// </remarks>
public sealed record SystemPromptCommit(
    SystemMessage Message,
    SurfaceOp SurfaceOp,
    IReadOnlyList<SessionSeq>? SourceEventSeqs = null);

/// <summary>一次提示词决策所依据的请求序列事实（上游 <c>SystemPromptDecisionInput</c>）。</summary>
/// <param name="InHistory">
/// 本次尝试的预备路由是否把**后面那条** <c>system</c> 消息当作有效提示词。
/// </param>
/// <param name="StartsSeries">
/// 提示词接纳是否必须重整：pre-step 监听器声明了新序列、上次请求之后表面变过，
/// 或者在没有工具更新支持的路由上装配出的工具变了。
/// </param>
/// <remarks>
/// <b>两个位都不是"提示词变了"，而是"这条路由还能不能接着用缓存"。</b> 写反任一位的症状
/// 都不是报错：<paramref name="InHistory"/> 写成恒 <see langword="false"/> ⇒ 每次请求都替换头节点；
/// <paramref name="StartsSeries"/> 写成恒 <see langword="false"/> ⇒ 新序列的第一条提示词被追加成
/// 第二个系统节点，于是那一步的请求里带着**两段**提示词。
/// </remarks>
public readonly record struct SystemPromptDecisionInput(bool InHistory, bool StartsSeries);

/// <summary>
/// 决定渲染好的系统提示词怎么落到表面上，但**不拥有那次提交**
/// （上游 <c>packages/core/agent-loop/src/runtime-context.ts</c> 的 <c>SystemPromptProjection</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>第一条提示词（哪怕是空的）占住表面节点 0。</b> 后续的规则分两路：
/// 能读历史的连续序列在**缓存历史之后**追加变过的非空文本；不能读历史的路由、断裂的序列、
/// 或被清空的提示词则把第一个系统节点归一化、并把后面还活着的节点清空。
/// **休眠的空尾既不提供有效文本，也不要求反复替换。**
/// </para>
/// <para>
/// <b>一个系统节点的 <c>text</c> 是三态，不是两态。</b>
/// <c>""</c> —— 内容块列表为空（休眠）；<see langword="null"/> —— 活着但**读不出**一句话
/// （多块、或唯一的块不是文本）；非空串 —— 就是那句话。
/// 只有 <c>""</c> 算休眠：把 <see langword="null"/> 也算休眠，多块提示词和推理块节点就会
/// 永远留在表面上，而它们派生成**没有内容**的消息——模型看到的请求里会多出空系统节点。
/// </para>
/// <para>
/// <b>返回顺序是契约的一部分。</b> 归一化那一支先清尾、**再**改头：调用方按顺序逐条提交，
/// 而尾部那条替换会把节点换成空内容，头部那条把节点 0 换掉——两者互不重叠，
/// 但"谁先"在返回的列表里看得见，判据就钉在列表顺序上。
/// </para>
/// </remarks>
public sealed class SystemPromptProjection
{
    private readonly Session _session;

    /// <summary>构造一个读取 <paramref name="session"/> 表面状态的投影。</summary>
    /// <param name="session">系统提示词落在它的表面与日志里。</param>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    public SystemPromptProjection(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>把有效文本与留存节点同预备路由、序列事实对齐。</summary>
    /// <param name="rendered">完整渲染后的系统提示词；没有提示词生效时为 <c>""</c>。</param>
    /// <param name="input">这一步的路由能力与序列事实。</param>
    /// <returns>按顺序排列的逐节点更新；空列表表示不需要任何更新。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rendered"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>空列表与"一条空内容更新"是两件事。</b> 空列表 = 表面已经对了；一条空内容更新 =
    /// 要往日志里再写一条把某个节点清空的事件。把前者写成后者会让每个空闲步都写一条事件，
    /// 把后者写成前者会让提示词清不掉。两条路径各有判据
    /// （<c>project(...) == []</c> 与 <c>message.content == []</c>）。
    /// </remarks>
    public IReadOnlyList<SystemPromptCommit> Project(string rendered, SystemPromptDecisionInput input)
    {
        ArgumentNullException.ThrowIfNull(rendered);

        var nodes = SystemNodes();
        if (nodes.Count == 0)
        {
            return [Append(rendered)];
        }

        var head = nodes[0];

        // 有效提示词是**最后一个**还活着的节点，不是头。差一位的后果：连续序列里第二次改
        // 提示词时，拿头（旧文本）去比新文本，于是每次都追加一个新的系统节点。
        var latest = head;
        for (var index = nodes.Count - 1; index >= 0; index--)
        {
            if (nodes[index].Text is not "")
            {
                latest = nodes[index];
                break;
            }
        }

        if (!input.InHistory || input.StartsSeries || rendered.Length == 0)
        {
            var updates = new List<SystemPromptCommit>();
            for (var index = 1; index < nodes.Count; index++)
            {
                if (nodes[index].Text is not "")
                {
                    updates.Add(Replace(nodes[index].Seq, ""));
                }
            }

            // ⚠️ 这里比的是 `string?` 与 `string`。头节点的 text 可能是 null（多块/非文本），
            // `null != "v1"` 为真 ⇒ 会被换成一句真文本。写 `head.Text == rendered` 会把这一格
            // 判成"不用改"，于是多块提示词永远归一化不了。
            if (!string.Equals(head.Text, rendered, StringComparison.Ordinal))
            {
                updates.Add(Replace(head.Seq, rendered));
            }

            return updates;
        }

        if (string.Equals(latest.Text, rendered, StringComparison.Ordinal))
        {
            return [];
        }

        return [Append(rendered)];
    }

    /// <summary>表面上还活着的 <c>system/message</c> 节点，按表面顺序。</summary>
    /// <returns>节点序号与它的一句话文本（或 <see langword="null"/>）。</returns>
    private List<SystemNode> SystemNodes()
    {
        var nodes = new List<SystemNode>();
        foreach (var seq in _session.Surface.Nodes)
        {
            // 表面上的序号可能指向一条**非系统**消息（用户消息、压缩摘要…），也可能指向
            // 一条已经不在日志里的号（`EventAt` 返回 null）。两者在这里一律跳过——
            // 上游判的是 `event?.type !== 'system/message'`。
            if (_session.EventAt(seq) is not SystemMessageEvent system)
            {
                continue;
            }

            // ⚠️ 空内容列表与"读不出一句话"必须分开：前者休眠，后者活着但需要被归一化。
            var content = system.Message.Content;
            nodes.Add(new SystemNode(seq, content.Count == 0 ? "" : TextOf(system.Message)));
        }

        return nodes;
    }

    /// <summary>一条消息唯一那个文本块的内容；不是"恰好一个文本块"时为 <see langword="null"/>。</summary>
    /// <param name="message">消息。</param>
    /// <returns>那句话，或 <see langword="null"/>。</returns>
    private static string? TextOf(Message message) =>
        message.Content is [TextBlock { Text: var text }] ? text : null;

    /// <summary>造一条"追加一个新系统节点"的操作。</summary>
    /// <param name="text">提示词。</param>
    /// <returns>未提交的操作。</returns>
    private static SystemPromptCommit Append(string text) =>
        new(Messages.CreateSystemMessage(text), SurfaceOp.Append);

    /// <summary>造一条"把某个系统节点换成这段文本"的操作。</summary>
    /// <param name="seq">被替换的节点（它必须还在表面上）。</param>
    /// <param name="text">替换成的文本；<c>""</c> 表示清空这个节点。</param>
    /// <returns>未提交的操作。</returns>
    private static SystemPromptCommit Replace(SessionSeq seq, string text) =>
        new(Messages.CreateSystemMessage(text), SurfaceOp.Replace(seq, seq), [seq]);

    /// <summary>一个存活系统节点的序号与它读得出的一句话。</summary>
    /// <param name="Seq">节点序号。</param>
    /// <param name="Text"><c>""</c> = 休眠；<see langword="null"/> = 活着但读不出；其余 = 那句话。</param>
    private readonly record struct SystemNode(SessionSeq Seq, string? Text);
}
