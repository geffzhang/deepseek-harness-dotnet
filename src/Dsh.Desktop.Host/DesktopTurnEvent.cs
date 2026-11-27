namespace Dsh.Desktop.Host;

using Dsh.Tools;

/// <summary>
/// 一轮对话交给视图层的事件（`C399` / P2.2b）。
/// </summary>
/// <remarks>
/// <para>
/// <b>封闭并集，一支一种卡片。</b> 上游的会话事件是可扩展的 `object`，视图层对着它写
/// `if (某字段 == "tool/result")` 会不断长出"这一支忘了处理"的洞。这里把界面真正看得见的那几支
/// 收成一个封闭集合：加上一支事例就要改这个声明，而编译器会指出所有没处理它的地方。
/// </para>
/// <para>
/// <b>实时与回放走同一条渲染路径。</b> 这五支都从同一个 `DesktopTurnRunner` 出来——
/// 实时订阅 `agent/assistant-stream` 与 `session/event`，回放时喂同一组事件即可。
/// 与 `22-octopus-reference.md` 的 `IsReplay` 是同一条判断，只是这一片还没有回放入口。
/// </para>
/// </remarks>
public union DesktopTurnEvent(
    DesktopTurnEvent.StreamStarted,
    DesktopTurnEvent.TextDelta,
    DesktopTurnEvent.ToolCall,
    DesktopTurnEvent.ToolResult,
    DesktopTurnEvent.Completed)
{
    /// <summary>模型开始一次尝试（第一个 chunk 之前）。</summary>
    /// <param name="Turn">回合号。</param>
    /// <param name="Step">步号。</param>
    public sealed record StreamStarted(long Turn, long Step);

    /// <summary>一段文本增量（上游 chunk 的 `text-delta`）。</summary>
    /// <param name="Text">这一段的正文（不累加；视图自己决定要不要拼接）。</param>
    public sealed record TextDelta(string Text);

    /// <summary>模型请求调用一个工具。</summary>
    /// <param name="Name">工具名。</param>
    /// <param name="Arguments">参数的原始 JSON 文本（与落盘的那一格**逐字一致**）。</param>
    public sealed record ToolCall(string Name, string Arguments);

    /// <summary>一次工具调用的回执。</summary>
    /// <param name="Name">工具名。</param>
    /// <param name="Card">收窄后的卡片；工具没有呈现回调时为 <see langword="null"/>。</param>
    public sealed record ToolResult(string Name, ToolResultView? Card);

    /// <summary>这一轮结束（回合的终态事件已经落盘）。</summary>
    public sealed record Completed();
}
