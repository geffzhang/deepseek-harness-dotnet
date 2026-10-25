namespace Dsh.Ai;

/// <summary>模型可见的内容块（上游 <c>types.ts</c> 的 <c>ContentBlockMap</c> 七种）。</summary>
/// <remarks>
/// <para>
/// <b>闭合联合，不是"扁平记录 + 类型枚举"。</b> 同族实现（参考 C）用的是
/// "一个可空字段的扁平记录 + <c>ContentBlockType</c> 枚举"，能编译、能跑，
/// 但每一处 <c>switch</c> 都要处理"类型是 text 而 text 字段为空"这种**不存在却可表达**的状态。
/// 本仓用 <c>abstract record</c> 的子类型：<c>TextBlock</c> 一定带
/// <see cref="TextBlock.Text"/>，<see cref="ImageBlock"/> 一定带附件引用，
/// 非法状态在类型层面就构造不出来。<c>C031</c> 记的就是这一条。
/// </para>
/// <para>
/// <b>为什么不加一个"未知类型"的兜底子类：</b> 上游的联合是 merge-extensible 的
/// （插件可以往 <c>ContentBlockMap</c> 里加条目），消费方要求"switch 到 default 就原样放行"。
/// C# 里"插件扩展一个闭合继承层次"的做法是**继承 <see cref="ContentBlock"/> 本身**——
/// 那正是这里的形状，所以不需要额外的兜底类型：任何认不出的块就是一个
/// 本层不认识的 <see cref="ContentBlock"/> 子类，消费方用 <c>is</c> 匹配即可。
/// </para>
/// <para>
/// <b>块顺序就是语义。</b> 装配器按"首次见到的 index 顺序"输出块；
/// 请求投影（<see cref="ContentProjections"/>）在替换文件/图片块时**保持位置**。
/// 把替换实现成"删掉再追加"会让模型读到调换顺序的内容，而没有任何一层会报错。
/// </para>
/// </remarks>
public abstract record ContentBlock
{
    /// <summary>块的 <c>type</c> 标签（线上的判别字段）。</summary>
    public abstract string Type { get; }
}

/// <summary>块的 <c>type</c> 标签字面量。</summary>
public static class ContentBlockTypes
{
    /// <summary>可见文本。</summary>
    public const string Text = "text";

    /// <summary>推理/思考内容（与可见文本区分）。</summary>
    public const string Reasoning = "reasoning";

    /// <summary>位图引用。</summary>
    public const string Image = "image";

    /// <summary>逐字节文件引用。</summary>
    public const string File = "file";

    /// <summary>模型请求的工具调用。</summary>
    public const string ToolCall = "tool-call";

    /// <summary>激活一个工具（针对历史请求头里的声明）。</summary>
    public const string ToolAddition = "tool-addition";

    /// <summary>按会话内名字移除一个工具。</summary>
    public const string ToolRemoval = "tool-removal";
}

/// <summary>对最终用户可见的纯文本。</summary>
/// <param name="Text">文本。</param>
public sealed record TextBlock(string Text) : ContentBlock
{
    /// <inheritdoc />
    public override string Type => ContentBlockTypes.Text;
}

/// <summary>推理/思考内容，与可见文本区分。</summary>
/// <param name="Text">文本。</param>
public sealed record ReasoningBlock(string Text) : ContentBlock
{
    /// <inheritdoc />
    public override string Type => ContentBlockTypes.Reasoning;
}

/// <summary>一张持久位图引用，在 user 与 assistant 内容里都合法。</summary>
/// <param name="Attachment">附件服务拥有的不可变字节与内在展示元数据。</param>
/// <param name="Offloaded">
/// 由一次持久化的图片卸载决策派生，或被消息重写保留。置位后每条路由都发送
/// **点名这张图与它的只读路径的占位文本**，而不是图片字节。
/// </param>
/// <remarks>
/// 块本身是角色中立的：assistant 侧能出现它是前向兼容。当前生产适配器声明
/// 只输出文本，所以实际上只有 user 消息会带图片——这条约束由
/// <see cref="ContentProjections.ProjectImagesForTextModel"/> 在执行期落实，
/// 不在类型上落实，因为将来会有支持图片输出的适配器。
/// </remarks>
public sealed record ImageBlock(ImageAttachmentRef Attachment, bool Offloaded = false) : ContentBlock
{
    /// <inheritdoc />
    public override string Type => ContentBlockTypes.Image;
}

/// <summary>一份逐字节文件的持久引用，只在 user 内容里合法。</summary>
/// <param name="Attachment">附件服务拥有的不可变字节与展示元数据。</param>
/// <remarks>
/// <b>文件永远不以原生形式到达 provider。</b> 请求装配把每一处出现都投影成
/// 确定性句柄文本（名字、字节数、只读取路径），于是适配器与 provider 看到的是文本；
/// 持久日志保留结构化引用，用于展示与授权。这条投影是**无条件**的，
/// 与图片的"看模型能力"不同：<see cref="ContentProjections.ProjectFilesToText"/>。
/// </remarks>
public sealed record FileBlock(FileAttachmentRef Attachment) : ContentBlock
{
    /// <inheritdoc />
    public override string Type => ContentBlockTypes.File;
}

/// <summary>模型请求的一次工具调用。</summary>
/// <param name="Id">provider 签发的调用 id，与对应的工具结果关联。</param>
/// <param name="Name">工具名。</param>
/// <param name="Arguments">模型产出的**原始 JSON 字符串**（不解析、不校验）。</param>
/// <remarks>
/// <b><paramref name="Arguments"/> 保持字符串形态是刻意的。</b> 截断的半个工具调用
/// 就是一段不合法 JSON；只要它一被解析，装配器就必须在"抛异常"与"吞掉"之间选一个，
/// 而两种选择都会让"截断回合零执行"这条纪律变成不可测。
/// </remarks>
public sealed record ToolCallBlock(ToolCallId Id, string Name, string Arguments) : ContentBlock
{
    /// <inheritdoc />
    public override string Type => ContentBlockTypes.ToolCall;
}

/// <summary>激活一个工具：名字必须精确指向被引用的历史请求头里的某一个。</summary>
/// <param name="ToolName">工具名。</param>
/// <remarks>
/// 上游在这里还留了一个 <c>tool?: never</c> 字段，用于"与内联声明争位"的持久化保留。
/// 它永远不可能有值（类型是 <c>never</c>），C# 里"不可能有值"就是**没有这个字段**，
/// 所以本仓不写——写了只会让人以为它可能被设置。
/// </remarks>
public sealed record ToolAdditionBlock(string ToolName) : ContentBlock
{
    /// <inheritdoc />
    public override string Type => ContentBlockTypes.ToolAddition;
}

/// <summary>按会话内名字记录一个工具被动态移除。</summary>
/// <param name="ToolName">工具名。</param>
public sealed record ToolRemovalBlock(string ToolName) : ContentBlock
{
    /// <inheritdoc />
    public override string Type => ContentBlockTypes.ToolRemoval;
}
