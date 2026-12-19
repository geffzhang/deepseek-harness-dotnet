namespace Dsh.Acp;

using Dsh.Ai;
using Dsh.Tools;

/// <summary>
/// MCP 工具结果图片准入所需的宿主服务（上游 <c>resolveImageAdmission</c> 读取的
/// <c>ctx.get('attachments')</c>、<c>ctx.get('llm')</c> 与执行身份上的模型路由）。
/// </summary>
/// <param name="StoreMounted">附件存储是否在场；缺席时整批拒绝。</param>
/// <param name="SaveImages">按入参顺序保存图片并返回同序 durable 引用。</param>
/// <param name="LlmMounted">模型目录服务是否在场；缺席时路由无法解析。</param>
/// <param name="ResolveRoute">从执行身份解析当前模型路由；无法解析时返回 <see langword="null"/>。</param>
/// <param name="ResolveModelInfo">模型目录的精确路由查询。</param>
/// <remarks>
/// <para>
/// <b>与 <see cref="AcpAdmissionServices"/> 同款形状差：</b>上游用 <c>undefined</c> 表达
/// 服务缺席，本仓用显式布尔位，委托始终非空（缺席时夹具给「被调用即抛」的哨兵）。
/// 因此触发服务门会得到<b>准确的诊断文本</b>而不是空引用崩溃，判据可逐档断言。
/// </para>
/// <para>
/// <b>路由为何是接缝而不是读 <c>ToolExecution</c> 的字段：</b>上游
/// <c>resolveImageAdmission</c> 读 <c>exec.agent?.session.requestHeader()?.config</c>
/// 回退 <c>exec.agent?.options</c>，而本仓 <see cref="ToolExecution.Agent"/> 是不可解释的
/// 作用域键（工具层不认识代理类型，见 <c>C309</c>）；知道代理会话与选项的是装配处，
/// 因此由宿主经 <see cref="ResolveRoute"/> 给出解析结果。
/// </para>
/// </remarks>
public sealed record AcpMcpImageAdmissionServices(
    bool StoreMounted,
    Func<IReadOnlyList<AcpSavedImage>, ValueTask<IReadOnlyList<ImageAttachmentRef>>> SaveImages,
    bool LlmMounted,
    Func<ToolExecution, AcpAdmissionRoute?> ResolveRoute,
    Func<string, string, CancellationToken, ValueTask<LlmModelInfo?>> ResolveModelInfo);
