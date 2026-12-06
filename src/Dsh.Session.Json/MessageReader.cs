namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>把落盘 JSON 读回消息家族：消息、内容块、来源、附件引用。</summary>
/// <remarks>
/// <para>
/// <b>五个角色各有一个入口，而不是一个"按 role 分派"的入口。</b> 因为没有角色的
/// <c>Message</c> 在 C# 里不存在——五个子类各自钉死了 <c>Role</c>，也各自收窄了可接受的
/// <c>source</c>。于是"事件类型 → 消息子类"这条对应关系必须在读的时候就用上：
/// 先按事件类型选入口，再去核日志里写的 <c>role</c> 对不对。
/// </para>
/// <para>
/// <b>这里是"两个事实源"最后共存的地方。</b> 日志里同时写了 <c>role</c> 与 <c>source.kind</c>，
/// 而有的子类只有一处能装：<see cref="SystemMessage"/> 的来源固定是
/// <see cref="SystemPromptMessageSource"/>，<see cref="ToolResultMessage"/> 的调用 id
/// 同时出现在 <c>toolCallId</c> 与 <c>source.callId</c> 两处。构造完这两条消息之后，
/// 第二份事实就没人记得了——所以不一致必须在这一层当场拒，等到校验层再发现就已经太晚。
/// 文案照上游 <c>assertMessageEventShape</c> 逐字抄，好让两边的诊断可以对照。
/// </para>
/// </remarks>
internal static class MessageReader
{
    /// <summary>四个 <c>source.kind</c> 字面量。</summary>
    /// <remarks>
    /// <b>写一侧不需要这张表（它直接取 <see cref="MessageSource.Kind"/>），读一侧必须有。</b>
    /// 一条 <c>switch</c> 的标签得是编译期常量，而 <c>Kind</c> 是实例上的计算属性。
    /// 两处于是存在漂移风险，用 <c>MessageReaderTests</c> 里那张"四种来源的 <c>Kind</c> 与这里逐字相等"
    /// 的用例钉住——这正是本仓对"同一条规则必须有第二份实现"的一贯要求。
    /// </remarks>
    private static class Kinds
    {
        internal const string User = "user";
        internal const string SystemPrompt = "system-prompt";
        internal const string Tool = "tool";
        internal const string Model = "model";
    }

    /// <summary>读一条用户消息（<c>user/message</c> 的载荷**就是**它）。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>用户消息。</returns>
    internal static UserMessage ReadUser(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " message");
        RequireRole(source, MessageRoles.User, subject);

        return new UserMessage(
            ReadId(source, subject),
            ReadContent(source, subject),
            ReadSource(source, subject));
    }

    /// <summary>读一条 developer 消息。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>developer 消息。</returns>
    internal static DeveloperMessage ReadDeveloper(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " message");
        RequireRole(source, MessageRoles.Developer, subject);

        return new DeveloperMessage(
            ReadId(source, subject),
            ReadContent(source, subject),
            ReadSource(source, subject));
    }

    /// <summary>读一条系统消息。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>系统消息。</returns>
    /// <exception cref="SessionFormatException">角色或来源不是 <c>system</c>/<c>system-prompt</c>。</exception>
    internal static SystemMessage ReadSystem(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " message");
        RequireRole(source, MessageRoles.System, subject);

        var declared = ReadSource(source, subject);
        if (declared is not SystemPromptMessageSource)
        {
            throw new SessionFormatException($"{subject} message must have system-prompt source");
        }

        return new SystemMessage(ReadId(source, subject), ReadContent(source, subject));
    }

    /// <summary>读一条助手消息。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>助手消息。</returns>
    /// <exception cref="SessionFormatException">角色或来源不是 <c>assistant</c>/<c>model</c>。</exception>
    internal static AssistantMessage ReadAssistant(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " message");
        RequireRole(source, MessageRoles.Assistant, subject);

        if (ReadSource(source, subject) is not ModelMessageSource model)
        {
            throw new SessionFormatException($"{subject} message must have model source");
        }

        return new AssistantMessage(ReadId(source, subject), ReadContent(source, subject), model);
    }

    /// <summary>读一条工具结果消息。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>工具结果消息。</returns>
    /// <exception cref="SessionFormatException">角色、来源或两个调用 id 不一致。</exception>
    /// <remarks>
    /// <b>两个调用 id 必须相等，而本仓只留一个。</b> 日志里 <c>toolCallId</c> 在消息上、
    /// <c>callId</c> 在来源上——上游两处都读、两处都核对；本仓
    /// <see cref="ToolResultMessage"/> 从 <c>toolCallId</c> 造来源，于是
    /// <c>source.callId</c> 在构造之后就没地方放了。<paramref name="subject"/> 里的
    /// 那条 <c>has mismatched tool call ids</c> 因此只能在这一层判。
    /// </remarks>
    internal static ToolResultMessage ReadToolResult(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " message");
        RequireRole(source, MessageRoles.Tool, subject);

        if (ReadSource(source, subject) is not ToolMessageSource declared)
        {
            throw new SessionFormatException($"{subject} message must have tool source");
        }

        var toolCallId = new ToolCallId(
            SessionJsonRead.Text(SessionJsonRead.Required(source, "toolCallId", subject + " message"), subject + " message toolCallId"));

        if (declared.CallId != toolCallId)
        {
            throw new SessionFormatException($"{subject} message has mismatched tool call ids");
        }

        // isError 是那六处"存在即 true"的**反例**：上游类型写的是 `isError?: boolean`，
        // 但工厂要求必填并原样写出，真实日志里这个键恒在。读一侧按"必填布尔"收。
        var isError = SessionJsonRead.Flag(
            SessionJsonRead.Required(source, "isError", subject + " message"),
            subject + " message isError");

        return new ToolResultMessage(ReadId(source, subject), ReadContent(source, subject), toolCallId, isError);
    }

    /// <summary>读一组内容块。</summary>
    /// <param name="source">消息对象。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>内容块列表。</returns>
    internal static IReadOnlyList<ContentBlock> ReadContent(SessionJsonObject source, string subject)
    {
        var items = SessionJsonRead.Array(
            SessionJsonRead.Required(source, "content", subject + " message"),
            subject + " message content");

        var blocks = new List<ContentBlock>(items.Count);
        foreach (var item in items)
        {
            blocks.Add(ReadBlock(item, subject));
        }

        return blocks;
    }

    /// <summary>读一个内容块。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>内容块。</returns>
    /// <exception cref="NotSupportedException">块类型不在已移植的七种之内。</exception>
    /// <remarks>
    /// <b>认不出的 <c>type</c> 当场抛，不猜。</b> <see cref="ContentBlock"/> 在上游是可合并扩展的
    /// 联合，插件能加自己的块；本仓的七个子类是封闭的（`C153`）。猜一个形状读进来，
    /// 会让"这段历史是什么"取决于本构建的猜测——而它下次还会写回去。
    /// </remarks>
    internal static ContentBlock ReadBlock(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " content block");
        var type = SessionJsonRead.Text(
            SessionJsonRead.Required(source, "type", subject + " content block"),
            subject + " content block type");

        return type switch
        {
            ContentBlockTypes.Text => new TextBlock(
                SessionJsonRead.Text(SessionJsonRead.Required(source, "text", subject), subject + " text")),

            ContentBlockTypes.Reasoning => new ReasoningBlock(
                SessionJsonRead.Text(SessionJsonRead.Required(source, "text", subject), subject + " reasoning")),

            ContentBlockTypes.Image => new ImageBlock(
                ReadImageAttachment(SessionJsonRead.Required(source, "attachment", subject), subject),
                SessionJsonRead.Materialized(source, "offloaded")),

            ContentBlockTypes.File => new FileBlock(
                ReadFileAttachment(SessionJsonRead.Required(source, "attachment", subject), subject)),

            ContentBlockTypes.ToolCall => new ToolCallBlock(
                new ToolCallId(SessionJsonRead.Text(SessionJsonRead.Required(source, "id", subject), subject + " tool call id")),
                SessionJsonRead.Text(SessionJsonRead.Required(source, "name", subject), subject + " tool call name"),
                SessionJsonRead.Text(SessionJsonRead.Required(source, "arguments", subject), subject + " tool call arguments")),

            ContentBlockTypes.ToolAddition => ReadToolAddition(source, subject),
            ContentBlockTypes.ToolRemoval => new ToolRemovalBlock(ReadToolName(source, subject)),

            _ => throw new NotSupportedException(
                $"content block type \"{type}\" is not bridged; refusing to read a half-understood row"),
        };
    }

    /// <summary>读一个消息来源。</summary>
    /// <param name="source">消息对象。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>来源。</returns>
    /// <exception cref="NotSupportedException">来源类型不在已移植的四种之内。</exception>
    /// <remarks>
    /// <b><c>replayState</c> 缺席与为 <c>null</c> 都读成 <see langword="null"/>。</b>
    /// 写一侧同样把 <see langword="null"/> 当缺席——这条对称是刻意的：上游那个字段的类型是
    /// <c>unknown</c>，生产者从不写 <c>null</c>，所以"显式 null"与"没写"在任何一份真实日志里
    /// 都是同一件事，不给它单独开一条判据。
    /// </remarks>
    internal static MessageSource ReadSource(SessionJsonObject source, string subject)
    {
        var declared = SessionJsonRead.Object(
            SessionJsonRead.Required(source, "source", subject + " message"),
            subject + " message source");
        var kind = SessionJsonRead.Text(
            SessionJsonRead.Required(declared, "kind", subject + " message source"),
            subject + " message source kind");
        var form = ReadForm(declared, subject);

        return kind switch
        {
            Kinds.User => form is null
                ? ReadUserSource(declared)
                : throw new SessionFormatException(
                    $"{subject} user message source cannot carry a form"),

            Kinds.SystemPrompt => form is null
                ? SystemPromptMessageSource.Instance
                : throw new SessionFormatException(
                    $"{subject} system-prompt message source cannot carry a form"),

            // 上游 working-directory 通知只有 kind（C315）。读侧必须认出它，
            // 否则重放后 `is WorkingDirectoryMessageSource` 会静默变成假。
            WorkingDirectoryMessageSource.KindValue => form is null
                ? WorkingDirectoryMessageSource.Instance
                : throw new SessionFormatException(
                    $"{subject} working-directory message source cannot carry a form"),

            Kinds.Tool => new ToolMessageSource(new ToolCallId(
                SessionJsonRead.Text(
                    SessionJsonRead.Required(declared, "callId", subject + " message source"),
                    subject + " message source callId"))),

            Kinds.Model => new ModelMessageSource(
                SessionJsonRead.Text(SessionJsonRead.Required(declared, "provider", subject), subject + " message source provider"),
                SessionJsonRead.Text(SessionJsonRead.Required(declared, "model", subject), subject + " message source model"),
                SessionJsonRead.Optional(declared, "replayState") is { } replayState
                    ? SessionJsonRead.ToClr(replayState)
                    : null),

            // **核心自己产出的 kind**（上游 `agent-loop/runtime-context.ts` 用 `declare module`
            // 混进 MessageSourceMap）。它的字段面就是 `form` + 该 form 要的字段，没有别的。
            RuntimeContextMessageSource.KindValue => new RuntimeContextMessageSource { Form = form },

            // 只把上游完整的 relay 形状提升为强类型；其他形状仍原样保留。
            "agent-message" when form is RelayMessageSourceForm && declared.Count == 3
                && SessionJsonRead.Optional(declared, "senderSessionId") is SessionJsonString sender =>
                new AgentMessageSource(sender.Value),

            "subagent-settled" when form is NoticeMessageSourceForm notice && declared.Count == 4
                && SessionJsonRead.Optional(declared, "senderSessionId") is SessionJsonString child =>
                new SubagentSettledMessageSource(notice.Summary, child.Value),

            // 同上：核心自己产出的 kind，字段面就是 `form` + 该 form 要的字段。
            // 少了这一支它会被读成不透明来源——字节还在，但"这是一条切模型通知"就没了，
            // 而读侧的 `is ModelSelectionMessageSource` 会静默变成假。
            ModelSelectionMessageSource.KindValue => new ModelSelectionMessageSource { Form = form },

            // 同上：`user-approval` 也是核心自己产出的 kind，字段面就是 `form` + 该 form 要的字段。
            UserApprovalMessageSource.KindValue => new UserApprovalMessageSource { Form = form },

            // 同上：`tool-registry` 也是核心自己产出的 kind（上游 `packages/core/tools` 用
            // `declare module` 混进 MessageSourceMap）。少了这一支它会被读成不透明来源——
            // 字节还在，但"这是一条工具变更通知"就没了。
            ToolRegistryMessageSource.KindValue => new ToolRegistryMessageSource { Form = form },

            // **本仓自己会产出的形状**（v4 的 `plugin:<name>`）：剥前缀造子类，不是"外来 kind"。
            _ when kind.StartsWith(PluginMessageSource.KindPrefix, StringComparison.Ordinal) =>
                new PluginMessageSource(kind[PluginMessageSource.KindPrefix.Length..]) { Form = form },

            // 上游 MessageSourceMap 是**开放**接口，二十来个包各自声明私有 kind。本仓不逐个建模，
            // 但也不丢：整段对象原样留着（见 `OpaqueMessageSource`）。`kind` 与 `form` 仍然精确，
            // 所以消费方的 `source.Kind == "goal"` 这类判断照样成立。
            _ => DecodeOrOpaque(kind, declared, form),
        };
    }

    private static MessageSource ReadUserSource(SessionJsonObject declared)
    {
        if (declared.Count == 1) return UserMessageSource.Instance;

        var zone = declared.Get("clientTimeZone");
        var principal = declared.Get("principal");
        if (declared.Get("rpcId") is SessionJsonString rpcId
            && zone is null or SessionJsonString && principal is null or SessionJsonObject
            && declared.Count == 2 + (zone is null ? 0 : 1) + (principal is null ? 0 : 1))
        {
            return new BrowserPromptSource(rpcId.Value, (zone as SessionJsonString)?.Value,
                principal is null ? null : System.Text.Json.JsonElement.Parse(SessionJsonText.Render(principal)));
        }

        return new OpaqueMessageSource(Kinds.User, SessionJsonText.Render(declared));
    }

    /// <summary>先问插件来源注册表；没注册才回落到保形的 <see cref="OpaqueMessageSource"/>。</summary>
    private static MessageSource DecodeOrOpaque(
        string kind, SessionJsonObject declared, MessageSourceForm? form) =>
        MessageSourceCodecs.TryDecode(kind, declared, form, out var registered)
            ? registered
            : new OpaqueMessageSource(kind, SessionJsonText.Render(declared)) { Form = form };

    /// <summary>读生产者声明的 <c>form</c> 与它要求的字段。</summary>
    /// <param name="declared">来源对象。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>声明的 form；没有声明时为 <see langword="null"/>。</returns>
    /// <exception cref="SessionFormatException">form 不在词汇表里，或它要的字段缺失/多余。</exception>
    /// <remarks>
    /// <b><c>sections</c> 与 <c>summary</c> 的"该在不在、不该在却在"在这里判，而不是靠调用方自觉。</b>
    /// 少了它们，模型就只能表达"这是个 snapshot"却丢掉了那张快照——那正是"半懂的日志"。
    /// </remarks>
    private static MessageSourceForm? ReadForm(SessionJsonObject declared, string subject)
    {
        if (SessionJsonRead.Optional(declared, "form") is not { } value)
        {
            return null;
        }

        var form = SessionJsonRead.Text(value, subject + " message source form");
        var sections = SessionJsonRead.Present(declared, "sections");
        var summary = SessionJsonRead.Present(declared, "summary");

        if (form != "snapshot" && sections)
        {
            throw new SessionFormatException(
                $"{subject} message source sections require snapshot form");
        }

        if (form != "notice" && summary)
        {
            throw new SessionFormatException(
                $"{subject} message source summary requires notice form");
        }

        return form switch
        {
            "instructions" => InstructionsMessageSourceForm.Instance,
            "catalog" => CatalogMessageSourceForm.Instance,
            "relay" => RelayMessageSourceForm.Instance,
            "recall" => RecallMessageSourceForm.Instance,
            "snapshot" => new SnapshotMessageSourceForm(ReadSections(declared, subject)),
            "notice" => new NoticeMessageSourceForm(
                SessionJsonRead.Text(
                    SessionJsonRead.Required(declared, "summary", subject + " message source"),
                    subject + " message source summary")),
            _ => throw new SessionFormatException(
                $"{subject} message source form \"{form}\" is not a known context form"),
        };
    }

    private static IReadOnlyList<ContextSnapshotSection> ReadSections(
        SessionJsonObject declared,
        string subject)
    {
        var sections = SessionJsonRead.Array(
            SessionJsonRead.Required(declared, "sections", subject + " message source"),
            subject + " message source sections");
        var result = new List<ContextSnapshotSection>(sections.Count);
        for (var index = 0; index < sections.Count; index++)
        {
            var label = $"{subject} message source sections[{index}]";
            var section = SessionJsonRead.Object(sections[index], label);
            result.Add(new ContextSnapshotSection(
                SessionJsonRead.Text(SessionJsonRead.Required(section, "name", label), label + " name"),
                SessionJsonRead.Text(SessionJsonRead.Required(section, "text", label), label + " text")));
        }

        return result;
    }

    private static ToolAdditionBlock ReadToolAddition(SessionJsonObject source, string subject)
    {
        // 上游那条判据的措辞是 "tool-addition must omit inline tool definitions"。
        // 本仓的 ToolAdditionBlock 只有一个工具名，装不下内联定义，所以这必须是硬拒：
        // 宽容地忽略那个键，等于把"这份日志里曾经有过一份定义"这件事抹掉。
        if (SessionJsonRead.Present(source, "tool"))
        {
            throw new SessionFormatException($"{subject} tool-addition must omit inline tool definitions");
        }

        return new ToolAdditionBlock(ReadToolName(source, subject));
    }

    private static string ReadToolName(SessionJsonObject source, string subject) =>
        SessionJsonRead.Text(SessionJsonRead.Required(source, "toolName", subject), subject + " toolName");

    private static MessageId ReadId(SessionJsonObject source, string subject) => new(
        SessionJsonRead.Text(SessionJsonRead.Required(source, "id", subject + " message"), subject + " message id"));

    private static void RequireRole(SessionJsonObject source, string expected, string subject)
    {
        var role = SessionJsonRead.Text(
            SessionJsonRead.Required(source, "role", subject + " message"),
            subject + " message role");

        if (!string.Equals(role, expected, StringComparison.Ordinal))
        {
            throw new SessionFormatException($"{subject} message must have role \"{expected}\"");
        }
    }

    private static ImageAttachmentRef ReadImageAttachment(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " image attachment");

        ImageDimensions? original = null;
        if (SessionJsonRead.Optional(source, "originalDimensions") is { } dimensions)
        {
            var box = SessionJsonRead.Object(dimensions, subject + " originalDimensions");
            original = new ImageDimensions(
                SessionJsonRead.Int32(SessionJsonRead.Required(box, "width", subject), subject + " originalDimensions width"),
                SessionJsonRead.Int32(SessionJsonRead.Required(box, "height", subject), subject + " originalDimensions height"));
        }

        return new ImageAttachmentRef(
            new AttachmentId(SessionJsonRead.Text(SessionJsonRead.Required(source, "attachmentId", subject), subject + " attachmentId")),
            ReadMediaType(SessionJsonRead.Text(SessionJsonRead.Required(source, "mediaType", subject), subject + " mediaType")),
            SessionJsonRead.Integer(SessionJsonRead.Required(source, "bytes", subject), subject + " bytes"),
            SessionJsonRead.Int32(SessionJsonRead.Required(source, "width", subject), subject + " width"),
            SessionJsonRead.Int32(SessionJsonRead.Required(source, "height", subject), subject + " height"),
            SessionJsonRead.Optional(source, "name") is { } name ? SessionJsonRead.Text(name, subject + " name") : null,
            original);
    }

    private static FileAttachmentRef ReadFileAttachment(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " file attachment");

        return new FileAttachmentRef(
            new AttachmentId(SessionJsonRead.Text(SessionJsonRead.Required(source, "attachmentId", subject), subject + " attachmentId")),
            SessionJsonRead.Text(SessionJsonRead.Required(source, "name", subject), subject + " name"),
            SessionJsonRead.Integer(SessionJsonRead.Required(source, "bytes", subject), subject + " bytes"));
    }

    /// <summary>把 <c>image/png</c> 这类拼写读回枚举。</summary>
    /// <param name="wire">wire 拼写。</param>
    /// <returns>媒体类型。</returns>
    /// <exception cref="SessionFormatException">认不出的拼写。</exception>
    /// <remarks>
    /// <b>写一侧的映射是 <see cref="ImageMediaTypes"/> 的扩展方法，读一侧必须自己写回来。</b>
    /// 没有做成"查一遍四种枚举值比字符串"是因为那会对每个值调一次 <c>ToWire</c>；
    /// 一条 <c>switch</c> 把四个拼写摊开，反而更容易看出"加了第五种媒体类型时哪里要动"。
    /// </remarks>
    private static ImageMediaType ReadMediaType(string wire) => wire switch
    {
        "image/png" => ImageMediaType.Png,
        "image/jpeg" => ImageMediaType.Jpeg,
        "image/webp" => ImageMediaType.Webp,
        "image/gif" => ImageMediaType.Gif,
        _ => throw new SessionFormatException($"unknown image media type \"{wire}\""),
    };
}
