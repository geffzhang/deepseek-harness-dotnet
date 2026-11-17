namespace Dsh.Ai;

using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

/// <summary>
/// 固定密度的启发式 token 定价（上游 <c>packages/llm/token-meter/src/estimate.ts</c>，
/// 102 行 5 个纯函数；判据 <c>context-breakdown-projection.spec.ts</c> 的
/// <c>describe('shared estimator')</c> 3 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>token-meter</c> 整包（88 条 <c>it</c>）在本仓尚未移植，
/// 其中 <c>index.ts</c>（342 行，服务本体）、<c>turn-usage.ts</c>（274）、
/// <c>surface-fold.ts</c>（142）、<c>usage-projection.ts</c>（218）、
/// <c>breakdown-projection.ts</c>（189）、<c>route-pricing.ts</c>（76）都要服务、
/// 投影注册表或附件真服务叠加。本片只落其中最底、最独立的那一格：
/// <c>estimate.ts</c> 的五个纯函数——输入只有 <see cref="ContentBlock"/>／
/// <see cref="Message"/>／<see cref="EpochHeader"/>（全在本仓已有类型上）⇒ 零新增依赖，
/// 且上游有直接判据（精确数值 5／6／7／4+ceil）。服务本体与各投影
/// <b>不提供方法、不假装成功</b>，余账如实写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>CharsPerToken</c>／
/// <c>EstimateContent</c>／<c>EstimateMessage</c>／<c>EstimateSystemMessage</c>／
/// <c>EstimateToolsTokens</c> 零引用；<c>Dsh.Acp</c> 的 <c>AcpUpdates</c> 只读
/// <c>tokenMeter</c> 服务的 <c>measure()</c> 结果（那条服务本仓没有），不是同一观察点；
/// <c>ContainerJson</c>／<c>ClrJson</c> 是 JSON 编解码、不产出 token 数。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游对块结构用量的是 <c>JSON.stringify(block)</c>（JS 对象字面量的键顺序、
/// 驼峰键名、<c>undefined</c> 省略）。本仓块是具名 record，用
/// <see cref="Utf8JsonWriter"/> ＋ <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/>
/// 按 record 自己的属性顺序写出紧凑 JSON ⇒ **非 ASCII 与 <c>&lt;</c>／<c>&amp;</c> 原样输出
/// 这一点与上游一致**（那正是 <c>UnsafeRelaxedJsonEscaping</c> 的作用，与
/// <c>JsonEncodedText.Encode</c> 同族做法，见 <c>AcpPromptAdmission.Quote</c>），
/// 但**键名是 C# 属性名、不是 JS 的驼峰字面量**。于是上游那两条依赖「JS 字面量形状」
/// 的判据（unknown 块、system 里的非文本块）在本仓改成**同一规则下的本仓形状**：
/// 仍断言「结构开销 4 ＋ ceil(JSON 长度 / 4)」，只是 JSON 串换成本仓那个。
/// 这条改动把「定价规则」与「JS 字面量」两件事分开，前者是行为、后者是载体。
/// </item>
/// <item>
/// 上游 <c>ContentBlockMap</c> 是 merge-extensible（插件可加类型，消费方 default 原样放行）；
/// 本仓 <see cref="ContentBlock"/> 是闭合继承层次、也允许派生（见其类注释）⇒
/// default 分支对「本层不认识的子类」照样走结构 JSON 定价，语义等价。
/// </item>
/// <item>
/// 上游 <c>Math.ceil(x / 4)</c> 在本仓是整数运算 <c>(x + 3) / 4</c>——对非负数两者逐位相同，
/// 且不引入浮点。字符串长度上游取 <c>.length</c>（UTF-16 码元数），本仓取
/// <see cref="string.Length"/>（同为 UTF-16 码元数）⇒ 逐位一致。
/// </item>
/// </list>
/// </remarks>
public static class TokenEstimate
{
    /// <summary>固定文本密度估算：每个 token 对应的字符数（上游 <c>CHARS_PER_TOKEN</c>）。</summary>
    public const int CharsPerToken = 4;

    /// <summary>每块的结构开销：JSON 框架与类型标签（上游 <c>BLOCK_OVERHEAD</c>）。</summary>
    public const int BlockOverhead = 4;

    /// <summary>每条消息的角色字段框架开销（上游 <c>ROLE_OVERHEAD</c>）。</summary>
    public const int RoleOverhead = 4;

    /// <summary>
    /// 一个块在类型化分支之外的结构 JSON 价格（上游 <c>estimateStructuralBlock</c>）。
    /// </summary>
    /// <param name="block">要定价的块（不修改）。</param>
    /// <returns>该块 JSON 结构的启发式 token 数。</returns>
    /// <remarks>
    /// <b>图片块先脱掉 <see cref="ImageBlock.Offloaded"/> 再定价。</b> 上游原文是
    /// <c>const { offloaded: _offloaded, ...reference } = block</c>——卸载标记不改变
    /// 「这条引用占多少结构位」；它的占位文本由**路由定价**负责，不是固定启发式。
    /// 本仓的 <c>Encode</c> 对图片块只写 <c>type</c> 与 <c>attachment</c> 两格，
    /// 卸载标记天然不出现在里面，因此等价。
    /// </remarks>
    public static int EstimateStructuralBlock(ContentBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);

        var wire = Encode(block);
        return BlockOverhead + CeilDivide(wire.Length, CharsPerToken);
    }

    /// <summary>
    /// 按固定密度启发式递归给内容块定价（上游 <c>estimateContent</c>）。
    /// </summary>
    /// <param name="blocks">要定价的块（不修改）。</param>
    /// <returns>含每块结构开销的启发式 token 数。</returns>
    public static int EstimateContent(IReadOnlyList<ContentBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        var tokens = 0;
        foreach (var block in blocks)
        {
            switch (block)
            {
                case TextBlock text:
                    tokens += CeilDivide(text.Text.Length, CharsPerToken) + BlockOverhead;
                    break;

                case ReasoningBlock reasoning:
                    tokens += CeilDivide(reasoning.Text.Length, CharsPerToken) + BlockOverhead;
                    break;

                case ToolCallBlock call:
                    tokens += CeilDivide(call.Name.Length, CharsPerToken)
                        + CeilDivide(call.Arguments.Length, CharsPerToken)
                        + BlockOverhead;
                    break;

                default:
                    // 认不出的块（含图片引用，它的请求价归路由）保留保守的结构 JSON 价。
                    tokens += EstimateStructuralBlock(block);
                    break;
            }
        }

        return tokens;
    }

    /// <summary>
    /// 给渲染后的系统提示词定价：<c>system/message</c> 表面节点的文本
    /// （上游 <c>estimateSystemMessage</c>）。
    /// </summary>
    /// <param name="message">要定价的 system 角色消息（不修改）。</param>
    /// <returns>启发式系统提示词 token 数；空内容是 0（「没有系统提示词」）。</returns>
    /// <remarks>
    /// <b>不走 <see cref="EstimateContent"/>。</b> 适配器把提示词序列化成一个普通字符串
    /// （system 角色消息或请求的 system 字段），不是带类型的 content 块 ⇒ 价格是
    /// 文本密度 ＋ 角色框架，**没有每块开销**。
    /// </remarks>
    public static int EstimateSystemMessage(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Content.Count == 0)
        {
            return 0;
        }

        var characters = 0;
        foreach (var block in message.Content)
        {
            characters += block is TextBlock text ? text.Text.Length : Encode(block).Length;
        }

        return CeilDivide(characters, CharsPerToken) + RoleOverhead;
    }

    /// <summary>
    /// 启发式给一条模型可见消息定价（上游 <c>estimateMessage</c>）。
    /// </summary>
    /// <param name="message">要定价的消息（不修改）。</param>
    /// <returns>内容与角色框架的 token 数；system 角色走 <see cref="EstimateSystemMessage"/>。</returns>
    public static int EstimateMessage(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return message.Role == "system"
            ? EstimateSystemMessage(message)
            : EstimateContent(message.Content) + RoleOverhead;
    }

    /// <summary>
    /// 给规范请求信封里的工具 schema 定价（上游 <c>estimateToolsTokens</c>）。
    /// </summary>
    /// <param name="tools">规范信封的工具声明；任何请求之前为 <see langword="null"/>。</param>
    /// <returns>启发式工具 schema token 数；缺席或空时是 0。</returns>
    /// <remarks>
    /// <para>
    /// <b>只给信封里唯一的定价字段定价。</b> 系统提示词是表面节点、不是信封元数据，
    /// 所以这里不看它。
    /// </para>
    /// <para>
    /// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游入参是整个
    /// <c>EpochHeader</c>，但这条函数只读它的 <c>tools</c> 一格。本仓
    /// <c>EpochHeader</c> 在 <c>Dsh.Session</c>，而 <c>Dsh.Session</c> 引用
    /// <c>Dsh.Ai</c>（方向相反）⇒ 收成 <c>IReadOnlyList&lt;ToolSchema&gt;?</c>。
    /// 观察面完全一致（缺席与空列表都归 0），且不为此在 <c>Dsh.Ai</c> 里引入反向依赖。
    /// 判据侧传 <c>header.Tools</c> 即可，与上游传整个头等价。
    /// </para>
    /// </remarks>
    public static int EstimateToolsTokens(IReadOnlyList<ToolSchema>? tools)
    {
        if (tools is null || tools.Count == 0)
        {
            return 0;
        }

        return CeilDivide(Encode(tools).Length, CharsPerToken) + BlockOverhead;
    }

    /// <summary>非负数除以 <paramref name="divisor"/> 后向上取整（等价于 <c>Math.ceil(x / d)</c>）。</summary>
    private static int CeilDivide(int value, int divisor) => (value + divisor - 1) / divisor;

    /// <summary>
    /// 把一个块／一个工具声明列表写成紧凑 JSON（等价于 <c>JSON.stringify(value)</c> 的**密度**语义）。
    /// </summary>
    /// <param name="value">要编码的块或工具声明列表。</param>
    /// <returns>紧凑 JSON 文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 手写、不走 <c>JsonSerializer</c>。</b> 反射序列化在本工程触发
    /// <c>IL2026</c>（trim）与 <c>IL3050</c>（AOT）——本仓把警告当错误，也不许把
    /// 反射路径带进 AOT 目标。逐个子类手写反而更贴近上游那个对象字面量的形状。
    /// </para>
    /// <para>
    /// <b>用 <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/>。</b> 默认编码器会把
    /// 非 ASCII 与 <c>&lt;</c>／<c>&amp;</c>／<c>+</c> 转成 <c>\uXXXX</c>，长度就与
    /// <c>JSON.stringify</c> 不同了；换掉它之后两侧都原样输出。与
    /// <c>Dsh.Acp</c> 的 <c>Quote</c>／<c>AcpModelControl</c> 同一处置。
    /// </para>
    /// </remarks>
    private static string Encode(object? value)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        var options = new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Indented = false,
        };
        using (var writer = new Utf8JsonWriter(buffer, options))
        {
            switch (value)
            {
                case ContentBlock block:
                    WriteBlock(writer, block);
                    break;

                case IReadOnlyList<ToolSchema> tools:
                    WriteTools(writer, tools);
                    break;

                default:
                    throw new InvalidOperationException(
                        $"token estimate: no wire shape for {value?.GetType().Name ?? "null"}");
            }
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>按上游对象字面量的键顺序写出一个块的紧凑 JSON。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="block">要写的块。</param>
    private static void WriteBlock(Utf8JsonWriter writer, ContentBlock block)
    {
        writer.WriteStartObject();
        writer.WriteString("type", block.Type);

        switch (block)
        {
            case TextBlock text:
                writer.WriteString("text", text.Text);
                break;

            case ReasoningBlock reasoning:
                writer.WriteString("text", reasoning.Text);
                break;

            case ToolCallBlock call:
                writer.WriteString("id", call.Id.Value);
                writer.WriteString("name", call.Name);
                writer.WriteString("arguments", call.Arguments);
                break;

            case ToolAdditionBlock addition:
                writer.WriteString("toolName", addition.ToolName);
                break;

            case ToolRemovalBlock removal:
                writer.WriteString("toolName", removal.ToolName);
                break;

            case FileBlock file:
                WriteAttachment(writer, "attachment", file.Attachment);
                break;

            case ImageBlock image:
                WriteAttachment(writer, "attachment", image.Attachment);
                break;

            default:
                // 认不出的子类：只有 type 标签。上游对 merge-extensible 的未知块用的也是
                // 它自身那个对象字面量，本仓能给的最保守等价物就是这条标签。
                break;
        }

        writer.WriteEndObject();
    }

    /// <summary>写出一个图片附件引用（不含卸载标记）。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="name">属性名。</param>
    /// <param name="attachment">附件引用。</param>
    private static void WriteAttachment(Utf8JsonWriter writer, string name, ImageAttachmentRef attachment)
    {
        writer.WriteStartObject(name);
        writer.WriteString("attachmentId", attachment.AttachmentId.Value);
        writer.WriteString("mediaType", ImageMediaTypes.ToWire(attachment.MediaType));
        writer.WriteNumber("bytes", attachment.Bytes);
        writer.WriteNumber("width", attachment.Width);
        writer.WriteNumber("height", attachment.Height);
        writer.WriteEndObject();
    }

    /// <summary>写出一个文件附件引用。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="name">属性名。</param>
    /// <param name="attachment">附件引用。</param>
    private static void WriteAttachment(Utf8JsonWriter writer, string name, FileAttachmentRef attachment)
    {
        writer.WriteStartObject(name);
        writer.WriteString("attachmentId", attachment.AttachmentId.Value);
        writer.WriteString("name", attachment.Name);
        writer.WriteNumber("bytes", attachment.Bytes);
        writer.WriteEndObject();
    }

    /// <summary>写出工具声明数组的紧凑 JSON。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="tools">工具声明。</param>
    private static void WriteTools(Utf8JsonWriter writer, IReadOnlyList<ToolSchema> tools)
    {
        writer.WriteStartArray();
        foreach (var tool in tools)
        {
            writer.WriteStartObject();
            writer.WriteString("name", tool.Name);
            writer.WriteString("description", tool.Description);
            writer.WritePropertyName("parameters");
            WriteParameters(writer, tool.Parameters);
            if (tool.DeferLoading)
            {
                writer.WriteBoolean("deferLoading", true);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>写出 schema 参数容器（值可能是嵌套字典或标量）。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="parameters">参数容器。</param>
    private static void WriteParameters(Utf8JsonWriter writer, IReadOnlyDictionary<string, object?> parameters)
    {
        writer.WriteStartObject();
        foreach (var (key, value) in parameters)
        {
            writer.WritePropertyName(key);
            WriteScalar(writer, value);
        }

        writer.WriteEndObject();
    }

    /// <summary>写出一个参数值（字典／列表／字符串／数字／布尔／空）。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="value">参数值。</param>
    private static void WriteScalar(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;

            case string text:
                writer.WriteStringValue(text);
                break;

            case bool flag:
                writer.WriteBooleanValue(flag);
                break;

            case int number:
                writer.WriteNumberValue(number);
                break;

            case long number:
                writer.WriteNumberValue(number);
                break;

            case double number:
                writer.WriteNumberValue(number);
                break;

            case IReadOnlyDictionary<string, object?> nested:
                WriteParameters(writer, nested);
                break;

            case IEnumerable<object?> items:
                writer.WriteStartArray();
                foreach (var item in items)
                {
                    WriteScalar(writer, item);
                }

                writer.WriteEndArray();
                break;

            default:
                throw new InvalidOperationException(
                    $"token estimate: unsupported schema value {value.GetType().Name}");
        }
    }
}
