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
/// <c>kind</c> 回答"谁产出的"，<c>form</c> 回答"这是哪一类内容"——**两条轴独立**：
/// 多个生产者共用一个 <c>form</c>，一个生产者在一次会话里也可能产多个 <c>form</c>。
/// 上游把 <c>form</c> 作为 mixin（<c>ContextFormed</c>）只混进声明了它的来源类型；
/// 本仓同样用"按类型决定"而不是"基础类上一个字段"——<see cref="UserMessageSource"/> 与
/// <see cref="SystemPromptMessageSource"/> 是**无字段单例**，给它们开口子会破坏那个不变量。
/// 所以 <c>Form</c> 只出现在**声明了它**的子类上，要"对任意来源取 form"用
/// <see cref="MessageSources.FormOf"/>——那是个 <c>switch</c>，不认识就是 <see langword="null"/>。
/// </para>
/// </remarks>
/// </remarks>
public abstract record MessageSource
{
    /// <summary>来源的 <c>kind</c> 标签（线上的判别字段）。</summary>
    public abstract string Kind { get; }

}

/// <summary>生产者声明的 <c>form</c>：内容**是**什么，与"谁产出的"（<c>kind</c>）正交。</summary>
/// <remarks>
/// <para>
/// <b>词汇是语义的，不是视觉的。</b> 一个值说明"这段内容是一份文件的说明"还是"一份可用项清单"，
/// 展示方式由消费方自己决定。所以这里没有 "card"/"banner" 这类形状名。
/// </para>
/// <para>
/// <b>按 <c>form</c> 判别，于是"选了一个 form 却给不出它要的字段"在类型上就不成立</b>：
/// <c>snapshot</c> 必须带 <c>sections</c>、<c>notice</c> 必须带 <c>summary</c>——
/// 这两个是构造参数，其余四个是无字段单例。不声明 <c>form</c> 仍然合法（<see langword="null"/>），
/// 那是文档写明的默认。
/// </para>
/// </remarks>
public abstract record MessageSourceForm
{
    /// <summary>线上的判别字段值。</summary>
    public abstract string Kind { get; }
}

/// <summary>一份文件的说明（上游 <c>form: 'instructions'</c>）。</summary>
public sealed record InstructionsMessageSourceForm : MessageSourceForm
{
    /// <summary>唯一实例。</summary>
    public static readonly InstructionsMessageSourceForm Instance = new();

    /// <inheritdoc />
    public override string Kind => "instructions";
}

/// <summary>一份可用项清单（上游 <c>form: 'catalog'</c>）。</summary>
public sealed record CatalogMessageSourceForm : MessageSourceForm
{
    /// <summary>唯一实例。</summary>
    public static readonly CatalogMessageSourceForm Instance = new();

    /// <inheritdoc />
    public override string Kind => "catalog";
}

/// <summary>一次动态上下文快照（上游 <c>form: 'snapshot'</c>）。</summary>
/// <param name="Sections">这次快照按顺序装配的具名贡献。</param>
public sealed record SnapshotMessageSourceForm(IReadOnlyList<ContextSnapshotSection> Sections)
    : MessageSourceForm
{
    /// <inheritdoc />
    public override string Kind => "snapshot";
}

/// <summary>一行说明"刚刚发生了什么"（上游 <c>form: 'notice'</c>）。</summary>
/// <param name="Summary">不展开这一行也能读懂的那句话。</param>
public sealed record NoticeMessageSourceForm(string Summary) : MessageSourceForm
{
    /// <inheritdoc />
    public override string Kind => "notice";
}

/// <summary>从别的会话转发过来的内容（上游 <c>form: 'relay'</c>）。</summary>
public sealed record RelayMessageSourceForm : MessageSourceForm
{
    /// <summary>唯一实例。</summary>
    public static readonly RelayMessageSourceForm Instance = new();

    /// <inheritdoc />
    public override string Kind => "relay";
}

/// <summary>召回的历史内容（上游 <c>form: 'recall'</c>）。</summary>
public sealed record RecallMessageSourceForm : MessageSourceForm
{
    /// <summary>唯一实例。</summary>
    public static readonly RecallMessageSourceForm Instance = new();

    /// <inheritdoc />
    public override string Kind => "recall";
}

/// <summary>一次快照里的一个具名贡献。</summary>
/// <param name="Name">贡献方（子系统）的名字。</param>
/// <param name="Text">那个贡献面朝向模型的文本，**就是装配时的原样**。</param>
public sealed record ContextSnapshotSection(string Name, string Text);

/// <summary>用户产出的消息来源。</summary>
public sealed record UserMessageSource : MessageSource
{
    /// <summary>唯一实例（这个来源没有任何字段，多个实例只会让人以为它们有区别）。</summary>
    public static readonly UserMessageSource Instance = new();

    /// <inheritdoc />
    public override string Kind => "user";
}

/// <summary>浏览器投递的用户消息；身份来自宿主，不从客户端请求推断。</summary>
/// <param name="RpcId">发起投递的请求 ID。</param>
/// <param name="ClientTimeZone">宿主已规范化的客户端时区，未提供时为空。</param>
/// <param name="Principal">宿主提供的无凭据身份快照；owner 不写。</param>
public sealed record BrowserPromptSource(string RpcId, string? ClientTimeZone, System.Text.Json.JsonElement? Principal)
    : MessageSource
{
    /// <inheritdoc />
    public override string Kind => "user";
}

/// <summary>
/// 工作目录变更通知的来源（上游 <c>source: { kind: 'working-directory' }</c>）。
/// </summary>
/// <remarks>
/// <b>字段面只有 <c>kind</c>，没有 <c>form</c>。</b> 上游 <c>working-directory/src/index.ts:192-200</c>
/// 造通知时只给 <c>source: { kind: 'working-directory' }</c>；持久化目录把它记为
/// attribution-only addition，快照里的字节也确实只有这一个键。带 <c>form</c> 的日志是
/// 别的来源，这一格不认。
/// </remarks>
public sealed record WorkingDirectoryMessageSource : MessageSource
{
    /// <summary>线上的 kind 字面量。</summary>
    public const string KindValue = "working-directory";

    /// <summary>唯一实例（无字段来源）。</summary>
    public static readonly WorkingDirectoryMessageSource Instance = new();

    /// <inheritdoc />
    public override string Kind => KindValue;

    /// <summary>造一条目录变更通知；id 每次新建，来源固定为working-directory。</summary>
    public static UserMessage Notice(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new UserMessage(
            new MessageId("cwd-" + Guid.NewGuid().ToString("N")),
            [new TextBlock(text)],
            Instance);
    }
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

    /// <summary>生产者声明的内容类别；没声明时为 <see langword="null"/>。</summary>
    public MessageSourceForm? Form { get; init; }
}

/// <summary>系统提示词插件产出的**动态运行时上下文快照**来源（上游 <c>runtime-context</c>）。</summary>
/// <remarks>
/// <b>这是核心自己产出的 kind，不是插件 kind。</b> 上游 <c>agent-loop/runtime-context.ts</c>
/// 用 <c>declare module</c> 把它混进 <c>MessageSourceMap</c>，所以"核心只产出四种来源"
/// 的判断不成立——<see cref="UserMessageSource"/> 之类的四个只是**基础映射表**的成员。
/// 没有这个子类，凡带运行时上下文的迁移产物都读不回来（`C169`）。
/// </remarks>
public sealed record RuntimeContextMessageSource : MessageSource
{
    /// <summary>线上的判别字段值。</summary>
    public const string KindValue = "runtime-context";

    /// <inheritdoc />
    public override string Kind => KindValue;

    /// <summary>声明的内容类别；不声明也合法（上游 <c>form?: never</c> 那一支）。</summary>
    public MessageSourceForm? Form { get; init; }
}

/// <summary>代理侧模型选择写出的通知来源（上游 <c>model-selection</c>）。</summary>
/// <remarks>
/// <para>
/// <b>又一个"核心自己产出的 kind"。</b> 上游 <c>agent/model-selection.ts</c> 用
/// <c>declare module</c> 把它混进 <c>MessageSourceMap</c>，与 <c>runtime-context</c> 同一手法；
/// 本仓没有跨程序集的类型合并，于是同样落成一个封闭子类（`C169` 的邻居，`C252`）。
/// </para>
/// <para>
/// <b>它必须能声明 <c>form: 'notice'</c>。</b> 那句话要写进日志、并且不展开就能读懂，
/// 于是它的 <c>form</c> 是 <see cref="NoticeMessageSourceForm"/>（带那句 summary）。
/// 没有这个子类，切模型那句通知会退化成不透明来源，读者能看见文本、看不见"这是一条通知"。
/// </para>
/// </remarks>
public sealed record ModelSelectionMessageSource : MessageSource
{
    /// <summary>线上的判别字段值。</summary>
    public const string KindValue = "model-selection";

    /// <inheritdoc />
    public override string Kind => KindValue;

    /// <summary>声明的内容类别；不声明也合法（上游 <c>form?: never</c> 那一支）。</summary>
    public MessageSourceForm? Form { get; init; }
}

/// <summary>审批策略切换通知的来源（上游 <c>user-approval</c> 那个 <c>MessageSourceMap</c> 条目）。</summary>
/// <remarks>
/// <para>
/// <b>它存在是因为"策略变了"必须让模型看见。</b> 切换策略是一条只进日志的事件
/// （<c>approval/policy</c>），而模型不读日志——所以服务另外排一条用户角色的通知，
/// 这条通知的来源就是它。少了这一支，那句通知**写不进日志**：<c>Session.append</c> 会在编码时抛，
/// 而那条路径只在这句通知真的要落盘时才走到（`C252` 咬过两次的形状）。
/// </para>
/// <para>
/// <b>与 <see cref="ModelSelectionMessageSource"/> 同构</b>：上游这个条目也混进了
/// <c>ContextFormed</c>，所以读侧接受一个可选的 <c>form</c>。本仓今天没有任何写入方声明它，
/// 但读侧必须收得下——否则一条上游写下的日志会在这里被读成"格式错误"。
/// </para>
/// </remarks>
public sealed record UserApprovalMessageSource : MessageSource
{
    /// <summary>线上的判别字段值。</summary>
    public const string KindValue = "user-approval";

    /// <inheritdoc />
    public override string Kind => KindValue;

    /// <summary>声明的内容类别；不声明也合法。</summary>
    public MessageSourceForm? Form { get; init; }
}

/// <summary>工具注册表产出的开发者角色消息来源（上游 <c>tool-registry</c>）。</summary>
/// <remarks>
/// <para>
/// <b>又一个"核心自己产出的 kind"。</b> 上游 <c>packages/core/tools/src/index.ts</c> 用
/// <c>declare module</c> 把它混进 <c>MessageSourceMap</c>——与
/// <see cref="RuntimeContextMessageSource"/>、<see cref="ModelSelectionMessageSource"/>
/// 同一手法。本仓没有跨程序集的类型合并，于是同样落成一个封闭子类（<c>C169</c> 的邻居）。
/// </para>
/// <para>
/// <b>它存在的场合是"工具增删"。</b> 一次请求的工具表变了（多了工具／少了工具）时，
/// 驱动器要往会话里排一条开发者角色消息，说清"哪一条工具声明进来了、哪一条退了"——
/// 模型读日志读不到这些，而这条消息就是模型能看见的那一份。它的
/// <c>source.kind</c> 必须是 <c>tool-registry</c>，否则读者分不出它是工具变更通知。
/// </para>
/// <para>
/// <b>没有这个子类，那条消息根本写不出来。</b> <c>Session.append</c> 在编码时按来源的
/// <c>kind</c> 查映射表，查不到就抛——所以这不是"少一个可读性 nicety"，
/// 而是"工具变更通知无法落盘"。
/// </para>
/// </remarks>
public sealed record ToolRegistryMessageSource : MessageSource
{
    /// <summary>线上的判别字段值。</summary>
    public const string KindValue = "tool-registry";

    /// <inheritdoc />
    public override string Kind => KindValue;

    /// <summary>声明的内容类别；不声明也合法。</summary>
    public MessageSourceForm? Form { get; init; }
}

/// <summary>
/// 一个 agent 发给另一个 agent 的消息的来源（上游 <c>AgentMessageSource</c>）。
/// </summary>
/// <param name="SenderSessionId">产生这条消息的 agent 的会话 id。</param>
/// <remarks>
/// <b>⚠️ 与 <see cref="SubagentSettledMessageSource"/> 故意是不同的 <c>kind</c>。</b>
/// 上游注释写明原因：agent 消息是**发送方选择的内容**，而结算是**管理器在陈述孩子成了什么**；
/// 一份把两者合并的转录会把孩子没说过的话算到它头上。
/// </remarks>
public sealed record AgentMessageSource(string SenderSessionId) : MessageSource
{
    /// <inheritdoc />
    public override string Kind => "agent-message";

    /// <summary>这条来源的 form 恒为 <c>relay</c>（另一个 agent 转达过来的内容）。</summary>
    public MessageSourceForm Form { get; init; } = RelayMessageSourceForm.Instance;
}

/// <summary>
/// 运行时自己对孩子结算的叙述来源（上游 <c>SubagentSettledMessageSource</c>）。
/// </summary>
/// <param name="Summary">孩子如何结束的一句话说明（**已被 <see cref="ContextSummaries.Bound"/> 截断**）。</param>
/// <param name="SenderSessionId">那个结束了的孩子的会话 id。</param>
public sealed record SubagentSettledMessageSource(string Summary, string SenderSessionId) : MessageSource
{
    /// <inheritdoc />
    public override string Kind => "subagent-settled";

    /// <summary>这条来源的 form 恒为 <c>notice</c>（不展开这一行也能读懂的说明）。</summary>
    public MessageSourceForm Form { get; init; } = new NoticeMessageSourceForm(Summary);
}

/// <summary>本仓**不建模**的来源：保留原始 JSON 文本，只读不再解读。</summary>
/// <param name="SourceKind">线上的判别字段值。</param>
/// <param name="RawJson">这个来源对象的原始 JSON 文本（含 <c>kind</c> 本身）。</param>
/// <remarks>
/// <para>
/// <b>为什么"不透明"不等于"忽略"。</b> 上游 <c>MessageSourceMap</c> 是开放接口，二十来个包
/// 各自声明私有 kind（<c>ptc-mode</c>、<c>goal</c>、<c>webhook</c>…）。本仓把它们逐个建成
/// 封闭子类是不可能的；而**丢掉这个对象的字段**等于抹掉"这条日志曾经带过什么"。
/// 折中是：**整段原样留着**，只解析出 <c>kind</c> 与 <c>form</c> 两个判别面。
/// </para>
/// <para>
/// <b>为什么存文本而不是 JSON 值。</b> <see cref="MessageSource"/> 在 <c>Dsh.Ai</c>，
/// 而 <c>SessionJsonValue</c> 在 <c>Dsh.Session.Format</c>——依赖方向不允许引过来。
/// 存文本是**无损**的（写回时原样解析），也没有把"这是不是一棵合法 JSON 树"的判据搬进本层。
/// </para>
/// <para>
/// <b>写回是允许的，而且必须允许。</b> 迁移与往返都会重编码旧行；拒写会让"读过一份带插件来源的
/// 日志"变成"这份日志再也写不回去"。写回时把 <see cref="RawJson"/> 解析成 JSON 值即可——
/// 不重新拼字段，所以不会因为本仓少认识一个键而丢字节。
/// </para>
/// </remarks>
public sealed record OpaqueMessageSource(string SourceKind, string RawJson) : MessageSource
{
    /// <inheritdoc />
    public override string Kind => SourceKind;

    /// <summary>从这个对象里读出的 <c>form</c>；没有则为 <see langword="null"/>。</summary>
    public MessageSourceForm? Form { get; init; }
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
    /// <b>这里只换容器，不换容器里的东西——而那不是遗漏。</b>
    /// <see cref="ReplayEnvelope.Response"/> 与 <see cref="ReplayEnvelope.Blocks"/> 的元素是
    /// 不透明的 JSON 子树，深拷贝必须先判"这是不是一棵能落盘的 JSON 树"。本层的
    /// <see cref="ContainerJson"/> 判的是**出站编码**（非有限浮点写成 <c>null</c>，
    /// 因为 JS 的 <c>JSON.stringify(NaN)</c> 就是这样），拿它来脱钩会顺手把日志的判据
    /// 也换掉——那是另一件事，且方向相反（日志要拒，请求要发）。
    /// 所以深拷贝由 `Dsh.Session` 的 `SessionEventSnapshot.Capture` 在拿到这条消息之后接着做完，
    /// 用的是那一层已经对 <c>meta</c>/<c>data</c> 用惯的同一个判据。
    /// 只看本方法就断言"消息已完全脱钩"会漏掉那一半——这条仍登记在 <c>C115</c> 里。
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

        // `snapshot` 的 sections 是**调用方给的列表**：不换一份，调用方事后 Add 一条，
        // 日志里那张快照就跟着变（`C115` 那一族，第四次出现）。
        PluginMessageSource { Form: SnapshotMessageSourceForm form } plugin =>
            plugin with { Form = CopySections(form) },

        RuntimeContextMessageSource { Form: SnapshotMessageSourceForm form } runtime =>
            runtime with { Form = CopySections(form) },

        _ => source,
    };

    private static SnapshotMessageSourceForm CopySections(SnapshotMessageSourceForm form) =>
        new([.. form.Sections]);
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

/// <summary><c>notice</c> 那句话的长度上限与截断规则（上游 <c>CONTEXT_SUMMARY_MAX_CHARS</c> / <c>boundContextSummary</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上限存在的原因：输入是调用方文本。</b> 任务标签、目标描述、工具参数都可能有任意长度，
/// 而这一行要落进**持久日志**、并且不展开就能读。
/// </para>
/// <para>
/// <b>长度按 UTF-16 码元算，截断点可能落在代理对中间。</b> 上游是 JS，<c>summary.length</c> 就是码元数，
/// <c>slice</c> 也可能切出孤立代理——本仓**照抄这个口径**，不"修好"它：这条字符串最终要写进日志，
/// 而日志要与上游逐字节可比。截断点落在代理对中间时得到孤立代理，序列化之后是 <c>\udXXX</c> 转义，
/// 这正是上游会写出的字节。要"更好看"就得同时改两侧，那是另一条差异（不是这一层能单方面决定的）。
/// </para>
/// </remarks>
public static class ContextSummaries
{
    /// <summary>一句话说明的长度上限（码元）。</summary>
    public const int SummaryMaxChars = 120;

    /// <summary>把一句话截到上限，超出时用省略号占掉最后一个位置。</summary>
    /// <param name="summary">生产者写的那句话，长度任意。</param>
    /// <returns>不超过 <see cref="SummaryMaxChars"/> 个码元的字符串。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="summary"/> 为 <see langword="null"/>。</exception>
    public static string Bound(string summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return summary.Length <= SummaryMaxChars
            ? summary
            : string.Concat(summary.AsSpan(0, SummaryMaxChars - 1), "…");
    }
}

/// <summary>来源上"横着看"的读法：本层不认识的来源没有 <c>form</c>。</summary>
/// <remarks>
/// <b>为什么需要这个 <c>switch</c>。</b> <c>Form</c> 只声明在真正带 <c>form</c> 的子类上
/// （上游把 <c>ContextFormed</c> 只混进那些类型），所以"对任意来源取 form"不是一次属性访问，
/// 而是**按类型判别**——不认识就 <see langword="null"/>，不抛。把它集中在这里，
/// 免得每个消费方各写一遍 <c>is PluginMessageSource p ? p.Form : …</c>。
/// </remarks>
public static class MessageSources
{
    /// <summary>取这个来源声明的 <c>form</c>；它本就不带 form 或没声明时返回 <see langword="null"/>。</summary>
    /// <param name="source">来源。</param>
    /// <returns>声明的 form，或 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> 为 <see langword="null"/>。</exception>
    public static MessageSourceForm? FormOf(MessageSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source switch
        {
            AgentMessageSource agentMessage => agentMessage.Form,
            SubagentSettledMessageSource settled => settled.Form,
            PluginMessageSource plugin => plugin.Form,
            RuntimeContextMessageSource runtime => runtime.Form,
            ModelSelectionMessageSource selection => selection.Form,
            UserApprovalMessageSource approval => approval.Form,
            OpaqueMessageSource opaque => opaque.Form,
            _ => null,
        };
    }
}
