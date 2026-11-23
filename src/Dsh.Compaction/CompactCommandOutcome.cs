namespace Dsh.Compaction;

/// <summary>
/// <c>/compact</c> 命令的结果判定与措辞（上游 <c>command-compact/src/index.ts</c> 的
/// <c>expectedFailure</c> 与 <c>executeCompact</c> 的判定部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个包 108 行里绝大部分是装配</b>（注册命令、跟踪活跃 promise、生命周期排空）。
/// 真正可判的只有两处：**命令的零参校验**与**失败分类的措辞**。
/// 本片只落这两处。
/// </para>
/// <para>
/// <b>⚠️ 措辞本身是有内容的，不是样板。</b> 六种失败对用户的要求完全不同：
/// 一种要他等一下、一种要他换模型、一种要他**先检查会话状态再重试**。
/// 把这些话写错（例如把 <c>commit</c> 失败说成"重试即可"）会让人在历史已经部分改过的情况下重试。
/// </para>
/// </remarks>
public static class CompactCommandOutcome
{
    /// <summary>带参数时给出的用法提示（上游 <c>USAGE</c>）。</summary>
    public const string Usage = "Usage: /compact (no arguments)";

    /// <summary>命令执行成功、但没有可压缩历史时的措辞。</summary>
    public const string NothingToCompact = "No compactable history yet.";

    /// <summary>命令执行成功时的措辞。</summary>
    /// <param name="items">被替换掉的历史条目数。</param>
    /// <param name="tokens">被替换掉的 token 数（估算）。</param>
    /// <returns>给人看的成功消息。</returns>
    /// <remarks>
    /// <b>⚠️ 两个数都要给。</b> 条目数说明"动了多远"，token 数说明"腾了多少"——
    /// 只给其中一个，用户无法判断这次压缩是否值得。
    /// </remarks>
    public static string Compacted(int items, long tokens) =>
        $"Compacted {items} history items (~{tokens} tokens).";

    /// <summary>
    /// 校验这次调用是不是**不带参数**的。
    /// </summary>
    /// <param name="rawInput">用户输入的原始参数部分。</param>
    /// <returns>为 <see langword="null"/> 表示通过；否则返回该回给用户的用法提示。</returns>
    /// <remarks>
    /// <b>⚠️ 判定用的是 <c>trim()</c> 之后的长度，不是原始长度。</b> 所以 <c>/compact   </c>
    /// （尾部空格）算不带参数——那是正确的：用户没打算传东西，只是多按了空格。
    /// 反过来若按原始长度判，一个多余的空格就会让命令报用法错误，而用户会以为命令坏了。
    /// </remarks>
    public static string? RejectArguments(string? rawInput)
    {
        var trimmed = rawInput?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : Usage;
    }

    /// <summary>
    /// 把一次压缩尝试的结局映射成命令结果。
    /// </summary>
    /// <param name="outcome">尝试的结局。</param>
    /// <returns>命令结果。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 取消优先于一切分类。</b> 上游在 catch 里的第一句就是
    /// <c>if (invocation.signal.aborted) return { kind: 'error', text: 'Compaction cancelled.' }</c>——
    /// **在判断异常类型之前**。理由：取消时底层可能抛任意异常（包括被包装过的
    /// <see cref="CompactionFailureException"/>），而"用户按了取消"是唯一准确的解释。
    /// 若先按类型分类，一次取消会被报成"摘要不有用"或"提交没干净"——**那会让用户以为出了故障**。
    /// </para>
    /// <para>
    /// <b>⚠️ 未被识别的异常必须继续抛。</b> 上游的最后一句是 <c>throw error</c>。
    /// 把未知异常折成一条"压缩失败"，会让真正的 bug 变成一句礼貌的提示。
    /// </para>
    /// </remarks>
    public static CompactCommandResult Classify(CompactOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        // ⚠️ 取消优先——在一切类型判断之前。
        if (outcome.Cancelled) return CompactCommandResult.Cancelled();

        return outcome switch
        {
            { NothingToCompact: true } => CompactCommandResult.Success(NothingToCompact),
            { Result: { } result } => CompactCommandResult.Success(
                Compacted(result.ShadowedCount, result.ShadowedTokenCount)),
            { Failure: { } failure } => CompactCommandResult.Failure(Explain(failure.Kind)),
            _ => throw new InvalidOperationException(
                "a compaction attempt must report a result, a recognised failure, or cancellation"),
        };
    }

    /// <summary>
    /// 六种预期失败各自该对用户说什么。
    /// </summary>
    /// <param name="kind">失败类别。</param>
    /// <returns>给人看的措辞。</returns>
    /// <remarks>
    /// <b>⚠️ 每一条的措辞都在回答"用户下一步该做什么"，而不只是"出了什么问题"：</b>
    /// <list type="bullet">
    /// <item><c>busy</c>：告诉他是"忙"而不是"坏了"，并且说清是哪两种忙（进程里有压缩、或 agent 不空闲）；</item>
    /// <item><c>cancelled</c>：最短的一句——用户自己按的，不需要解释；</item>
    /// <item><c>changed</c>：说明"选中的历史在替换前变了"，并指出尝试已记进日志（可查）；</item>
    /// <item><c>summary</c>：说明"没能产出有用的摘要"，同样指出已记日志——**这是模型能力问题，不是数据问题**；</item>
    /// <item><c>commit</c>：**最要紧的一条**——"有部分历史可能已经变了，重试前先检查当前会话状态"。
    /// 这条若写成"重试即可"，用户会在历史已被部分改写的情况下重试；</item>
    /// <item><c>persistence</c>：说明压缩**成功了**、只是存不下来——**别让他以为白做了**。</item>
    /// </list>
    /// </remarks>
    public static string Explain(CompactionFailureKind kind) => kind switch
    {
        CompactionFailureKind.Busy =>
            "Compaction is unavailable because this process has an active compaction, or the agent is not idle.",
        CompactionFailureKind.Cancelled => "Compaction cancelled.",
        CompactionFailureKind.Changed =>
            "The history selected for compaction changed before it could be replaced. "
            + "The attempt is recorded in the session log.",
        CompactionFailureKind.Summary =>
            "Compaction could not produce a useful summary. The attempt is recorded in the session log.",
        CompactionFailureKind.Commit =>
            "Compaction did not finish cleanly; some session history may have changed. "
            + "Inspect the current session state before retrying.",
        CompactionFailureKind.Persistence =>
            "Compaction finished, but the session could not be saved.",
        _ => throw new InvalidOperationException($"unreachable compaction failure {kind}"),
    };
}

/// <summary>一次手动压缩尝试的结局（上游 <c>executeCompact</c> 的三种出口）。</summary>
/// <remarks>
/// <b>⚠️ 它是一个"恰好填一项"的记录，而不是三个可空字段的随意组合。</b>
/// 上游用 try/catch 的控制流表达这三条路；本仓把控制流收成数据，
/// 于是 <see cref="CompactCommandOutcome.Classify"/> 只需判一次，不必重复 try/catch 的形状。
/// </remarks>
public sealed record CompactOutcome
{
    /// <summary>被取消（优先级最高的出口）。</summary>
    public bool Cancelled { get; init; }

    /// <summary>没有可压缩的历史。</summary>
    public bool NothingToCompact { get; init; }

    /// <summary>成功压缩的结果。</summary>
    public CompactAttemptResult? Result { get; init; }

    /// <summary>预期失败。</summary>
    public CompactionFailure? Failure { get; init; }
}

/// <summary>一次成功压缩的统计（上游 <c>CompactionResult</c> 的两个计数）。</summary>
/// <param name="ShadowedCount">被替换掉的历史条目数。</param>
/// <param name="ShadowedTokenCount">被替换掉的 token 数。</param>
public readonly record struct CompactAttemptResult(int ShadowedCount, long ShadowedTokenCount);

/// <summary>一次预期失败（上游 <c>ManualCompactionError</c>）。</summary>
/// <param name="Kind">失败类别。</param>
public readonly record struct CompactionFailure(CompactionFailureKind Kind);

/// <summary>手动压缩的六种预期失败（上游 <c>ManualCompactionErrorCode</c>）。</summary>
public enum CompactionFailureKind
{
    /// <summary>进程里有压缩在进行，或 agent 不空闲。</summary>
    Busy,

    /// <summary>被取消。</summary>
    Cancelled,

    /// <summary>选中的历史在替换前变了。</summary>
    Changed,

    /// <summary>没能产出有用的摘要。</summary>
    Summary,

    /// <summary>提交没有干净收尾。</summary>
    Commit,

    /// <summary>压缩成功但会话存不下来。</summary>
    Persistence,
}

/// <summary>一条命令的结果（上游 <c>CommandResult</c> 的本仓投影）。</summary>
/// <param name="IsSuccess">是成功还是错误。</param>
/// <param name="Text">给人看的文本。</param>
public readonly record struct CompactCommandResult(bool IsSuccess, string Text)
{
    /// <summary>成功。</summary>
    /// <param name="text">文本。</param>
    /// <returns>结果。</returns>
    public static CompactCommandResult Success(string text) => new(true, text);

    /// <summary>失败。</summary>
    /// <param name="text">文本。</param>
    /// <returns>结果。</returns>
    public static CompactCommandResult Failure(string text) => new(false, text);

    /// <summary>被取消（一种失败，但措辞固定）。</summary>
    /// <returns>结果。</returns>
    public static CompactCommandResult Cancelled() => new(false, CompactCommandOutcome.Explain(CompactionFailureKind.Cancelled));
}
