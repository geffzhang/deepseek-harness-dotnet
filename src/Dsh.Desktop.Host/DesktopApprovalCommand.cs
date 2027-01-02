namespace Dsh.Desktop.Host;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// 聊天侧拥有的审批明细（§1217，上游 <c>ui-chat</c> 的 <c>ApprovalCommand</c>）：
/// 从与审批关联的**运行中**工具调用的参数里取出命令文本，作为待决卡片的明细。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游是注册在 <c>conversation.approval.detail</c> 子槽里的一支组件</b>：
/// 用当前聊天快照在节点里找 <c>kind === 'tool-call'</c>、根未定稿（<c>phase === 'start'</c>）、
/// <c>root.callId === callId</c> 的那一支，再用 <c>commandOf(root.argsRaw)</c> 解析参数里的
/// <c>command</c> 字符串；找不到、参数不是合法 JSON 对象、字段不是字符串都返回缺席（不渲染明细区）。
/// 本仓把它落成纯规则：视图从会话事件流里按同一身份把运行中的工具调用挑出来（§1217 给
/// <see cref="DesktopTurnEvent.ToolCall"/> 与 <see cref="DesktopTurnEvent.ToolResult"/> 补了
/// <c>CallId</c>），再交给同一个解析规则。
/// </para>
/// <para>
/// <b>只认「已派发、未回执」的调用。</b> 上游节点在结果到达后转成 <c>tool-result</c> 根
/// （<c>kind in root</c>），不再算 <c>phase === 'start'</c>，于是已结算的调用不再给明细；
/// 本仓的等价物就是 <see cref="DesktopTurnEvent.ToolResult"/> 到场后把该 callId 的条目撤掉。
/// </para>
/// </remarks>
public static class DesktopApprovalCommand
{
    /// <summary>
    /// 从一次工具调用的原始参数 JSON 里取 <c>command</c> 字符串。
    /// </summary>
    /// <param name="argsRaw">模型产出的原始 JSON 文本。</param>
    /// <returns>命令文本；参数缺席、非法 JSON、不是对象或 <c>command</c> 不是字符串时为
    /// <see langword="null"/>（空串仍算字符串，按上游 <c>typeof === 'string'</c> 原样返回）。</returns>
    public static string? CommandOf(string? argsRaw)
    {
        if (string.IsNullOrEmpty(argsRaw))
        {
            return null;
        }

        try
        {
            var parsed = JsonNode.Parse(argsRaw);
            return parsed is JsonObject args
                && args.TryGetPropertyValue("command", out var node)
                && node is JsonValue value
                && value.TryGetValue<string>(out var command)
                    ? command
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 在当前聊天快照（会话事件按到达序）里解析与 <paramref name="callId"/> 关联的运行中工具调用的命令。
    /// </summary>
    /// <param name="events">会话事件快照（实时与回放同一条流）。</param>
    /// <param name="callId">待决票据关联的工具调用标识。</param>
    /// <returns>关联调用仍在运行且参数带字符串 <c>command</c> 时为命令文本；否则
    /// <see langword="null"/>（上游 <c>ApprovalCommand</c> 返回 null 的分支：无关联、已结算、参数无命令）。</returns>
    public static string? DetailFor(IEnumerable<DesktopTurnEvent> events, string? callId)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (string.IsNullOrEmpty(callId))
        {
            return null;
        }

        var running = false;
        string? argsRaw = null;
        foreach (var evt in events)
        {
            switch (evt)
            {
                case DesktopTurnEvent.ToolCall call
                    when string.Equals(call.CallId, callId, StringComparison.Ordinal):
                    running = true;
                    argsRaw = call.Arguments;
                    break;
                case DesktopTurnEvent.ToolResult result
                    when string.Equals(result.CallId, callId, StringComparison.Ordinal):
                    running = false;
                    argsRaw = null;
                    break;
            }
        }

        return running ? CommandOf(argsRaw) : null;
    }
}
