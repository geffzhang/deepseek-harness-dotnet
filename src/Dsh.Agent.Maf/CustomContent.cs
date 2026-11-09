namespace Dsh.Agent.Maf;

using System.Text.Json;
using Microsoft.Extensions.AI;

/// <summary>
/// <c>tool-addition</c> 在 MAF 边界的承载类型：M.E.AI 的内置 <see cref="AIContent"/>
/// 子类里没有这一块（<c>N006</c>）。
/// </summary>
/// <remarks>
/// 会话格式层的 <c>ToolAdditionBlock</c> 是 dsh 自己的闭合联合，不能跨 MAF 边界直接传；
/// 这里只承载边界上需要的 <c>ToolName</c>，不把内联工具定义带过来。
/// </remarks>
public sealed class ToolAdditionContent(string toolName) : AIContent
{
    /// <summary>被激活的工具名。</summary>
    public string ToolName { get; set; } = toolName;
}

/// <summary>
/// <c>tool-removal</c> 在 MAF 边界的承载类型（<c>N006</c>）。
/// </summary>
public sealed class ToolRemovalContent(string toolName) : AIContent
{
    /// <summary>被移除的工具名。</summary>
    public string ToolName { get; set; } = toolName;
}

/// <summary>
/// 把两个自定义内容块**显式注册**到 M.E.AI 的多态配置（<c>N006</c> 的 AOT 硬约束）。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ AOT 不能靠反射发现派生类型。<c>AIJsonUtilities.AddAIContentType</c> 是 10.11.0
/// 官方给的显式注册入口，它往 <c>AIContent</c> 的多态配置里加一个带 <c>$type</c>
/// discriminator 的 modifier；注册缺失时跨 <c>AIContent</c> 声明类型序列化会**失败或静默丢块**。
/// </para>
/// <para>
/// ⚠️ <c>AIJsonUtilities.DefaultOptions</c> 是只读 singleton 且已含源生成契约；
/// 10.11.0 公开面没有 <c>CreateDefaultOptions</c>（探针实测 <c>CS0117</c>），
/// 所以这里用 <c>new JsonSerializerOptions(AIJsonUtilities.DefaultOptions)</c> 取可写副本，
/// 注册完立刻 <c>MakeReadOnly()</c>：注册只许发生在构造期，运行期不许临时改动多态表。
/// </para>
/// <para>
/// ⚠️ 探针实测（§328）：两个 discriminator 落在 JSON 的 <c>$type</c> 上，逐字为
/// <c>tool-addition</c>／<c>tool-removal</c>；往返后仍是两个具体子类、<c>ToolName</c> 不变；
/// 整段代码在 <c>IsAotCompatible=true</c> ＋ Trim/AOT 分析器下 0 警告 0 错误。
/// </para>
/// </remarks>
public static class DshAgentContentOptions
{
    /// <summary><c>tool-addition</c> 的线上 discriminator，逐字来自上游内容块词表。</summary>
    public const string ToolAdditionDiscriminator = "tool-addition";

    /// <summary><c>tool-removal</c> 的线上 discriminator，逐字来自上游内容块词表。</summary>
    public const string ToolRemovalDiscriminator = "tool-removal";

    /// <summary>造一份**已注册、只读、源生成**的序列化选项。</summary>
    public static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(AIJsonUtilities.DefaultOptions);
        AIJsonUtilities.AddAIContentType<ToolAdditionContent>(options, ToolAdditionDiscriminator);
        AIJsonUtilities.AddAIContentType<ToolRemovalContent>(options, ToolRemovalDiscriminator);
        options.MakeReadOnly();
        return options;
    }
}
