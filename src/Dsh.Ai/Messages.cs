namespace Dsh.Ai;

/// <summary>消息角色字面量。</summary>
public static class MessageRoles
{
    /// <summary>渲染后的系统提示词。</summary>
    public const string System = "system";

    /// <summary>会话内的增量变更（目前是工具的增删）。</summary>
    public const string Developer = "developer";

    /// <summary>用户。</summary>
    public const string User = "user";

    /// <summary>模型产出。</summary>
    public const string Assistant = "assistant";

    /// <summary>一次工具调用的结果。</summary>
    public const string Tool = "tool";
}

/// <summary>一条消息（或注入内容）在 harness 自己的词汇里的来源。</summary>
/// <remarks>
/// <para>
/// 上游把它写成 merge-extensible 的联合，每个生产者在自己模块里声明自己的 <c>kind</c>，
/// **没有共用的 <c>plugin</c> 兜底**。本仓用一个抽象记录 + 子类表达同一件事：
/// 认不出的 <c>kind</c> 就是本层不认识的子类，消费方用 <c>is</c> 判断。
/// </para>
/// <para>
/// <c>kind</c> 回答"谁产出的"，不是"这是什么内容"。后者（上游的 <c>form</c>）在本批不做——
/// 它的消费者是 B3 的通知消息，届时再加（见 <c>05-roadmap.md</c> §15）。
/// </para>
/// </remarks>
public abstract record MessageSource
{
    /// <summary>来源的 <c>kind</c> 标签（线上的判别字段）。</summary>
    public abstract string Kind { get; }
}

/// <summary>用户产出的消息来源。</summary>
public sealed record UserMessageSource : MessageSource
{
    /// <summary>唯一实例（这个来源没有任何字段，多个实例只会让人以为它们有区别）。</summary>
    public static readonly UserMessageSource Instance = new();

    /// <inheritdoc />
    public override string Kind => "user";
}

/// <summary>某条路由的模型产出的助手消息来源。</summary>
/// <param name="Provider">产出这条消息的 provider 路由。</param>
/// <param name="Model">产出这条消息的 provider 模型 id。</param>
/// <param name="ReplayState">
/// 重放 provider 响应所需的无损 JSON 适配器状态。运行时只在该适配器实例
/// 同时拥有"历史的 provider"与"目标的 provider"时才把它交给对方。
/// </param>
public sealed record ModelMessageSource(string Provider, string Model, object? ReplayState = null)
    : MessageSource
{
    /// <inheritdoc />
    public override string Kind => "model";
}

/// <summary>承载一次工具结果的工具角色消息来源。</summary>
/// <param name="CallId">这条结果回答的工具调用 id。</param>
public sealed record ToolMessageSource(ToolCallId CallId) : MessageSource
{
    /// <inheritdoc />
    public override string Kind => "tool";
}

/// <summary>系统提示词插件产出的系统角色消息来源。</summary>
public sealed record SystemPromptMessageSource : MessageSource
{
    /// <summary>唯一实例。</summary>
    public static readonly SystemPromptMessageSource Instance = new();

    /// <inheritdoc />
    public override string Kind => "system-prompt";
}

/// <summary>插件产出的消息来源。</summary>
/// <param name="Plugin">插件名（不含前缀）。</param>
/// <remarks>
/// <para>
/// <b>线上的判别字段是 <see cref="KindPrefix"/> 加插件名</b>：v4 把 v3 的
/// <c>{ kind: "plugin", plugin: "p" }</c> 摊平成 <c>{ kind: "plugin:p" }</c>
/// （`Dsh.Session.Format.V3ToV4/Sources.cs`）。所以这不是"外来 kind"，
/// 而是**本仓迁移自己会写出来**的形状——没有这个子类，桥就读不回自己的产物（`C153`）。
/// </para>
/// <para>
/// <b>为什么它是子类而不是不透明包装。</b> 来源本来就设计成"每个生产者一个子类"
/// （见 <see cref="MessageSource"/> 的注释）；把已知形状塞进"不透明"里，
/// 会让消费方连"这是个插件来源"都判断不了。
/// </para>
/// </remarks>
public sealed record PluginMessageSource(string Plugin) : MessageSource
{
    /// <summary>线上判别字段的前缀。</summary>
    public const string KindPrefix = "plugin:";

    /// <inheritdoc />
    public override string Kind => KindPrefix + Plugin;
}

/// <summary>一次请求里可以出现的消息形状（持久消息，或只用于本次请求的用户输入）。</summary>
/// <remarks>
/// <b>上游写的是联合 <c>Message | RequestUserInput</c>，本仓写成接口。</b>
/// C# 没有联合类型，而这里的用法只有一处：请求装配要遍历"消息列表"并读
/// <c>role</c> 与 <c>content</c>。接口只暴露这两个成员，
/// <c>Id</c>/<c>Source</c> 只在 <see cref="Message"/> 上有——这与上游
/// 给 <see cref="RequestUserInput"/> 标 <c>id?: never</c> 是同一件事，
/// 只是把一个"运行时会缺字段"的约定变成了"编译期就没有这个成员"。
/// </remarks>
public interface IRequestMessage
{
    /// <summary>角色。</summary>
    string Role { get; }

    /// <summary>模型可见的精确内容块。</summary>
    IReadOnlyList<ContentBlock> Content { get; }
}

/// <summary>持久化的会话消息的共同部分。</summary>
/// <remarks>
/// <para>
/// <b>相等性是引用级的，这是刻意的。</b> <see cref="Content"/> 是
/// <see cref="IReadOnlyList{T}"/>，记录合成的 <c>Equals</c> 对它做引用比较——
/// 与上游的 <c>===</c> 一致。上游从来不问"这两条消息内容是否相同"，
/// 它问的是"这是不是同一条消息"（按 <see cref="Id"/>）或"内容列表换没换过"
/// （请求投影靠这个判断要不要复制消息）。把相等性实现成深比较会让后一种判断
/// 悄悄变成前一种。
/// </para>
/// <para>
/// <b><c>Source</c> 是抽象属性，具体类型由子类收窄。</b> 上游给每个角色声明了
/// 更窄的 source 类型（assistant 只能是 model、tool 只能是 tool），
/// C# 用协变返回类型的 override 表达同一件事，且不需要在每个调用点强转。
/// </para>
/// </remarks>
public abstract record Message : IRequestMessage
{
    /// <summary>构造一条持久消息。</summary>
    /// <param name="id">跨所有表示边界保持稳定的身份。</param>
    /// <param name="content">模型可见的精确内容块。</param>
    /// <param name="source">生产者声明的来源。</param>
    protected Message(MessageId id, IReadOnlyList<ContentBlock> content, MessageSource source)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(source);
        Id = id;
        Content = content;
        Origin = source;
    }

    /// <summary>跨所有表示边界保持稳定的身份。</summary>
    public MessageId Id { get; }

    /// <inheritdoc />
    public IReadOnlyList<ContentBlock> Content { get; init; }

    /// <summary>生产者声明的来源（具体类型由子类收窄）。</summary>
    public abstract MessageSource Source { get; }

    /// <inheritdoc />
    public abstract string Role { get; }

    /// <summary>构造期传入的来源，供子类以收窄后的类型暴露。</summary>
    protected MessageSource Origin { get; }

    /// <summary>复制一份与调用方**不共享可变对象**的等价消息。</summary>
    /// <returns>同类型、同身份、同值的消息；内容列表与来源里的列表都是新的实例。</returns>
    /// <exception cref="InvalidOperationException">出现没有脱钩规则的子类。</exception>
    /// <remarks>
    /// <para>
    /// <b>这是上游 <c>snapshotJsonValue</c> 在消息上的那一半。</b> 上游 <c>Session.append</c>
    /// 对整份事件数据做一次无损 JSON 往返：既校验可序列化，又让进日志的值与调用方的可变态
    /// 脱钩。本仓的载荷是具名 record，值语义**是浅的**——<see cref="Content"/> 的静态类型是
    /// <see cref="IReadOnlyList{T}"/>，运行时却可能是调用方的 <see cref="List{T}"/>，
    /// 于是"调用方事后 <c>Add</c> 一个块，会话日志跟着变"。
    /// </para>
    /// <para>
    /// <b>为什么不是只做 <c>[.. Content]</c>。</b> 那确实把列表换成了自己的数组，
    /// 但来源里的 <see cref="ModelMessageSource.ReplayState"/> 还挂着 provider 的原始块列表；
    /// 只换一层会让人以为"已经脱钩"，而它只是搬走了最容易看见的那一半。
    /// 这里把来源也重建（见 <see cref="DetachSource"/>）。
    /// </para>
    /// <para>
    /// <b>为什么默认分支抛。</b> 新增一个消息子类时，如果它带来新的可变面而这里静默返回原对象，
    /// 脱钩就悄悄失效且**没有任何用例会红**。fail-closed 让"忘了给规则"变成构造期错误。
    /// </para>
    /// <para>
    /// <b>相等性会跟着变。</b> <see cref="Message"/> 的相等性是引用级的（见类注释），
    /// 所以"脱钩后的消息 != 原消息"。这正是想要的：它们**不再共享同一个内容列表**，
    /// 而"内容列表换没换过"是请求投影要判断的事。
    /// </para>
    /// </remarks>
    public Message Detach() => this switch
    {
        SystemMessage message => new SystemMessage(message.Id, CopyContent(message.Content)),
        DeveloperMessage message => new DeveloperMessage(
            message.Id, CopyContent(message.Content), DetachSource(message.Origin)),
        UserMessage message => new UserMessage(
            message.Id, CopyContent(message.Content), DetachSource(message.Origin)),
        AssistantMessage message => new AssistantMessage(
            message.Id, CopyContent(message.Content), (ModelMessageSource)DetachSource(message.Origin)),
        ToolResultMessage message => new ToolResultMessage(
            message.Id, CopyContent(message.Content), message.ToolCallId, message.IsError),
        _ => throw new InvalidOperationException(
            $"message subtype \"{GetType().FullName}\" has no detach rule; add one so a caller's "
            + "mutable content cannot reach the session log"),
    };

    private static ContentBlock[] CopyContent(IReadOnlyList<ContentBlock> content) => [.. content];

    /// <summary>复制来源；<see cref="ReplayEnvelope"/> 的块列表也换一份。</summary>
    /// <param name="source">原来源。</param>
    /// <returns>不共享列表的来源。</returns>
    /// <remarks>
    /// <b><see cref="ReplayEnvelope.Response"/> 与 <see cref="ReplayEnvelope.Blocks"/> 的元素仍是共享的。</b>
    /// 它们的静态类型都是 <see cref="object"/>，逐层复制需要知道"这是不是一棵 JSON 树"，
    /// 而那个判据在 <c>Dsh.Session</c>（依赖方向是它引用本层，不是反过来）。
    /// 这条剩余面登记在 <c>C115</c>。
    /// </remarks>
    private static MessageSource DetachSource(MessageSource source) => source switch
    {
        ModelMessageSource { ReplayState: ReplayEnvelope envelope } model => model with
        {
            ReplayState = envelope with
            {
                Blocks = envelope.Blocks is null ? null : [.. envelope.Blocks],
            },
        },
        _ => source,
    };
}

/// <summary>承载渲染后系统提示词的系统角色消息；空内容表示"不发系统提示词"。</summary>
public sealed record SystemMessage : Message
{
    /// <summary>构造一条系统消息。</summary>
    /// <param name="id">消息身份。</param>
    /// <param name="content">内容块。</param>
    public SystemMessage(MessageId id, IReadOnlyList<ContentBlock> content)
        : base(id, content, SystemPromptMessageSource.Instance)
    {
    }

    /// <inheritdoc />
    public override MessageSource Source => SystemPromptMessageSource.Instance;

    /// <inheritdoc />
    public override string Role => MessageRoles.System;
}

/// <summary>会话内的增量变更消息（工具增删）。</summary>
public sealed record DeveloperMessage : Message
{
    /// <summary>构造一条 developer 消息。</summary>
    /// <param name="id">消息身份。</param>
    /// <param name="content">内容块。</param>
    /// <param name="source">来源。</param>
    public DeveloperMessage(MessageId id, IReadOnlyList<ContentBlock> content, MessageSource source)
        : base(id, content, source)
    {
    }

    /// <inheritdoc />
    public override MessageSource Source => Origin;

    /// <inheritdoc />
    public override string Role => MessageRoles.Developer;
}

/// <summary>用户角色消息。</summary>
public sealed record UserMessage : Message
{
    /// <summary>构造一条用户消息。</summary>
    /// <param name="id">消息身份。</param>
    /// <param name="content">内容块。</param>
    /// <param name="source">来源（可以是任意生产者的 kind）。</param>
    public UserMessage(MessageId id, IReadOnlyList<ContentBlock> content, MessageSource source)
        : base(id, content, source)
    {
    }

    /// <inheritdoc />
    public override MessageSource Source => Origin;

    /// <inheritdoc />
    public override string Role => MessageRoles.User;
}

/// <summary>模型产出的助手消息。</summary>
public sealed record AssistantMessage : Message
{
    /// <summary>构造一条助手消息。</summary>
    /// <param name="id">消息身份。</param>
    /// <param name="content">内容块。</param>
    /// <param name="source">模型来源（固定 <c>kind = model</c>）。</param>
    public AssistantMessage(MessageId id, IReadOnlyList<ContentBlock> content, ModelMessageSource source)
        : base(id, content, source)
    {
    }

    /// <inheritdoc />
    public override ModelMessageSource Source => (ModelMessageSource)Origin;

    /// <inheritdoc />
    public override string Role => MessageRoles.Assistant;
}

/// <summary>承载一次工具调用结果的工具角色消息。</summary>
public sealed record ToolResultMessage : Message
{
    /// <summary>构造一条工具结果消息。</summary>
    /// <param name="id">消息身份。</param>
    /// <param name="content">结果内容块。</param>
    /// <param name="toolCallId">这条结果回答的工具调用 id。</param>
    /// <param name="isError">这次工具调用是否失败。</param>
    public ToolResultMessage(
        MessageId id,
        IReadOnlyList<ContentBlock> content,
        ToolCallId toolCallId,
        bool isError)
        : base(id, content, new ToolMessageSource(toolCallId))
    {
        ToolCallId = toolCallId;
        IsError = isError;
    }

    /// <summary>这条结果回答的工具调用 id。</summary>
    public ToolCallId ToolCallId { get; }

    /// <summary>这次工具调用是否失败。</summary>
    public bool IsError { get; }

    /// <inheritdoc />
    public override MessageSource Source => Origin;

    /// <inheritdoc />
    public override string Role => MessageRoles.Tool;
}

/// <summary>只用于一次请求的用户输入（没有持久会话身份与来源）。</summary>
/// <param name="Content">模型可见的内容块。</param>
public sealed record RequestUserInput(IReadOnlyList<ContentBlock> Content) : IRequestMessage
{
    /// <inheritdoc />
    public string Role => MessageRoles.User;
}

/// <summary>消息的创建。</summary>
public static class Messages
{
    /// <summary>生成一个新的消息身份。</summary>
    /// <returns>小写带连字符的 UUIDv4 字符串。</returns>
    /// <remarks>
    /// 上游用 <c>randomUUID()</c>，本仓用 <see cref="Guid.NewGuid"/> 的 <c>"D"</c> 格式：
    /// 同样是 v4、同样小写、同样 36 字符带连字符。**形状一致是要求**，
    /// 因为会话日志里存的就是这个字符串，而归一化器靠这个形状识别"这是随机 id"。
    /// </remarks>
    public static MessageId NewMessageId() => new(Guid.NewGuid().ToString("D"));

    /// <summary>创建一条用户消息。</summary>
    /// <param name="content">内容块。</param>
    /// <param name="source">来源；省略为 <see cref="UserMessageSource"/>。</param>
    /// <returns>带全新身份的不可变用户消息。</returns>
    public static UserMessage CreateUserMessage(
        IReadOnlyList<ContentBlock> content,
        MessageSource? source = null) =>
        new(NewMessageId(), content, source ?? UserMessageSource.Instance);

    /// <summary>创建一条 developer 消息。</summary>
    /// <param name="content">内容块。</param>
    /// <param name="source">来源；省略为 <see cref="UserMessageSource"/>。</param>
    /// <returns>带全新身份的 developer 消息。</returns>
    public static DeveloperMessage CreateDeveloperMessage(
        IReadOnlyList<ContentBlock> content,
        MessageSource? source = null) =>
        new(NewMessageId(), content, source ?? UserMessageSource.Instance);

    /// <summary>创建一条系统消息。</summary>
    /// <param name="text">完整的渲染后提示词；空串表示"不发系统提示词"。</param>
    /// <returns>带全新身份的系统消息；空串时内容块列表为空。</returns>
    /// <remarks>
    /// <b>空串产出空列表而不是一个空 <see cref="TextBlock"/>。</b>
    /// 这两者在线上不同：空文本块会让适配器发出一段空 content，
    /// 而空列表能让它在序列化时整条省掉——上游选后者。
    /// </remarks>
    public static SystemMessage CreateSystemMessage(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        IReadOnlyList<ContentBlock> content = text.Length == 0 ? [] : [new TextBlock(text)];
        return new SystemMessage(NewMessageId(), content);
    }

    /// <summary>创建一条模型产出的助手消息。</summary>
    /// <param name="content">内容块。</param>
    /// <param name="provider">产出这条消息的 provider 路由。</param>
    /// <param name="model">产出这条消息的模型 id。</param>
    /// <param name="replayState">适配器私有的重放状态。</param>
    /// <returns>带全新身份的助手消息。</returns>
    public static AssistantMessage CreateAssistantMessage(
        IReadOnlyList<ContentBlock> content,
        string provider,
        string model,
        object? replayState = null) =>
        new(NewMessageId(), content, new ModelMessageSource(provider, model, replayState));

    /// <summary>创建一条工具结果消息。</summary>
    /// <param name="toolCallId">被回答的工具调用 id。</param>
    /// <param name="content">结果内容块。</param>
    /// <param name="isError">这次调用是否失败。</param>
    /// <returns>带全新身份的工具结果消息。</returns>
    public static ToolResultMessage CreateToolResultMessage(
        ToolCallId toolCallId,
        IReadOnlyList<ContentBlock> content,
        bool isError) =>
        new(NewMessageId(), content, toolCallId, isError);
}
