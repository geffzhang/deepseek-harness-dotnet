namespace Dsh.Compaction;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 摘要器：把一段将被遮蔽的历史变成一段摘要（上游 <c>summarizer.ts</c> 的 <see cref="Summarize"/> 缝）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是一道缝（seam），不是一个实现。</b> 上游把"调模型"这件事抽成接口，
/// 原因有三：
/// </para>
/// <list type="bullet">
/// <item>摘要可能要换模型（比主对话便宜的那个），而"哪个模型"是配置；</item>
/// <item>它要能被替换成"不调模型直接返回固定文本"，用于**判据**——
/// 否则压缩事务的每条判据都要一个真的模型服务；</item>
/// <item>不同的摘要策略（框架文字、保留哪些块）属于调用方，不属于事务。</item>
/// </list>
/// <para>
/// <b>⚠️ 所以本仓把它做成委托而不是类。</b> 一个抽象基类会诱使实现方塞状态进去
/// （重试计数、缓存），而那些状态属于外层循环，不属于这里。
/// </para>
/// </remarks>
/// <param name="input">这次要总结什么（被遮蔽的块、保留的块、上限）。</param>
/// <param name="session">会话（摘要器可能需要读更早的上下文）。</param>
/// <param name="cancellation">取消信号。</param>
/// <returns>摘要结果。</returns>
public delegate Task<SummaryResult> Summarizer(
    SummarizationInput input,
    Session session,
    CancellationToken cancellation = default);

/// <summary>一次摘要请求的输入（上游 <c>SummarizationInput</c>）。</summary>
/// <param name="Shadowed">将被遮蔽的内容块（历史本体）。</param>
/// <param name="Retained">保留的内容块（尾巴，给模型当"当前在做什么"的锚）。</param>
/// <param name="ShadowedSeqs">将被遮蔽的表面节点序号。</param>
/// <param name="MaxTokens">摘要的 token 上限。</param>
/// <remarks>
/// <b>⚠️ <see cref="Retained"/> 不是"顺便给点上下文"。</b> 只给被遮蔽的历史，模型会写出一段
/// "从别处开始"的摘要——而它后面紧接着的就是保留的尾巴，两者**接不上**。
/// 给尾巴是为了让摘要能"承上启下"。
/// </remarks>
public sealed record SummarizationInput(
    IReadOnlyList<ContentBlock> Shadowed,
    IReadOnlyList<ContentBlock> Retained,
    IReadOnlyList<SessionSeq> ShadowedSeqs,
    int MaxTokens);

/// <summary>一次摘要的结果（上游 <c>SummaryResult</c>）。</summary>
/// <param name="Summary">摘要正文块。</param>
/// <param name="TokenCount">这次摘要花掉的 token（用于统计）。</param>
public sealed record SummaryResult(IReadOnlyList<ContentBlock> Summary, long TokenCount);

/// <summary>摘要失败后能否恢复（上游 <see cref="RegionDependencies.Recover"/>）。</summary>
/// <remarks>
/// <b>⚠️ 它返回 <see langword="true"/> 表示"已做过修复，可以再试一次"。</b>
/// 典型场景是图片卸载：模型报 <c>IMAGE_OFFLOAD_REQUIRED</c>，卸载器改过历史之后重试能过。
/// 返回 <see langword="false"/> 表示这个错没法就地修复，要往外抛。
/// </remarks>
public delegate bool SummaryRecovery(Exception error, Session session, IReadOnlyList<SessionSeq> shadowedSeqs);
