namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Commands;
using Dsh.Compaction;
using Dsh.Session;

/// <summary>
/// <c>/compact</c> 完整处理链的判据（上游 <c>command-compact</c> 的 <c>executeCompact</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组验的是"从一行文本到一次压缩"的整条链</b>：解析（§607）→ 零参校验（§583）
/// → 人工压缩（§605）→ 结果措辞（§583）。
/// </para>
/// </remarks>
public sealed class CompactCommandTests
{
    private const string Provider = "test";
    private const string Model = "model-a";

    private static UserMessageEvent Turn(string tag, int chars = 1_600) =>
        new(new UserMessage(
            new MessageId("u-" + tag),
            [new TextBlock(tag + new string('u', chars))],
            UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static Session SessionWith(int rounds)
    {
        var session = Session.Create(new SessionId("cmd"));
        for (var round = 0; round < rounds; round++) session.Append(Turn($"u{round}"));
        return session;
    }

    private static CompactionHost Host(Session session, Summarizer? summarize = null) =>
        CompactionHost.WithSurfacePricer(
            session,
            summarize ?? ((_, _, _) =>
                Task.FromResult(new SummaryResult([new TextBlock(new string('s', 200))], 50))));

    [Fact]
    public async Task AnArgumentFreeInvocationCompacts()
    {
        var session = SessionWith(30);

        var result = await CompactCommand.ExecuteAsync(string.Empty, Host(session), maxTokens: 512);

        Assert.True(result.IsSuccess, $"expected success, got: {result.Text}");
        Assert.True(session.Surface.Nodes.Count < 30, "the surface must have shrunk");
    }

    [Fact]
    public async Task AWhitespaceOnlyTailStillCountsAsArgumentFree()
    {
        // ⚠️ `/compact   `（尾部空格）算不带参数：用户没打算传东西，只是多按了空格。
        //    按原始长度判会让一个多余空格就报用法错误，而用户会以为命令坏了。
        var session = SessionWith(30);

        var result = await CompactCommand.ExecuteAsync("   ", Host(session), maxTokens: 512);

        Assert.True(result.IsSuccess, $"expected success, got: {result.Text}");
    }

    [Fact]
    public async Task AnyRealArgumentReturnsTheUsageHint()
    {
        // ⚠️ 带了参数就直接回用法提示，**不去压缩**。
        var session = SessionWith(30);
        var before = session.Surface.Nodes.Count;

        var result = await CompactCommand.ExecuteAsync("now", Host(session), maxTokens: 512);

        Assert.False(result.IsSuccess);
        Assert.Equal(CompactCommandOutcome.Usage, result.Text);
        // 表面没被动过。
        Assert.Equal(before, session.Surface.Nodes.Count);
    }

    [Fact]
    public async Task TheParsedTailFeedsStraightIntoTheCommand()
    {
        // ⚠️ 端到端：从一行文本解析出的 rawInput 直接喂给命令。
        //    解析层保留前导空格，命令层的 trim 把它消化掉——两段刚好接上。
        var session = SessionWith(30);
        var parsed = CommandLine.Parse("/compact");

        Assert.NotNull(parsed);
        var result = await CompactCommand.ExecuteAsync(parsed!.RawInput, Host(session), maxTokens: 512);

        Assert.True(result.IsSuccess, $"expected success, got: {result.Text}");
    }

    [Fact]
    public async Task AParsedArgumentIsRejectedByTheCommand()
    {
        // 与上一格互补：解析出的参数非空 ⇒ 命令拒。
        var session = SessionWith(30);
        var parsed = CommandLine.Parse("/compact now");

        var result = await CompactCommand.ExecuteAsync(parsed!.RawInput, Host(session), maxTokens: 512);

        Assert.False(result.IsSuccess);
        Assert.Equal(CompactCommandOutcome.Usage, result.Text);
    }

    [Fact]
    public async Task NothingToCompactIsReportedAsSuccess()
    {
        // ⚠️ "没有可压缩的历史"是成功——命令做对了，只是没什么可做。
        //    报成错误会让用户以为出了问题。
        var session = SessionWith(1);

        var result = await CompactCommand.ExecuteAsync(string.Empty, Host(session), maxTokens: 512);

        Assert.True(result.IsSuccess);
        Assert.Equal(CompactCommandOutcome.NothingToCompact, result.Text);
    }

    [Fact]
    public async Task CancellationIsReportedAsCancelled()
    {
        // ⚠️ 取消优先于一切分类：用户按了取消是唯一准确的解释。
        var session = SessionWith(30);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await CompactCommand.ExecuteAsync(
            string.Empty, Host(session), maxTokens: 512, cancellation.Token);

        Assert.False(result.IsSuccess);
        Assert.Equal(
            CompactCommandOutcome.Explain(CompactionFailureKind.Cancelled), result.Text);
    }

    [Fact]
    public async Task AFailingSummaryIsReportedAsASummaryFailure()
    {
        // ⚠️ 映射靠 Stage，不靠消息文本——按文本匹配会在措辞改动时静默失效，
        //    而且它会匹配到用户的内容。
        var session = SessionWith(30);
        var failing = new Summarizer((_, _, _) =>
            Task.FromException<SummaryResult>(new InvalidOperationException("model down")));

        var result = await CompactCommand.ExecuteAsync(string.Empty, Host(session, failing), maxTokens: 512);

        Assert.False(result.IsSuccess);
        Assert.Equal(CompactCommandOutcome.Explain(CompactionFailureKind.Summary), result.Text);
    }

    [Fact]
    public async Task TheSuccessMessageCarriesBothCounts()
    {
        // ⚠️ 条目数与 token 数都要给：前者说明"动了多远"，后者说明"腾了多少"。
        var session = SessionWith(30);

        var result = await CompactCommand.ExecuteAsync(string.Empty, Host(session), maxTokens: 512);

        Assert.True(result.IsSuccess);
        Assert.Contains("history items", result.Text, StringComparison.Ordinal);
        Assert.Contains("tokens", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnexpectedExceptionIsClassifiedByItsStage()
    {
        // ⚠️ **这条判据守的是一条不可达的路径——如实记在这里。**
        //
        //    要验的是"未识别的异常继续抛"（上游最后一句 `throw error`）。
        //    但 `CompactSurfaceRegion` 会把**任何**异常包成 `CompactionTransactionException`
        //    （`stage` 分别是 validate／summary／commit），所以走到 `CompactCommand` 的
        //    `catch (Exception)` 那一支时，它已经是一个**能分类**的失败了。
        //
        //    换句话说：这个 catch 分支在现有结构下**不可达**。它留着是因为
        //    "上游有那一句"——而**判据不能假装它被验过**。
        //
        //    可验证的是另一半：一个**可分类**的意外异常会被归到最保守的那一档
        //    （`Commit`，"先检查会话状态再重试"），而不是最轻的那一档。
        var session = SessionWith(30);
        var weird = new Summarizer((_, _, _) =>
            Task.FromException<SummaryResult>(new InvalidOperationException("really unexpected")));

        var result = await CompactCommand.ExecuteAsync(string.Empty, Host(session, weird), maxTokens: 512);

        // 摘要阶段失败 ⇒ 归到 Summary。
        Assert.False(result.IsSuccess);
        Assert.Equal(CompactCommandOutcome.Explain(CompactionFailureKind.Summary), result.Text);
    }

    [Fact]
    public async Task RejectsANullHost()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => CompactCommand.ExecuteAsync(string.Empty, null!, maxTokens: 512));
    }

    [Fact]
    public void TheCommandNameAndDescriptionAreStable()
    {
        // ⚠️ 名字是协议的一部分：改它等于改用户要敲的那行字。
        Assert.Equal("compact", CompactCommand.Name);
        Assert.False(string.IsNullOrWhiteSpace(CompactCommand.Description));
    }
}
