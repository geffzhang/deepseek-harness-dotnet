namespace Dsh.TokenMeter;

using Dsh.Ai;

/// <summary>
/// 固定密度的启发式 token 计价（上游 <c>token-meter/src/estimate.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是"还没有精确分词时的估算"，不是计量。</b> 上游注释：*"Fixed text-density estimate used
/// until exact tokenization is needed."* 所以它的价值不在精度，而在**同一份内容永远算出同一个数**
/// ——上游模块注释强调这一点：*"so both surfaces price identical content to identical numbers."*
/// </para>
/// <para>
/// <b>⚠️ 为什么"同一个数"这么重要。</b> 压缩决策（§577 选区间、§580 算预算）全都读这个数：
/// 若同一个内容在两处算出不同的 token 数，就会出现"按 A 的账决定压缩、按 B 的账判断是否超限"，
/// 于是压缩在错误的时刻触发、或该触发时没触发。**那种错很难归因。**
/// </para>
/// <para>
/// <b>⚠️ 所有取整都是向上（<c>Ceiling</c>）。</b> 低估 token 会让预算算得比实际宽——
/// 那意味着请求可能在"看起来没超"的时候被 provider 拒掉。**宁可高估。**
/// </para>
/// </remarks>
public static class TokenEstimator
{
    /// <summary>固定文本密度的分母（上游 <c>CHARS_PER_TOKEN</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 4 个字符换 1 个 token 是一个粗估。</b> 英文大致是 4，中文通常更接近 1–2。
    /// 所以这个估算对中文内容会**明显低估**——而低估正是这里最不该有的方向。
    /// 本仓如实照抄上游的常量，因为**换掉它就与上游的账不一致**了；要改密度应该作为一个
    /// 独立的、有意的决定（并且同时改两处消费者）。
    /// </remarks>
    public const int CharsPerToken = 4;

    /// <summary>每个块的结构开销（上游 <c>BLOCK_OVERHEAD</c>）。</summary>
    public const int BlockOverhead = 4;

    /// <summary>每条消息的角色框架开销（上游 <c>ROLE_OVERHEAD</c>）。</summary>
    public const int RoleOverhead = 4;

    /// <summary>
    /// 按递归结构给一组内容块计价。
    /// </summary>
    /// <param name="blocks">要计价的内容块。</param>
    /// <returns>含每块结构开销的启发式 token 数。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三种块三种算法，不能统一成"序列化后除以 4"：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b>文本／推理</b>：按文本长度算，加块开销。**不序列化**——文本块序列化成 JSON
    /// 会把引号和转义也算进去，凭空多出几十个字符。</item>
    /// <item><b>工具调用</b>：名字与参数**分别**算再相加。参数通常是 JSON 字符串，
    /// 按它自己的长度算比整个块序列化更接近实际。</item>
    /// <item><b>其余（含图片引用）</b>：按结构 JSON 的长度算。上游注释：
    /// 图片的请求价格是**路由拥有**的（不同 provider 对图片计费不同），
    /// 所以这里只给一个保守的结构价。</item>
    /// </list>
    /// </remarks>
    public static int EstimateContent(IReadOnlyList<ContentBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        var tokens = 0;
        foreach (var block in blocks)
        {
            tokens += block switch
            {
                // 文本与推理块：按文本长度，不分词、不序列化。
                TextBlock text => Ceil(text.Text.Length) + BlockOverhead,
                ReasoningBlock reasoning => Ceil(reasoning.Text.Length) + BlockOverhead,

                // 工具调用：名字与参数分别算。
                ToolCallBlock call => Ceil(call.Name.Length) + Ceil(call.Arguments.Length) + BlockOverhead,

                // 其余（图片引用等）：结构 JSON 的长度。
                _ => EstimateStructuralBlock(block),
            };
        }

        return tokens;
    }

    /// <summary>
    /// 给一个块的**结构**计价（上游 <c>estimateStructuralBlock</c>）。
    /// </summary>
    /// <param name="block">要计价的块。</param>
    /// <returns>结构开销加 JSON 长度的启发式 token 数。</returns>
    /// <remarks>
    /// <b>⚠️ 图片块要**去掉 <c>Offloaded</c> 标记**再序列化。</b> 上游做的是
    /// <c>const { offloaded: _offloaded, ...reference } = block</c>——把那个字段摘掉。
    /// 理由：卸载标记是**本地的**状态，它不影响请求里那张图的价格（卸载后发的是占位符，
    /// 而占位符的价格由路由拥有）。把它算进结构价，会让"刚卸载完"的图片凭空变贵或变便宜。
    /// </remarks>
    public static int EstimateStructuralBlock(ContentBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);

        // 图片块：摘掉卸载标记再计价。
        var json = block switch
        {
            ImageBlock image => SerializeImageReference(image),
            _ => SerializeBlock(block),
        };

        return BlockOverhead + Ceil(json.Length);
    }

    /// <summary>
    /// 给一条模型可见消息计价（上游 <c>estimateMessage</c>）。
    /// </summary>
    /// <param name="message">要计价的消息。</param>
    /// <returns>内容与角色框架的启发式 token 数。</returns>
    /// <remarks>
    /// <b>⚠️ 系统消息走另一条路（见 <see cref="EstimateSystemMessage"/>）。</b>
    /// 它不加块级开销、只加角色开销——这个区别很容易写错，而写错的后果是
    /// 每个请求都系统性高估或低估一点，长期累积成一个稳定的偏差。
    /// </remarks>
    public static int EstimateMessage(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return message is SystemMessage
            ? EstimateSystemMessage(message)
            : EstimateContent(message.Content) + RoleOverhead;
    }

    /// <summary>
    /// 给渲染后的系统提示计价（上游 <c>estimateSystemMessage</c>）。
    /// </summary>
    /// <param name="message">系统角色的消息。</param>
    /// <returns>系统提示的启发式 token 数；空内容时为 0。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 没有块级开销，只加角色开销。</b> 上游注释：*"Adapters serialize the prompt as a plain
    /// string — a system-role message or the request's system field — not as a typed content block,
    /// so the price is text density plus role framing with no per-block overhead."*
    /// </para>
    /// <para>
    /// <b>⚠️ 空内容返回 0，而不是只返回角色开销。</b> 上游注释：*"0 for empty content
    /// ('no system prompt')"*。一个空系统提示等于"没有系统提示"——给它算 4 个 token
    /// 会让"没有系统提示"和"有一个极短的系统提示"看起来一样贵。
    /// </para>
    /// </remarks>
    public static int EstimateSystemMessage(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Content.Count == 0) return 0;

        var characters = 0;
        foreach (var block in message.Content)
        {
            characters += block is TextBlock text
                ? text.Text.Length
                : SerializeBlock(block).Length;
        }

        return Ceil(characters) + RoleOverhead;
    }

    /// <summary>
    /// 给规范请求信封里的工具 schema 部分计价（上游 <c>estimateToolsTokens</c>）。
    /// </summary>
    /// <param name="tools">工具 schema 的 JSON 表示；无工具时为 <see langword="null"/>。</param>
    /// <returns>工具 schema 的启发式 token 数；缺席或为空时 0。</returns>
    /// <remarks>
    /// <b>⚠️ 信封里只有这一项计价。</b> 上游注释：*"the envelope's only priced field, since the
    /// system prompt is a surface node"*——系统提示作为表面节点单独计价（见
    /// <see cref="EstimateSystemMessage"/>），所以这里**不能重复算它**。
    /// </remarks>
    public static int EstimateToolsTokens(string? toolsJson)
    {
        if (string.IsNullOrEmpty(toolsJson)) return 0;
        return Ceil(toolsJson.Length) + BlockOverhead;
    }

    /// <summary>向上取整的字符密度换算。</summary>
    /// <param name="characters">字符数。</param>
    /// <returns>token 数（向上取整）。</returns>
    private static int Ceil(int characters) =>
        (int)Math.Ceiling((double)characters / CharsPerToken);

    /// <summary>把一个块序列化成 JSON（与上游 <c>JSON.stringify</c> 同形）。</summary>
    /// <param name="block">块。</param>
    /// <returns>JSON 文本。</returns>
    /// <remarks>
    /// <b>⚠️ 这是"长度估算"，不是协议序列化。</b> 它只需要与上游产生**同样多的字符**，
    /// 不需要与真实请求的 JSON 一模一样。字段顺序、空白都不影响——只影响长度时，
    /// 一个紧凑的表示就够。
    /// </remarks>
    private static string SerializeBlock(ContentBlock block) => block switch
    {
        TextBlock text => $"{{\"type\":\"text\",\"text\":{Quote(text.Text)}}}",
        ReasoningBlock reasoning => $"{{\"type\":\"reasoning\",\"text\":{Quote(reasoning.Text)}}}",
        ToolCallBlock call =>
            $"{{\"type\":\"tool-call\",\"name\":{Quote(call.Name)},\"arguments\":{Quote(call.Arguments)}}}",
        ImageBlock image => SerializeImageReference(image),
        _ => $"{{\"type\":{Quote(block.Type)}}}",
    };

    /// <summary>序列化图片引用，**不含**卸载标记。</summary>
    /// <param name="image">图片块。</param>
    /// <returns>JSON 文本。</returns>
    /// <remarks>
    /// <b>⚠️ 卸载标记被有意排除</b>（见 <see cref="EstimateStructuralBlock"/> 的说明）。
    /// </remarks>
    private static string SerializeImageReference(ImageBlock image) =>
        "{\"type\":\"image\",\"attachment\":"
        + Quote(image.Attachment.AttachmentId.Value)
        + ",\"mediaType\":"
        + Quote(image.Attachment.MediaType.ToWire())
        + ",\"bytes\":"
        + image.Attachment.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "}";

    /// <summary>把文本包成 JSON 字符串字面量（含转义）。</summary>
    /// <param name="value">原文。</param>
    /// <returns>JSON 字面量。</returns>
    /// <remarks>
    /// <b>⚠️ 手写转义而不是用 <c>JsonSerializer</c>。</b> 本仓开着 AOT + Trim，
    /// <c>JsonSerializer.Serialize&lt;T&gt;</c> 在 AOT 下会触发 IL2026 警告（而本仓警告即错误）。
    /// 这里只需要"产生同样多的字符"，手写这几个转义足够。
    /// </remarks>
    private static string Quote(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            builder.Append(ch switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => ch.ToString(),
            });
        }

        builder.Append('"');
        return builder.ToString();
    }
}
