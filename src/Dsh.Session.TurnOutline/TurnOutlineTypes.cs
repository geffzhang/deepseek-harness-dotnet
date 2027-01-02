namespace Dsh.Session.TurnOutline;

/// <summary>一个已开回合的纲目事实，与客户端已经分页载入到哪里无关（上游 <c>TurnOutlineEntry</c>）。</summary>
/// <param name="Turn">宿主赋予的回合号（<c>turn/start</c> 载荷）。</param>
/// <param name="Seq">
/// 这个回合的 <c>turn/start</c> 事件序号——把窗口往回分页到这个序号就会载入整个回合。
/// </param>
/// <param name="Prompt">有界的首条人类提示预览（一行）；合格提示落定之前是空串。</param>
/// <param name="Response">有界的最终回复预览（至多三行）；回合带着助手文本结束之前是空串。</param>
public sealed record TurnOutlineEntry(long Turn, SessionSeq Seq, string Prompt, string Response);

/// <summary>
/// 折叠状态：已服务的条目加上开着那个回合的回复草稿（上游 <c>TurnOutlineState</c>）。
/// </summary>
/// <param name="Turns">已开回合，按回合号严格递增。</param>
/// <param name="Draft">开着回合里最新一条带文本助手消息的预览；回合外是空串。</param>
/// <remarks>
/// <para>
/// <b>草稿在 <c>turn/end</c> 才提交。</b> 视图只投影 <see cref="Turns"/>；只改草稿的折叠
/// 保持 <see cref="Turns"/> 列表的引用，于是按引用闸门的变化流在回合边界之间保持安静。
/// </para>
/// </remarks>
public sealed record TurnOutlineState(IReadOnlyList<TurnOutlineEntry> Turns, string Draft)
{
    /// <summary>空日志的初始状态（上游 <c>EMPTY_OUTLINE</c>）。</summary>
    public static TurnOutlineState Empty { get; } = new([], "");
}
