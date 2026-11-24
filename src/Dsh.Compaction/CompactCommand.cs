namespace Dsh.Compaction;

using Dsh.Commands;
using Dsh.Cordis;

/// <summary>
/// <c>/compact</c> 的完整处理器（上游 <c>command-compact</c> 的 <c>executeCompact</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一片把三段接起来</b>：§583 的判定与措辞（<see cref="CompactCommandOutcome"/>）、
/// §605 的人工压缩入口（<see cref="AutomaticCompaction.CompactNowAsync"/>）、
/// 以及 §607 刚落的命令解析（<see cref="CommandLine"/>）。
/// </para>
/// <para>
/// <b>⚠️ 它只落"执行"这一段，不落注册表。</b> 上游的 <c>apply</c> 要 <c>ctx.commands.register</c>——
/// 那是一个 <c>TypertRemoteService</c>（作用域层、诊断、UI 请求生命周期）。
/// 本仓没有那套容器，所以这里交出**一个可被任何注册表调用的执行函数**。
/// </para>
/// </remarks>
public static class CompactCommand
{
    /// <summary>命令名（不含前导斜杠）。</summary>
    public const string Name = "compact";

    /// <summary>发现 UI 里的一句话说明。</summary>
    public const string Description = "Compact older conversation history";

    /// <summary>
    /// 执行一次 <c>/compact</c>。
    /// </summary>
    /// <param name="rawInput">命令名之后的**原文**（含分隔空白）。</param>
    /// <param name="host">宿主能力。</param>
    /// <param name="maxTokens">摘要的 token 上限。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>命令结果（成功消息或错误消息，都已成文）。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 顺序：先校验零参，再执行。</b> 带了参数就直接回用法提示——
    /// **不去压缩**。上游 <c>executeCompact</c> 的第一句就是这个判断。
    /// </para>
    /// <para>
    /// <b>⚠️ 校验用 <c>trim</c> 之后的长度。</b> <c>/compact   </c>（尾部空格）算不带参数：
    /// 用户没打算传东西，只是多按了空格。按原始长度判会让一个多余空格就报用法错误。
    /// 那件事在 <see cref="CompactCommandOutcome.RejectArguments"/> 里已经定了，这里直接复用。
    /// </para>
    /// <para>
    /// <b>⚠️ "没有可压缩的历史"是成功，不是失败。</b> 上游返回
    /// <c>{ kind: 'success', text: 'No compactable history yet.' }</c>——
    /// **命令做对了，只是没什么可做**。把它报成错误会让用户以为出了问题。
    /// </para>
    /// <para>
    /// <b>⚠️ 取消优先于错误分类。</b> 取消时底层可能抛任意异常，而"用户按了取消"是唯一准确的解释。
    /// 见 <see cref="CompactCommandOutcome.Classify"/> 的说明。
    /// </para>
    /// </remarks>
    public static async Task<CompactCommandResult> ExecuteAsync(
        string rawInput,
        CompactionHost host,
        int maxTokens,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        // ① 零参校验（带参数就直接回用法，不压）。
        var usage = CompactCommandOutcome.RejectArguments(rawInput);
        if (usage is not null) return CompactCommandResult.Failure(usage);

        // ② 执行。
        try
        {
            var result = await AutomaticCompaction.CompactNowAsync(
                host, maxTokens, sourceCommandId: null, cancellation).ConfigureAwait(false);

            // 没有可压区间 ⇒ "没有可压缩的历史"（**成功**）。
            if (result is null)
            {
                return CompactCommandOutcome.Classify(new CompactOutcome { NothingToCompact = true });
            }

            return CompactCommandOutcome.Classify(new CompactOutcome
            {
                Result = new CompactAttemptResult(result.ShadowedCount, result.ShadowedTokenCount),
            });
        }
        catch (OperationCanceledException)
        {
            // ③ 取消优先于一切分类。
            return CompactCommandOutcome.Classify(new CompactOutcome { Cancelled = true });
        }
        catch (CompactionTransactionException error)
        {
            // ④ 把事务失败翻译成用户能读懂的那一类。
            return CompactCommandOutcome.Classify(new CompactOutcome
            {
                Failure = new CompactionFailure(KindOf(error)),
            });
        }
        // ⚠️ **没有 `catch (Exception)` 是刻意的，不是漏了。**
        //
        //    上游最后一句是 `throw error`——"未识别的异常继续抛"。而在本仓这条路上，
        //    `CompactSurfaceRegion` 已经把**任何**异常包成
        //    `CompactionTransactionException`（`stage` 分别是 validate／summary／commit），
        //    所以真正能到这里的意外异常几乎不存在。
        //
        //    我最初写了一个 `catch (Exception)` 去折成 `CompactCommandException`——
        //    那**反而违背**了上游：它把未知异常变成了一句包装过的提示。
        //    而且那个分支**不可达**（事务层已经包过一遍），写出来只是为了"看起来完整"。
        //
        //    **让意外异常原样冒出去**：宿主会把它当故障处理（日志、上报），
        //    而不是当成一条"压缩失败了"的用户消息。
    }

    /// <summary>
    /// 把 <c>/compact</c> 注册进一个注册表。
    /// </summary>
    /// <param name="registry">命令注册表。</param>
    /// <param name="context">注册上下文（决定作用域与清理归属）。</param>
    /// <param name="host">宿主能力。</param>
    /// <param name="maxTokens">摘要的 token 上限。</param>
    /// <returns>撤销这次注册的句柄。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这是压缩链最后一段线。</b> 本片之前 <see cref="ExecuteAsync"/> 写好了、有判据、能跑，
    /// 但**没有任何地方调用它**——因为没有人负责"根据一行文本找到它"。
    /// </para>
    /// <para>
    /// <b>⚠️ <c>RecordInput: false</c> 是刻意的。</b> <c>/compact</c> 的参数只有"有没有"这一件事，
    /// 而结论已经写进 <c>compaction/start</c> 流了。再在 <c>command/run</c> 里记一遍是重复的——
    /// 上游注释：*"A command whose domain event owns the payload sets this false to avoid
    /// duplicating that payload in the session log."*
    /// </para>
    /// </remarks>
    public static IEffectHandle Register(
        Dsh.Commands.CommandRegistry registry,
        Dsh.Cordis.Context context,
        CompactionHost host,
        int maxTokens)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(host);

        return registry.Register(context, new Dsh.Commands.CommandDefinition(
            Name,
            Description,
            async invocation =>
            {
                // ⚠️ 两个结果类型形状相同但不通用（一个在命令域、一个在压缩域）。
                //    这里显式映射而不是让它们互相引用——**压缩认识命令，命令不认识压缩**。
                var outcome = await ExecuteAsync(
                    invocation.RawInput, host, maxTokens, invocation.Cancellation)
                    .ConfigureAwait(false);
                return new Dsh.Commands.CommandResult(outcome.IsSuccess, outcome.Text);
            },
            RecordInput: false));
    }

    /// <summary>
    /// 把一次事务失败映射成六种预期失败之一。
    /// </summary>
    /// <param name="error">事务失败。</param>
    /// <returns>失败类别。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 映射靠 <see cref="CompactionTransactionException.Stage"/>，不靠消息文本。</b>
    /// 按文本匹配（"含有 summary 字样"）会在措辞改动时静默失效，而且**它会匹配到用户的
    /// 内容**（比如摘要正文里恰好有那个词）。
    /// </para>
    /// <list type="bullet">
    /// <item><c>validate</c> ⇒ <see cref="CompactionFailureKind.Changed"/>——
    /// 区间在替换前变得不合法了（表面被改过）；</item>
    /// <item><c>summary</c> ⇒ <see cref="CompactionFailureKind.Summary"/>——摘要没产出来；</item>
    /// <item><c>commit</c> ⇒ <see cref="CompactionFailureKind.Commit"/>——
    /// **这一条最要紧**：历史可能已被部分改写；</item>
    /// </list>
    /// </remarks>
    private static CompactionFailureKind KindOf(CompactionTransactionException error) =>
        error.Stage switch
        {
            "validate" => CompactionFailureKind.Changed,
            "summary" => CompactionFailureKind.Summary,
            "commit" => CompactionFailureKind.Commit,
            // ⚠️ 不认识的阶段按"提交没干净"处理——那是**最保守**的一档
            //    （它要求用户"先检查会话状态再重试"），而不是最轻的一档。
            _ => CompactionFailureKind.Commit,
        };
}
