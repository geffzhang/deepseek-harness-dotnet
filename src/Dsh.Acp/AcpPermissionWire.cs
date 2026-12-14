namespace Dsh.Acp;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// <c>session/request_permission</c> 的 wire 形状：出站参数与入站应答。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>packages/acp/acp/src/index.ts:164-176</c> 只写了一个对象字面量与一句
/// <c>({ outcome }) =&gt; ...</c>。这里不另造选项词表：选项由
/// <see cref="AcpPermissionPolicy.AdvertisedOptions"/> 给，映射由
/// <see cref="AcpPermissionPolicy.Map"/> 判；这一层只管 JSON 形状。
/// </para>
/// <para>
/// <b>应答形状不认识就失败关闭。</b> ACP SDK 在正常路径会给
/// <c>{ outcome: { outcome: 'selected', optionId } }</c> 或
/// <c>{ outcome: { outcome: 'cancelled' } }</c>；任何别的形状抛协议错误，
/// 由 <see cref="AcpPermissionPolicy.RequestAsync"/> 的 catch 归一成
/// <see cref="Dsh.Session.ApprovalOutcome.Unavailable"/>。但 <b>selected 里的自由字符串
/// 选项 id 不在这里判</b>——交给 Map，未知 id 归 rejected，不归 unavailable。
/// </para>
/// </remarks>
public static class AcpPermissionWire
{
    /// <summary>上游 methods.client.session.requestPermission 的字面量。</summary>
    public const string RequestMethod = "session/request_permission";

    private const string OutcomeCancelledWire = "cancelled";
    private const string OutcomeSelectedWire = "selected";

    /// <summary>把一次提问投影成上游 <c>RequestPermissionRequest</c> 的 JSON 参数。</summary>
    public static JsonObject ToRequestParameters(AcpPermissionPolicy.AcpPermissionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // ⚠️ 不用 JsonArray.Add<T>(T)：它在 AOT 下带 RequiresDynamicCode，
        // 本仓 IsAotCompatible + 警告即错误，必须按 AcpConfigOptionWire 的既有写法
        // 先投影成 JsonNode?[] 再构造。
        return new JsonObject
        {
            ["sessionId"] = request.SessionId.ToString(),
            ["toolCall"] = new JsonObject
            {
                ["toolCallId"] = request.ToolCallId.ToString(),
            },
            ["options"] = new JsonArray(
                request.Options.Select(ToJsonOption).Cast<JsonNode?>().ToArray()),
        };
    }

    private static JsonObject ToJsonOption(AcpPermissionPolicy.AcpPermissionOption option) => new()
    {
        ["optionId"] = option.OptionId,
        ["name"] = option.Name,
        ["kind"] = option.Kind,
    };

    /// <summary>把客户端响应的 <c>result</c> 解析成权限应答。</summary>
    /// <exception cref="AcpRequestException">响应形状不在上游联合里。</exception>
    public static AcpPermissionPolicy.AcpPermissionAnswer ParseAnswer(JsonNode? result)
    {
        if (result is not JsonObject envelope
            || envelope["outcome"] is not JsonObject outcome
            || outcome["outcome"] is not JsonValue kind)
        {
            throw Invalid();
        }

        if (kind.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid();
        }

        var spelling = kind.GetValue<string>();
        if (string.Equals(spelling, OutcomeCancelledWire, StringComparison.Ordinal))
        {
            return new AcpPermissionPolicy.AcpPermissionAnswer(
                AcpPermissionPolicy.AcpPermissionOutcome.Cancelled);
        }

        if (string.Equals(spelling, OutcomeSelectedWire, StringComparison.Ordinal)
            && outcome["optionId"] is JsonValue optionId
            && optionId.GetValueKind() == JsonValueKind.String)
        {
            return new AcpPermissionPolicy.AcpPermissionAnswer(
                AcpPermissionPolicy.AcpPermissionOutcome.Selected,
                optionId.GetValue<string>());
        }

        throw Invalid();
    }

    private static AcpRequestException Invalid() =>
        AcpProtocolError.InvalidParams("invalid session/request_permission response");
}
