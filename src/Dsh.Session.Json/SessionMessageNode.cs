namespace Dsh.Session.Json;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>消息与 <see cref="JsonNode"/> 之间的桥：投影单元的状态是 JSON 树，而消息的可写形状在本层。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要它。</b> 投影状态按契约必须是 JSON 纯值（<c>ProjectionUnit</c> 的 <c>JsonNode</c>），
/// 而 <c>inbox</c> 的状态里装的是完整的 <see cref="UserMessage"/>；消息的落盘形状
/// （<c>role</c>/<c>id</c>/<c>content</c>/<c>source</c> 那一套）只有本层知道。
/// 上游没有这一层，因为那边的状态就是活对象、进日志时直接 <c>JSON.stringify</c>。
/// </para>
/// <para>
/// <b>⚠️ 实现是"渲染成文本再解析"，不是逐字段手抄。</b> 手抄一份字段映射意味着同一套形状有两份实现，
/// 而两份实现漂开的症状是"日志里的消息和投影里的消息字段顺序/取值不同"——两边单看都说得通。
/// 走文本很慢（每次编码两趟解析），但**形状的唯一真源**留在 <c>MessageJson</c> / <c>MessageReader</c>。
/// 代价登记在 `C238`：这是本仓独有的一次往返，等有人需要高频调用时再换直连实现，
/// 那时要补的是"两条路产出逐字节相同"的判据。
/// </para>
/// <para>
/// <b>键序由 <c>MessageJson</c> 决定，不在这里重排。</b> 投影状态会进检查点、进而进缓存行；
/// 两份"逐值相同、字节不同"的状态会让 <c>Object.is</c> 那一族判据与持久化对拍同时变味。
/// </para>
/// </remarks>
public static class SessionMessageNode
{
    /// <summary>把一条消息编成投影状态里能放的 JSON 树。</summary>
    /// <param name="message">消息。</param>
    /// <returns>与落盘形状逐字节一致的 JSON 树。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> 为 <see langword="null"/>。</exception>
    public static JsonNode Encode(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return JsonNode.Parse(SessionJsonText.Render(MessageJson.Encode(message)))
            ?? throw new InvalidOperationException("message JSON rendered to a null node");
    }

    /// <summary>把投影状态里的一棵 JSON 树读回成用户角色消息。</summary>
    /// <param name="node">JSON 树。</param>
    /// <param name="label">诊断主语（出错时指到调用方的位置）。</param>
    /// <returns>消息。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="SessionFormatException">这棵树不是一条合法的用户消息。</exception>
    public static UserMessage ReadUser(JsonNode node, string label)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(label);

        return MessageReader.ReadUser(SessionJsonText.Parse(node.ToJsonString()), label);
    }
}
