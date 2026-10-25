namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>v4 里"fork 生成的未开始结果"的身份与文案校验（上游 <c>fork-result.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>只认 <c>forked-tool-result-</c> 开头的那些。</b> 别的 <c>tool/result</c> 一律提前返回——
/// 这条校验不打算成为"工具结果通用校验"，它是给 fork 造出来的那批补上"身份必须自证"。
/// </para>
/// <para>
/// <b>两种身份的差别是序号的方向。</b> 追加的结果（<c>surfaceOp: 'append'</c>）用**自己的**
/// 序号当后缀，且不许带 <c>sourceEventSeqs</c>；替换旧节点的结果（<c>op:'replace'</c>）
/// 保留**被替换那一份**的序号，所以后缀必须严格小于自己的 <c>seq</c>，并且
/// <c>sourceEventSeqs</c> 恰好一项、就是那个后缀。
/// </para>
/// <para>
/// <b>文案与身份一起被守。</b> <c>error.name</c> 必须是 <c>ToolNotStartedError</c>、
/// <c>isError</c> 必须是 <c>true</c>、内容必须是恰好一个 <c>text</c> 块——上游连
/// "不是开始就失败"的解释文字都不许换。名字改一个字，用户在日志里看到的诊断就跟
/// 现在这一代对不上了。
/// </para>
/// </remarks>
public static class V4ForkResult
{
    private const string IdentityPrefix = "forked-tool-result-";

    /// <summary>校验 fork 生成的 not-started 结果，不改它的身份与文案。</summary>
    /// <param name="row">逻辑事件，或物理事件行。</param>
    /// <exception cref="SessionFormatException">身份或形状不合法。</exception>
    public static void AssertV4ForkResult(SessionJsonValue? row)
    {
        if (row is not SessionJsonObject record || record.Get("type") is not SessionJsonString { Value: "tool/result" })
        {
            return;
        }

        if (record.Get("data") is not SessionJsonObject data)
        {
            return;
        }

        var error = data.Get("error");
        var message = data.Get("message");
        if (error is not SessionJsonObject failure
            || failure.Get("code") is not SessionJsonString { Value: "TOOL_NOT_STARTED" }
            || message is not SessionJsonObject body
            || body.Get("id") is not SessionJsonString idText)
        {
            return;
        }

        var id = idText.Value;
        if (!id.StartsWith(IdentityPrefix, StringComparison.Ordinal))
        {
            return;
        }

        var source = body.Get("source");
        var callId = (source as SessionJsonObject)?.Get("callId");
        var prefix = IdentityPrefix + ReleasedV0Js.JsString(callId) + "-";
        var suffix = id.Length >= prefix.Length ? id[prefix.Length..] : string.Empty;
        var operation = record.Get("surfaceOp");
        var replacement = operation is SessionJsonObject operationBody
            && operationBody.Get("op") is SessionJsonString { Value: "replace" };
        var wellFormed = TrySequence(suffix, out var sequence);
        var content = body.Get("content");
        var text = content is SessionJsonArray { Items.Count: 1 } single ? single.Items[0] : null;
        var sourceEventSeqs = record.Get("sourceEventSeqs");
        var seq = record.Get("seq");

        if (callId is not SessionJsonString
            || !id.StartsWith(prefix, StringComparison.Ordinal)
            || !wellFormed
            || !PlacementHolds(replacement, seq, sequence)
            || failure.Get("name") is not SessionJsonString { Value: "ToolNotStartedError" }
            || (!replacement && (sourceEventSeqs is not null || operation is not SessionJsonString { Value: "append" }))
            || (replacement && !SingleReference(sourceEventSeqs, sequence))
            || body.Get("role") is not SessionJsonString { Value: "tool" }
            || body.Get("isError") is not SessionJsonBoolean { Value: true }
            || !V4Js.SameValue(body.Get("toolCallId"), callId)
            || source is not SessionJsonObject producer
            || producer.Get("kind") is not SessionJsonString { Value: "tool" }
            || text is not SessionJsonObject block
            || block.Get("type") is not SessionJsonString { Value: "text" }
            || block.Get("text") is not SessionJsonString)
        {
            throw new SessionFormatException("invalid V4 not-started fork result");
        }
    }

    private static bool PlacementHolds(bool replacement, SessionJsonValue? seq, double sequence) =>
        seq is SessionJsonNumber value && (replacement ? sequence < value.Value : sequence == value.Value);

    private static bool SingleReference(SessionJsonValue? references, double sequence) =>
        references is SessionJsonArray { Items.Count: 1 } list
        && list.Items[0] is SessionJsonNumber reference
        && reference.Value == sequence;

    private static bool TrySequence(string suffix, out double sequence)
    {
        sequence = double.NaN;
        if (suffix.Length == 0 || (suffix.Length > 1 && suffix[0] == '0'))
        {
            return false;
        }

        foreach (var character in suffix)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return double.TryParse(
            suffix,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out sequence)
            && sequence <= SessionFormatJson.MaxSafeInteger;
    }
}
