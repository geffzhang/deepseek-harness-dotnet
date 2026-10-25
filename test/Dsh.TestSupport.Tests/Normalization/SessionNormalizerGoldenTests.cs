namespace Dsh.TestSupport.Tests.Normalization;

using Dsh.TestSupport.Normalization;

/// <summary>
/// 「归一化幂等」：对已是归一化产物的上游 golden 再归一化一次，必须原样返回。
/// </summary>
/// <remarks>
/// <para>
/// 这条性质不是我们自己发明的：上游在 <c>scrubSystemPrompts</c> / <c>scrubToolSchemas</c> /
/// <c>scrubModelRequestBulk</c> 的注释里都写了 "the transform is idempotent"。
/// 其余步骤（cwd 记号化、时钟归零、区间展开）同理——**记号必须不能被再吃一次**。
/// </para>
/// <para>
/// 它之所以有用：最容易写错的正是"第二次匹配"。例如把已替换出的 <c>{{cwd}}</c> 又当成真 cwd
/// 去切一遍、把已经是字符串的 <c>{{usedTokens}}</c> 又当数字换成 token、
/// 或者把已展开的 <c>sourceEventSeqs</c> 再当区间解码一次。单跑一次看不出来，跑两次立刻现形。
/// </para>
/// <para>
/// <b>局限必须说清楚</b>：幂等 **不等于** 与上游等价。上游仓里只存归一化后的期望输出，
/// 不存原始 stdout / 原始会话日志，所以"原始输入 → 期望输出"这一步在这里无法断言。
/// 这条测试证明的是"我们的归一化器在不动点上是稳定的"，而不是"我们和上游逐分支一致"。
/// </para>
/// </remarks>
public sealed class SessionNormalizerGoldenTests
{
    private static NormalizeContext CwdTokenContext => NormalizeContext.ForCwd(NormalizationTokens.Cwd);

    [Theory]
    [InlineData("acp/goal-round-driver/session.expected.jsonl")]
    [InlineData("acp/goal-wrapup/session.expected.jsonl")]
    [InlineData("headless/headless-profile/session.expected.jsonl")]
    [InlineData("headless/semantic-checkpoint/session.expected.jsonl")]
    [InlineData("headless/subagent-diagnostic/parent.expected.jsonl")]
    [InlineData("headless/subagent-inheritance/child.expected.jsonl")]
    [InlineData("headless/subagent-inheritance/parent.expected.jsonl")]
    [InlineData("headless/subagent-settlement/child.expected.jsonl")]
    [InlineData("headless/workspace-context-resume/offline-edit/session.expected.jsonl")]
    [InlineData("headless/workspace-context-resume/precedence-change/session.expected.jsonl")]
    public void NormalizeSessionSnapshot_WhenFedNormalizedGolden_ShouldReturnItUnchanged(string relativePath)
    {
        var expected = GoldenFixtures.Read(relativePath);

        var actual = SessionNormalizer.NormalizeSessionSnapshot(expected, CwdTokenContext);

        TextAssert.EqualByLines(expected, actual, relativePath);
    }

    [Theory]
    [InlineData("acp/goal-round-driver/stdout.expected.jsonl")]
    [InlineData("acp/goal-wrapup/stdout.expected.jsonl")]
    [InlineData("headless/goal-tools/stream-json.expected.jsonl")]
    [InlineData("headless/invalid-credential/stream-json.expected.jsonl")]
    [InlineData("headless/missing-credential/stream-json.expected.jsonl")]
    [InlineData("headless/provider-retry/stream-json.expected.jsonl")]
    [InlineData("headless/subagent-settlement/stream-json.expected.jsonl")]
    public void NormalizeStdout_WhenFedNormalizedGolden_ShouldReturnItUnchanged(string relativePath)
    {
        var expected = GoldenFixtures.Read(relativePath);

        var actual = SessionNormalizer.NormalizeStdout(expected, CwdTokenContext);

        TextAssert.EqualByLines(expected, actual, relativePath);
    }

    [Theory]
    [InlineData("headless/headless-profile/session.expected.jsonl")]
    [InlineData("headless/subagent-inheritance/parent.expected.jsonl")]
    public void ScrubSessionSnapshot_WhenFedNormalizedGolden_ShouldReturnItUnchanged(string relativePath)
    {
        var expected = GoldenFixtures.Read(relativePath);

        var actual = SessionNormalizer.ScrubSessionSnapshot(expected);

        TextAssert.EqualByLines(expected, actual, relativePath);
    }

    [Theory]
    [InlineData("headless/headless-profile/session.expected.jsonl")]
    [InlineData("headless/subagent-inheritance/parent.expected.jsonl")]
    public void NormalizeSessionLog_WhenFedNormalizedGolden_ShouldReturnItUnchanged(string relativePath)
    {
        var expected = GoldenFixtures.Read(relativePath);

        var actual = SessionNormalizer.NormalizeSessionLog(expected, CwdTokenContext);

        TextAssert.EqualByLines(expected, actual, relativePath);
    }
}
