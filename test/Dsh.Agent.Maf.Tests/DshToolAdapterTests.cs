namespace Dsh.Agent.Maf.Tests;

using System.Text.Json;
using Microsoft.Extensions.AI;

/// <summary>
/// §341 —— <c>C024</c> / D3：<c>DshToolAdapter : AIFunction</c> 声明形状的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **探针先行**：临时空子类实测 1.28.0 的 <c>AIFunction</c> 只要求重写
/// <c>InvokeCoreAsync</c>；<c>AsDeclarationOnly()</c> 产出同名同 schema 的纯声明，
/// <c>UnderlyingMethod == null</c>。探针跑完即删。
/// </para>
/// <para>
/// ⚠️ **判重**：全仓 <c>src/</c>／<c>test/</c> 此前没有任何 <c>AIFunction</c> 子类，
/// 只有 <c>Dsh.Ai.ChatClient</c> 消费 <c>AIFunctionDeclaration</c>；
/// 「工具声明转成 MAF 能看的形状」这一格是第一次落地。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉名称/描述逐字、T2 只钉「绝不被 MAF 调用」、
/// T3 只钉两档 schema 逐字不串味；每条配正对照。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只落声明形状，执行链仍自建在 <c>Dsh.Tools</c>；
/// 适配器尚未接入 <c>DshAgent</c>（进请求的方式由 B4 装配时决定）。
/// <c>C024</c> 保持 <c>accepted</c>。
/// </para>
/// </remarks>
public sealed class DshToolAdapterTests
{
    private const string SchemaA =
        """{"type":"object","properties":{"path":{"type":"string"}}}""";

    private const string SchemaB =
        """{"type":"object","properties":{"count":{"type":"integer"}}}""";

    [Fact]
    public void ADeclarationProjectsItsNameAndDescriptionVerbatim()
    {
        var adapter = new DshToolAdapter("read_file", "Reads a file", SchemaA);

        // 本条**只钉名称与描述**逐字，schema 内容留给 T3。
        Assert.Equal("read_file", adapter.Name);
        Assert.Equal("Reads a file", adapter.Description);

        // 正对照：AsDeclarationOnly 拿到的是同一份声明，不是另一个替身。
        var declaration = adapter.AsDeclarationOnly();
        Assert.Equal("read_file", declaration.Name);
        Assert.Equal(JsonValueKind.Object, declaration.JsonSchema.ValueKind);
    }

    [Fact]
    public async Task AnAdapterNeverExecutesThroughTheMafFunctionLoop()
    {
        var adapter = new DshToolAdapter("read_file", "Reads a file", SchemaA);

        // 正对照：确实是 M.E.AI 的 AIFunction，且没有借反射方法体。
        Assert.IsAssignableFrom<AIFunction>(adapter);
        Assert.Null(adapter.UnderlyingMethod);

        // 本条**只钉不执行**：C027 已关闭内置函数调用循环，
        // 让 AIFunction 可被调用就等于给审批/策略/审计留了暗门。
        var refusal = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await adapter.InvokeAsync(new AIFunctionArguments()); });
        Assert.Contains("DshToolAdapter", refusal.Message);
        Assert.Contains("C027", refusal.Message);
    }

    [Fact]
    public void EachAdapterKeepsItsOwnSchemaVerbatim()
    {
        var schemas = new[] { SchemaA, SchemaB };
        var adapters = schemas
            .Select(schema => new DshToolAdapter("t", "d", schema))
            .ToArray();

        // 本条**只钉**两档 schema 逐字保真、互不串味
        //（属性组合 ≠ 固定单点：只造一个适配器抓不到「一律用同一份 schema」）。
        var projected = adapters
            .Select(adapter => adapter.JsonSchema.GetRawText())
            .ToArray();
        Assert.Equal(schemas, projected);
        Assert.Equal(JsonValueKind.Object, adapters[0].JsonSchema.ValueKind);
    }
}
