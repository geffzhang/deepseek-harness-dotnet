namespace Dsh.Agent.Maf;

using Dsh.Ai;
using Dsh.Config;
using Microsoft.Extensions.AI;

/// <summary>
/// <c>B4</c> 装配第一步：把 dsh 的工具声明（<see cref="ToolSchema"/>）
/// 投影成给 MAF／M.E.AI 看的 <see cref="AIFunction"/> 形状。
/// </summary>
/// <remarks>
/// <para>
/// 宿主拿 <c>ToolRuntime.Schemas(scope)</c> 的输出交给这里，再把结果传给
/// <see cref="DshAgent(IChatClient, IReadOnlyList{AIFunction})"/>；
/// 本类**不引用** <c>Dsh.Tools</c>，不构造 <c>ToolRuntime</c>，
/// 避免把整个工具运行时拖进 MAF 外壳的装配路径。
/// </para>
/// <para>
/// ⚠️ <c>ToolRuntime.Schemas()</c> 的白名单是
/// <c>name / description / parameters</c>：<c>DeferLoading</c> 与其它元数据
/// 一律不进模型输入（请求字节的一部分）。
/// 本类只投影这三样，不把 <c>DeferLoading</c> 拼进 schema 文本。
/// </para>
/// <para>
/// ⚠️ 参数 schema 用 <see cref="JsonConfig.Dump"/> 逐字写成 JSON 文本：
/// 它是手写分支的无反射 dumper，在本工程
/// <c>IsAotCompatible + EnableAotAnalyzer</c> 下不会引入
/// <c>JsonSerializer.Serialize&lt;object&gt;</c> 那种反射路径。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只落「声明 → 形状」这一段。
/// 工具执行链仍自建在 <c>Dsh.Tools</c>（<c>C024</c>），
/// <c>DshToolAdapter.InvokeCoreAsync</c> 仍具名拒绝（<c>C027</c>）；
/// 模型请求里工具声明怎么随会话变化（tool-addition／tool-removal）属 B4 后续。
/// </para>
/// </remarks>
public static class DshToolDeclarations
{
    /// <summary>按源顺序把每份工具声明投影成一份 <c>AIFunction</c> 形状。</summary>
    public static IReadOnlyList<AIFunction> FromSchemas(IReadOnlyList<ToolSchema> schemas)
    {
        ArgumentNullException.ThrowIfNull(schemas);

        var functions = new List<AIFunction>(schemas.Count);
        foreach (var schema in schemas)
        {
            var json = JsonConfig.Dump(schema.Parameters);
            functions.Add(new DshToolAdapter(schema.Name, schema.Description, json));
        }

        return functions;
    }
}
