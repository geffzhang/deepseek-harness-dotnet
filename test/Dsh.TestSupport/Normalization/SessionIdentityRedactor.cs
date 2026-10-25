namespace Dsh.TestSupport.Normalization;

using System.Globalization;
using System.Text.RegularExpressions;
using Dsh.TestSupport.Json;

/// <summary>
/// 关系保持的身份脱敏：把易变的不透明 id 换成类型化序号 token。
/// </summary>
/// <remarks>
/// <para>
/// 移植自 <c>packages/test-support/session-snapshot/src/identity.ts</c>（135 行）。
/// 与 <see cref="SessionNormalizer"/> 的 legacy 模式是两套东西，别混：
/// </para>
/// <list type="bullet">
/// <item><description>
/// legacy 是"**形状**匹配"：任何 UUID 都变 <c>{{sessionId}}</c>。简单，但把
/// "A 和 B 是同一个 id" 这个关系抹掉了。
/// </description></item>
/// <item><description>
/// 本类是"**关系**保持"：主日志与子日志**一起**过一遍，同一个 id 拿到同一个 token，
/// 于是 <c>{{session:1}}</c> 在哪两处出现是可以断言的。父会话引用子会话的链路因此还能验证。
/// </description></item>
/// </list>
/// <para>
/// 三个传入判定不能省：① 会话头的 <c>id</c> 无条件收（它是本次运行的招牌）；
/// ② <c>commandId</c> / <c>rpcId</c> 无条件收（哪怕不含 UUID——它们是生成物而非人名）；
/// ③ 其余只收"看起来就是易变 id"的（含 UUID 片段、以 16 位十六进制结尾、或已经是老 token）。
/// 第三条是关键：不然 <c>name: "weather"</c> 也会被编上号，夹具就再也看不出那是哪个工具了。
/// </para>
/// </remarks>
public static class SessionIdentityRedactor
{
    private enum IdentityKind
    {
        Session,
        Message,
        Approval,
        Workflow,
        Command,
        Rpc,
        Retry,
        Id,
    }

    /// <summary>
    /// 用同一套 token 表脱敏一组会话日志（主日志在前、子日志在后）。
    /// </summary>
    /// <param name="logs">同一场景的会话 JSONL 夹具，按主、子顺序。</param>
    /// <returns>紧凑 JSONL，输出顺序与输入一一对应；尾部换行与输入保持一致。</returns>
    public static string[] RedactSessionSnapshotIds(IReadOnlyList<string> logs)
    {
        ArgumentNullException.ThrowIfNull(logs);

        var parsed = new List<ParsedLog>(logs.Count);
        foreach (var log in logs)
        {
            parsed.Add(ParseLog(log));
        }

        var tokenByValue = new Dictionary<string, string>(StringComparer.Ordinal);
        var insertionOrder = new List<string>();
        var nextByKind = new Dictionary<IdentityKind, int>();

        void Claim(JsonValue? candidate, IdentityKind kind, bool always = false)
        {
            if (candidate is not JsonString text
                || text.Value.Length == 0
                || tokenByValue.ContainsKey(text.Value))
            {
                return;
            }

            if (!always && !IsRedactedCandidate(text.Value))
            {
                return;
            }

            var canonical = JsPatterns.CanonicalIdentityToken.Match(text.Value);
            if (canonical.Success)
            {
                // 已经是规范 token：只推进该类型的计数器，保证后续新 id 不会撞号。
                var canonicalKind = ParseKind(canonical.Groups[1].Value);
                var ordinal = int.Parse(canonical.Groups[2].Value, CultureInfo.InvariantCulture);
                nextByKind[canonicalKind] = Math.Max(nextByKind.GetValueOrDefault(canonicalKind), ordinal);
                tokenByValue[text.Value] = text.Value;
                insertionOrder.Add(text.Value);
                return;
            }

            var next = nextByKind.GetValueOrDefault(kind) + 1;
            nextByKind[kind] = next;
            tokenByValue[text.Value] = $"{{{{{KindName(kind)}:{next}}}}}";
            insertionOrder.Add(text.Value);
        }

        foreach (var log in parsed)
        {
            if (log.Records.Count > 0
                && log.Records[0] is JsonObject header
                && header.GetString("type") == "session")
            {
                Claim(header.Get("id"), IdentityKind.Session, always: true);
            }
        }

        void Collect(JsonValue value, string? recordType)
        {
            if (value is JsonString text)
            {
                foreach (Match match in JsPatterns.MessageReference.Matches(text.Value))
                {
                    Claim(new JsonString(match.Groups[1].Value), IdentityKind.Message);
                }

                foreach (Match match in JsPatterns.AnonymousUserReference.Matches(text.Value))
                {
                    Claim(new JsonString(match.Groups[1].Value), IdentityKind.Id);
                }

                return;
            }

            if (value is JsonArray array)
            {
                foreach (var item in array.Items)
                {
                    Collect(item, recordType);
                }

                return;
            }

            if (value is not JsonObject instance)
            {
                return;
            }

            if (MessageId(instance) is { } identified)
            {
                Claim(new JsonString(identified), IdentityKind.Message);
            }

            foreach (var member in instance.Members)
            {
                var key = member.Key;
                if (recordType is "approval/asked" or "approval/decided")
                {
                    if (key == "id")
                    {
                        Claim(member.Value, IdentityKind.Approval);
                    }
                }
                else if (key == "commandId")
                {
                    Claim(member.Value, IdentityKind.Command, always: true);
                }
                else if (key == "rpcId")
                {
                    Claim(member.Value, IdentityKind.Rpc, always: true);
                }
                else if (key == "retryId")
                {
                    Claim(member.Value, IdentityKind.Retry);
                }
                else if (key == "runId")
                {
                    Claim(member.Value, IdentityKind.Workflow);
                }
                else if (JsPatterns.IdentityKey.IsMatch(key))
                {
                    Claim(member.Value, IdentityKind.Id);
                }

                // 注意传的是 recordType 而不是 key：嵌套层的身份判定仍然按**记录类型**走。
                Collect(member.Value, recordType);
            }
        }

        foreach (var log in parsed)
        {
            foreach (var record in log.Records)
            {
                if (record is JsonObject instance
                    && instance.GetString("type") == "feedback/message-put"
                    && instance.Get("data") is JsonObject data
                    && data.Get("item") is JsonObject item)
                {
                    Claim(item.Get("version"), IdentityKind.Id);
                }

                Collect(record, record is JsonObject typed ? typed.GetString("type") : null);
            }
        }

        // 长串先替换：短 id 是长 id 的子串时，先换短的会把长 id 撕成碎片。
        // 稳定排序（OrderByDescending）保证等长 id 按首次出现顺序处理。
        var replacements = insertionOrder
            .OrderByDescending(value => value.Length)
            .Select(value => new KeyValuePair<string, string>(value, tokenByValue[value]))
            .ToList();

        JsonValue Replace(JsonValue value)
        {
            switch (value)
            {
                case JsonString text:
                {
                    if (tokenByValue.TryGetValue(text.Value, out var exact))
                    {
                        return new JsonString(exact);
                    }

                    var output = text.Value;
                    foreach (var pair in replacements)
                    {
                        output = JsText.ReplaceAll(output, pair.Key, pair.Value);
                    }

                    return new JsonString(output);
                }

                case JsonArray array:
                {
                    var items = new List<JsonValue>(array.Count);
                    foreach (var item in array.Items)
                    {
                        items.Add(Replace(item));
                    }

                    return new JsonArray(items);
                }

                case JsonObject instance:
                {
                    var output = JsonObject.Create();
                    foreach (var member in instance.Members)
                    {
                        output.Set(member.Key, Replace(member.Value));
                    }

                    return output;
                }

                default:
                    return value;
            }
        }

        var result = new string[parsed.Count];
        for (var index = 0; index < parsed.Count; index++)
        {
            var log = parsed[index];
            var content = string.Join(
                '\n', log.Records.Select(record => JsJsonWriter.ToCompactJson(Replace(record))));
            result[index] = log.TrailingNewline ? content + "\n" : content;
        }

        return result;
    }

    private static ParsedLog ParseLog(string log)
    {
        ArgumentNullException.ThrowIfNull(log);

        var records = new List<JsonValue>();
        foreach (var line in JsText.SplitOnLineBreaks(log))
        {
            if (!JsText.IsBlank(line))
            {
                records.Add(JsonValue.Parse(line));
            }
        }

        return new ParsedLog(records, log.EndsWith('\n'));
    }

    /// <summary>
    /// 复现上游的 <c>messageId()</c> 判定：只有"有 id、有 role、content 是数组、source 是对象"才算消息。
    /// </summary>
    /// <remarks>
    /// 四道闸门都得过。<c>source</c> 那一条最容易被当成多余——它正是把"消息"与
    /// "恰好也叫 id 的别的对象"区分开的东西。
    /// </remarks>
    private static string? MessageId(JsonObject value) =>
        value.GetString("id") is { } id
        && value.GetString("role") is not null
        && value.Get("content") is JsonArray
        && value.Get("source") is JsonObject
            ? id
            : null;

    private static bool IsRedactedCandidate(string value) =>
        JsPatterns.UuidFragment.IsMatch(value)
        || JsPatterns.ShortJobId.IsMatch(value)
        || JsPatterns.LegacyIdentityToken.IsMatch(value)
        || JsPatterns.CanonicalIdentityToken.IsMatch(value);

    private static IdentityKind ParseKind(string name) => name switch
    {
        "session" => IdentityKind.Session,
        "message" => IdentityKind.Message,
        "approval" => IdentityKind.Approval,
        "workflow" => IdentityKind.Workflow,
        "command" => IdentityKind.Command,
        "rpc" => IdentityKind.Rpc,
        "retry" => IdentityKind.Retry,
        _ => IdentityKind.Id,
    };

    private static string KindName(IdentityKind kind) => kind switch
    {
        IdentityKind.Session => "session",
        IdentityKind.Message => "message",
        IdentityKind.Approval => "approval",
        IdentityKind.Workflow => "workflow",
        IdentityKind.Command => "command",
        IdentityKind.Rpc => "rpc",
        IdentityKind.Retry => "retry",
        _ => "id",
    };

    private sealed record ParsedLog(List<JsonValue> Records, bool TrailingNewline);
}
