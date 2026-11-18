namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Tools;
using Xunit;

/// <summary>
/// <c>packages/sandbox/sandbox/tests/vocabulary.spec.ts</c> 的 <c>SandboxUnavailableError</c>（3 条）。
/// </summary>
/// <remarks>
/// 这条错误的**结构化身份**是工具结果与消费者 key 的东西：<c>code</c> 改一个字符，
/// 「缺约束」与「命令失败」的分派就静默变了。
/// </remarks>
public sealed class SandboxVocabularyTests
{
    /// <summary>一比一 <c>:13</c>：带消费者 key 的 <c>{ name, code }</c> 结构化身份。</summary>
    [Fact]
    public void CarriesTheStructuredNameAndCodeIdentity()
    {
        var error = new SandboxUnavailableError(SandboxMode.ReadOnly);

        Assert.Equal("SandboxUnavailableError", error.Name);
        Assert.Equal(SandboxVocabulary.Unavailable, error.Code);
        Assert.Equal("SANDBOX_UNAVAILABLE", error.Code);
        Assert.IsAssignableFrom<Exception>(error);
        Assert.IsAssignableFrom<HarnessError>(error);
    }

    /// <summary>一比一 <c>:20</c>：消息点名被拒的模式与操作者的逃生口。</summary>
    [Fact]
    public void NamesTheRefusedModeAndTheOperatorEscapeHatches()
    {
        var error = new SandboxUnavailableError(SandboxMode.WorkspaceWrite);

        Assert.Contains("\"workspace-write\"", error.Message, StringComparison.Ordinal);
        Assert.Contains("danger-full-access", error.Message, StringComparison.Ordinal);
        // 没有细节时**不能**出现细节段——否则「晚发现」与「早发现」看起来一样。
        Assert.DoesNotContain("Runner failure", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 一比一 <c>:27</c>：执行期才发现失败时带上 runner 细节，码不变。
    /// </summary>
    [Fact]
    public void CarriesTheRunnerDetailWhenTheFailureIsDiscoveredAtExecutionTime()
    {
        // 包装期抛出的那个的「晚发现的孪生体」：一个没探测过的候选在执行时 fail closed，
        // 抛出**同一个**错误，把 runner 自己的首行 stderr 作为细节。
        var error = new SandboxUnavailableError(
            SandboxMode.ReadOnly,
            "landlock-run: landlock is not enforced by this kernel");

        Assert.Equal("SANDBOX_UNAVAILABLE", error.Code);
        Assert.Contains(
            "Runner failure: landlock-run: landlock is not enforced by this kernel",
            error.Message,
            StringComparison.Ordinal);
        // 模式名照样在。
        Assert.Contains("\"read-only\"", error.Message, StringComparison.Ordinal);
    }
}
