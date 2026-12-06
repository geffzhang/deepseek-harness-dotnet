namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>把消息家族（消息、内容块、来源、附件引用）编成落盘 JSON。</summary>
/// <remarks>
/// <para>
/// <b>每个角色的键序都是照上游工厂字面量抄的，不是我自己定的一套。</b>
/// 上游五个消息工厂都走 <c>createMessage({...input, id})</c>，也就是**<c>id</c> 恒在最后**；
/// 而 <c>input</c> 的内容由各工厂的字面量决定：
/// <c>user</c>/<c>developer</c> 是 <c>{content, source}</c>（<c>role</c> 由外层追加），
/// <c>system</c>/<c>assistant</c> 是 <c>{role, content, source}</c>，
/// <c>tool</c> 是 <c>{role, source, toolCallId, content, isError}</c>。
/// 所以同一个键集在不同角色上的顺序并不一样——照着"统一一套顺序"写出来的 JSON
/// 读起来一样，但会与上游的字节不同。
/// </para>
/// <para>
/// <b>为什么值得为键序费这个劲。</b> 键序本身不是互操作契约（另一端按键名读）；
/// 它是**对账的契约**：只有当本仓写出的字节与上游写出的字节可以逐字比较时，
/// "同一段历史"这件事才有判据。而这层的存在意义正是"本仓没有上游可抄的那座桥"，
/// 少一个可比较的维度，就少一条能发现写错的通道。
/// </para>
/// <para>
/// <b>不认识的子类当场抛。</b> <see cref="ContentBlock"/> 与 <see cref="MessageSource"/>
/// 都是可被子类化的抽象记录（插件扩展的落点），但桥不认识它们的形状——
/// 编一个"猜出来的形状"进日志，症状是这条日志自己读不回来。
/// </para>
/// </remarks>
internal static class MessageJson
{
    /// <summary>编一条消息。</summary>
    /// <param name="message">消息。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">消息类型未移植。</exception>
    internal static SessionJsonValue Encode(Message message) => message switch
    {
        UserMessage user => SessionJson.Object(
            ("content", EncodeContent(user.Content)),
            ("source", EncodeSource(user.Source)),
            ("role", new SessionJsonString(user.Role)),
            ("id", new SessionJsonString(user.Id.Value))),

        DeveloperMessage developer => SessionJson.Object(
            ("content", EncodeContent(developer.Content)),
            ("source", EncodeSource(developer.Source)),
            ("role", new SessionJsonString(developer.Role)),
            ("id", new SessionJsonString(developer.Id.Value))),

        SystemMessage system => SessionJson.Object(
            ("role", new SessionJsonString(system.Role)),
            ("content", EncodeContent(system.Content)),
            ("source", EncodeSource(system.Source)),
            ("id", new SessionJsonString(system.Id.Value))),

        AssistantMessage assistant => SessionJson.Object(
            ("role", new SessionJsonString(assistant.Role)),
            ("content", EncodeContent(assistant.Content)),
            ("source", EncodeSource(assistant.Source)),
            ("id", new SessionJsonString(assistant.Id.Value))),

        // isError 是**无条件写出**的。上游类型里它是 `isError?: boolean`，
        // 但 createToolResultMessage 的输入要求必填并在字面量里原样写出，
        // 所以真实日志里这个键恒在（可能是 false）。本仓是非空 bool，
        // 正好对上上游那条"可选但必写"的反例（`C154` 里记的六个"存在即 true"
        // 都是反方向：只在为真时出现）。
        ToolResultMessage tool => SessionJson.Object(
            ("role", new SessionJsonString(tool.Role)),
            ("source", EncodeSource(tool.Source)),
            ("toolCallId", new SessionJsonString(tool.ToolCallId.Value)),
            ("content", EncodeContent(tool.Content)),
            ("isError", SessionJsonBoolean.Of(tool.IsError)),
            ("id", new SessionJsonString(tool.Id.Value))),

        _ => throw new NotSupportedException(
            $"message type \"{message.GetType().Name}\" is not bridged (B3.1h1c); refusing to write a half-encoded row"),
    };

    /// <summary>编一组内容块。</summary>
    /// <param name="blocks">内容块。</param>
    /// <returns>JSON 数组。</returns>
    internal static SessionJsonValue EncodeContent(IReadOnlyList<ContentBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        var items = new List<SessionJsonValue>(blocks.Count);
        foreach (var block in blocks)
        {
            items.Add(EncodeBlock(block));
        }

        return new SessionJsonArray(items);
    }

    /// <summary>编一个内容块。</summary>
    /// <param name="block">内容块。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">块类型未移植。</exception>
    /// <remarks>
    /// <b><c>offloaded</c> 只在为真时出现，<c>tool-addition</c> 不写 <c>tool</c> 键。</b>
    /// 前者上游类型是 <c>offloaded?: true</c>；后者那个键在上游是 <c>tool?: never</c>
    /// ——"永远不可能有值"在 C# 里就是**没有这个字段**，写出一个 <c>"tool": null</c>
    /// 会让 v4 的键集判据把整行拒掉。
    /// </remarks>
    internal static SessionJsonValue EncodeBlock(ContentBlock block) => block switch
    {
        TextBlock text => SessionJson.Object(
            ("type", new SessionJsonString(text.Type)),
            ("text", new SessionJsonString(text.Text))),

        ReasoningBlock reasoning => SessionJson.Object(
            ("type", new SessionJsonString(reasoning.Type)),
            ("text", new SessionJsonString(reasoning.Text))),

        ImageBlock image => image.Offloaded
            ? SessionJson.Object(
                ("type", new SessionJsonString(image.Type)),
                ("attachment", EncodeImageAttachment(image.Attachment)),
                ("offloaded", SessionJsonBoolean.True))
            : SessionJson.Object(
                ("type", new SessionJsonString(image.Type)),
                ("attachment", EncodeImageAttachment(image.Attachment))),

        FileBlock file => SessionJson.Object(
            ("type", new SessionJsonString(file.Type)),
            ("attachment", EncodeFileAttachment(file.Attachment))),

        ToolCallBlock call => SessionJson.Object(
            ("type", new SessionJsonString(call.Type)),
            ("id", new SessionJsonString(call.Id.Value)),
            ("name", new SessionJsonString(call.Name)),
            ("arguments", new SessionJsonString(call.Arguments))),

        ToolAdditionBlock addition => SessionJson.Object(
            ("type", new SessionJsonString(addition.Type)),
            ("toolName", new SessionJsonString(addition.ToolName))),

        ToolRemovalBlock removal => SessionJson.Object(
            ("type", new SessionJsonString(removal.Type)),
            ("toolName", new SessionJsonString(removal.ToolName))),

        _ => throw new NotSupportedException(
            $"content block type \"{block.Type}\" is not bridged (B3.1h1c); refusing to write a half-encoded row"),
    };

    /// <summary>编一个消息来源。</summary>
    /// <param name="source">来源。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">来源类型未移植。</exception>
    /// <remarks>
    /// <b><c>replayState</c> 缺席与为 <c>null</c> 是同一件事</b>：上游的键在值为
    /// <c>undefined</c> 时不出现，而 <c>replayState</c> 的类型是 <c>unknown</c>，
    /// 没有"显式 null"这个合法输入（<c>walkJsonValue</c> 认 <c>null</c>，
    /// 但生产者从不写它）。本仓 <see cref="ModelMessageSource.ReplayState"/> 是
    /// <see cref="object"/>，<see langword="null"/> 就当缺席——写一个 <c>"replayState": null</c>
    /// 会多出一个上游不会产生的键。
    /// </remarks>
    internal static SessionJsonValue EncodeSource(MessageSource source)
    {
        // ⚠️ 插件来源注册表优先于本文件的封闭 switch（N035）：插件自带的来源类型
        //    在装载时显式注册编解码对，于是它可以作为自己的类型落盘，
        //    而不必退化成 OpaqueMessageSource。未注册的 kind 仍走下面原有的分支。
        if (MessageSourceCodecs.TryEncode(source, out var registered))
        {
            return registered;
        }

        return source switch
        {
        UserMessageSource => SessionJson.Object(
            ("kind", new SessionJsonString(source.Kind))),

        BrowserPromptSource browser => EncodeBrowserPrompt(browser),

        SystemPromptMessageSource => SessionJson.Object(
            ("kind", new SessionJsonString(source.Kind))),

        // 工作目录切换通知的来源：上游只写 kind，没有 form（C315）。
        // 少了这一支，commit 之后那句通知在 Session.append 编码时就抛，
        // 于是「目录改了但模型不知道」会被伪装成一次成功的 set。
        WorkingDirectoryMessageSource => SessionJson.Object(
            ("kind", new SessionJsonString(source.Kind))),

        // `plugin:<name>` 是本仓迁移产出的合法 v4 形状（`V3ToV4/Sources.cs`），必须能写回。
        PluginMessageSource plugin => SessionJson.Object(
            [("kind", new SessionJsonString(plugin.Kind)), .. FormEntries(plugin.Form)]),

        RuntimeContextMessageSource runtime => SessionJson.Object(
            [("kind", new SessionJsonString(runtime.Kind)), .. FormEntries(runtime.Form)]),

        AgentMessageSource { Form: RelayMessageSourceForm } agent => SessionJson.Object(
            ("kind", new SessionJsonString(agent.Kind)),
            ("form", new SessionJsonString("relay")),
            ("senderSessionId", new SessionJsonString(agent.SenderSessionId))),

        SubagentSettledMessageSource { Form: NoticeMessageSourceForm notice } settled when notice.Summary == settled.Summary =>
            SessionJson.Object(("kind", new SessionJsonString(settled.Kind)),
                ("form", new SessionJsonString("notice")), ("summary", new SessionJsonString(settled.Summary)),
                ("senderSessionId", new SessionJsonString(settled.SenderSessionId))),

        // 同 reason：另一个核心自己产出的 kind（`agent/model-selection.ts`）。它的字段面同样
        // 只有 `form` 与该 form 要的字段。**没有这一支，切模型那句通知根本写不进日志**
        // ——`Session.append` 会在编码时抛，而那条路径只在这句通知真的要落盘时才走到。
        ModelSelectionMessageSource selection => SessionJson.Object(
            [("kind", new SessionJsonString(selection.Kind)), .. FormEntries(selection.Form)]),

        // 同 reason：审批策略切换那句通知的来源（`user-approval`，核心自己产出的 kind）。
        // 没有这一支，那句通知写不进日志——`Session.append` 在编码时抛，而它只在那句真落盘时才走到。
        // 判据：`test/Dsh.Session.Json.Tests/ApprovalEventJsonTests.cs`。
        UserApprovalMessageSource approval => SessionJson.Object(
            [("kind", new SessionJsonString(approval.Kind)), .. FormEntries(approval.Form)]),

        // 同 reason：工具注册表产出的工具变更通知（`tool-registry`，核心自己产出的 kind）。
        // 没有这一支，那条"哪一条工具声明进来了、哪一条退了"的通知写不进日志——
        // `Session.append` 会在编码时抛，而它只在那句真落盘时才走到。
        // 判据：`test/Dsh.AgentLoop.Tests/RequestReconstructionTests.cs`。
        ToolRegistryMessageSource registry => SessionJson.Object(
            [("kind", new SessionJsonString(registry.Kind)), .. FormEntries(registry.Form)]),

        // 不透明的来源**原样写回**：解析它自己那段文本，不重新拼字段。
        // 重新拼就意味着"本仓少认识的键会被悄悄丢掉"，而那正是 `OpaqueMessageSource` 要避免的。
        OpaqueMessageSource opaque => SessionJsonText.Parse(opaque.RawJson) is SessionJsonObject preserved
            ? preserved
            : throw new SessionFormatException(
                $"opaque message source \"{opaque.Kind}\" must be a JSON object"),

        ToolMessageSource tool => SessionJson.Object(
            ("kind", new SessionJsonString(tool.Kind)),
            ("callId", new SessionJsonString(tool.CallId.Value))),

        ModelMessageSource model => model.ReplayState is null
            ? SessionJson.Object(
                ("kind", new SessionJsonString(model.Kind)),
                ("provider", new SessionJsonString(model.Provider)),
                ("model", new SessionJsonString(model.Model)))
            : SessionJson.Object(
                ("kind", new SessionJsonString(model.Kind)),
                ("provider", new SessionJsonString(model.Provider)),
                ("model", new SessionJsonString(model.Model)),
                ("replayState", ClrJson.ToJson(model.ReplayState))),

        _ => throw new NotSupportedException(
            $"message source kind \"{source.Kind}\" is not bridged (B3.1h1c/C153); refusing to write a half-encoded row"),
        };
    }

    private static SessionJsonObject EncodeBrowserPrompt(BrowserPromptSource browser)
    {
        var fields = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("kind", new SessionJsonString(browser.Kind)),
            new("rpcId", new SessionJsonString(browser.RpcId)),
        };
        if (browser.ClientTimeZone is { } zone)
            fields.Add(new("clientTimeZone", new SessionJsonString(zone)));
        if (browser.Principal is { } principal)
            fields.Add(new("principal", ClrJson.ToJson(principal)));
        return new SessionJsonObject(fields);
    }

    /// <summary>把 <c>form</c> 与它要求的字段摊成"排在 <c>kind</c> 之后"的键值对。</summary>
    /// <param name="form">声明的 form；<see langword="null"/> 时返回空。</param>
    /// <returns>要追加的条目，顺序即写出顺序。</returns>
    /// <exception cref="NotSupportedException">出现了本层不认识的 form 子类。</exception>
    /// <remarks>
    /// <b>顺序是判据的一部分。</b> 往返（编码再解码）要逐字节相等，所以 <c>form</c> 必须
    /// 紧跟 <c>kind</c>、<c>sections</c>/<c>summary</c> 跟在 <c>form</c> 后面——与上游生产者
    /// 构造对象的顺序一致，也与 v0/v1 校验器里 `["kind","form","sections"]` 的白名单顺序一致。
    /// </remarks>
    private static (string Key, SessionJsonValue Value)[] FormEntries(MessageSourceForm? form) => form switch
    {
        null => [],

        InstructionsMessageSourceForm => [("form", new SessionJsonString("instructions"))],
        CatalogMessageSourceForm => [("form", new SessionJsonString("catalog"))],
        RelayMessageSourceForm => [("form", new SessionJsonString("relay"))],
        RecallMessageSourceForm => [("form", new SessionJsonString("recall"))],

        SnapshotMessageSourceForm snapshot =>
        [
            ("form", new SessionJsonString("snapshot")),
            ("sections", SessionJson.Array([.. snapshot.Sections.Select(section => (SessionJsonValue)SessionJson.Object(
                ("name", new SessionJsonString(section.Name)),
                ("text", new SessionJsonString(section.Text))))])),
        ],

        NoticeMessageSourceForm notice =>
        [
            ("form", new SessionJsonString("notice")),
            ("summary", new SessionJsonString(notice.Summary)),
        ],

        _ => throw new NotSupportedException(
            $"context form \"{form.Kind}\" is not bridged; refusing to write a half-encoded row"),
    };

    /// <summary>编一张持久位图引用。</summary>
    /// <param name="attachment">引用。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// <para>
    /// <c>originalDimensions</c> 只在**规范化缩小过**时出现，所以它是可空引用而不是
    /// "总在但可能为零"。上游类型同样如此（<c>originalDimensions?</c>），
    /// 写成一对 0×0 的尺寸会被展示层当成"这张图原来就是 0 像素"。
    /// </para>
    /// <para>
    /// <c>name</c> 同理：缺席 ≠ 空串。上游是 <c>name?: string</c>，一个
    /// <see langword="null"/> 显示名要**整个键都不出现**；写成 <c>"name": null</c>
    /// 会多出一个上游不会产生的键，而 v4 的键集判据在多键时是硬拒。
    /// </para>
    /// </remarks>
    private static SessionJsonValue EncodeImageAttachment(ImageAttachmentRef attachment)
    {
        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("attachmentId", new SessionJsonString(attachment.AttachmentId.Value)),
            new("mediaType", new SessionJsonString(attachment.MediaType.ToWire())),
            new("bytes", SessionJsonNumber.Of(attachment.Bytes)),
            new("width", SessionJsonNumber.Of((long)attachment.Width)),
            new("height", SessionJsonNumber.Of((long)attachment.Height)),
        ];

        if (attachment.Name is not null)
        {
            entries.Add(new("name", new SessionJsonString(attachment.Name)));
        }

        if (attachment.OriginalDimensions is { } original)
        {
            entries.Add(new("originalDimensions", SessionJson.Object(
                ("width", SessionJsonNumber.Of((long)original.Width)),
                ("height", SessionJsonNumber.Of((long)original.Height)))));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编一份逐字节文件引用。</summary>
    /// <param name="attachment">引用。</param>
    /// <returns>JSON 对象。</returns>
    private static SessionJsonValue EncodeFileAttachment(FileAttachmentRef attachment) =>
        SessionJson.Object(
            ("attachmentId", new SessionJsonString(attachment.AttachmentId.Value)),
            ("name", new SessionJsonString(attachment.Name)),
            ("bytes", SessionJsonNumber.Of(attachment.Bytes)));
}
