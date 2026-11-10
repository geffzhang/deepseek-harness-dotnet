namespace Dsh.Agent.Maf;

using System.Text.Json;
using Microsoft.Extensions.AI;

/// <summary>
/// <c>C024</c> / D3 的 <c>AIFunction</c> 形状：把 dsh 工具声明投影成 MAF 能看的形状，
/// **不承载执行语义**。
/// </summary>
/// <remarks>
/// <para>
/// 设计文档 <c>07-agent-runtime-maf.md</c> D3：dsh 的顺序预检 → 并行执行（上限 10）
/// → 按源顺序合成全在 <c>Dsh.Tools</c>／<c>Dsh.AgentLoop</c> 自建；
/// <c>AIFunction</c> 只是「给 MAF 看的形状」，不是执行语义的归属地。
/// 本类因此只带三元组 <see cref="Name"/>／<see cref="Description"/>／
/// <see cref="JsonSchema"/>，没有任何工具体。
/// </para>
/// <para>
/// <see cref="InvokeCoreAsync"/> 一律抛具名拒绝：MAF 的
/// <c>FunctionInvokingChatClient</c> 若拿到一个可调用的 <c>AIFunction</c> 就会
/// 自己把工具跑掉，而 <c>C027</c> 已决定本仓**关闭内置函数调用循环**、
/// 自行消费 <c>FunctionCallContent</c>。让它「能被调用」就是给将来留一条
/// 绕过审批／策略／审计的暗门。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只落声明形状。尚未接入 <c>DshAgent</c>
/// （工具声明怎么进请求由 B4 装配时决定），本类也**不引用** <c>Dsh.Tools</c>
/// （零新增跨工程依赖）：<c>ToolSchema → AIFunction</c> 的投影由宿主显式构造，
/// schema 是已校验的 JSON 文本，逐字保真、不偷偷改写。
/// </para>
/// <para>
/// ⚠️ **探针先行（§341）**：临时空子类实测 1.28.0 的 <c>AIFunction</c>
/// 只要求重写 <c>InvokeCoreAsync(AIFunctionArguments, CancellationToken)</c>；
/// <c>Name/Description/JsonSchema</c> 可 override，<c>AsDeclarationOnly()</c>
/// 产出同名同 schema 的声明，<c>UnderlyingMethod == null</c>。
/// </para>
/// </remarks>
public sealed class DshToolAdapter : AIFunction
{
    private readonly string _name;
    private readonly string _description;
    private readonly JsonElement _jsonSchema;

    /// <summary>从一个已校验的 dsh 工具声明造形状。</summary>
    /// <param name="name">工具名（逐字保真）。</param>
    /// <param name="description">工具描述（逐字保真）。</param>
    /// <param name="jsonSchema">完整的 JSON Schema 文档文本（逐字保真）。</param>
    public DshToolAdapter(string name, string description, string jsonSchema)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(description);
        ArgumentException.ThrowIfNullOrEmpty(jsonSchema);

        _name = name;
        _description = description;
        using var document = JsonDocument.Parse(jsonSchema);
        _jsonSchema = document.RootElement.Clone();
    }

    /// <inheritdoc />
    public override string Name => _name;

    /// <inheritdoc />
    public override string Description => _description;

    /// <inheritdoc />
    public override JsonElement JsonSchema => _jsonSchema;

    /// <inheritdoc />
    protected override ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException(
            "DshToolAdapter is a declaration-only shape; tool execution is owned by "
            + "Dsh.Tools (C024/C030) and the MAF function-invoking loop is disabled (C027).");
}
