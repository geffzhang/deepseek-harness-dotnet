namespace Dsh.Boot.Host.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Cordis;

/// <summary>
/// 失败怎么被包装：两个标签、最深那个 cause、聚合成员（上游 <c>describe('boot')</c> 里
/// 与 <c>Wrap</c>/<c>Deepest</c>/<c>Render</c>/<c>AggregateStack</c> 相关的那几条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组不需要真配置文件。</b> 全部由 <see cref="BootOptions.Prepare"/> 抛出来，
/// 而 <c>prepare</c> 跑在 "配置树任何条目挂载之前"——所以它们判的是**包装那一段**，
/// 不掺树的行为。
/// </para>
/// <para>
/// <b>三次执行搬不过来。</b> 上游还有三条用例专打 JS 的动态性：自指的 <c>cause</c>、
/// 非 <c>Error</c> 的 rejection、以及 <c>vi.spyOn</c> 换掉 <c>loader.create</c>。
/// C# 的 <see cref="Exception.InnerException"/> 构造时定格、<c>throw</c> 只接异常、
/// <c>CreateAsync</c> 不是 virtual——这三条在语言层面就写不出来，
/// 理由逐条写在 <c>Dsh.Boot.Host.Tests.csproj</c> 的头注里。
/// </para>
/// </remarks>
public sealed class BootErrorTests
{
    [Fact]
    public async Task FallsBackToTheDeepestCauseMessageWhenItsStackWasErased()
    {
        // 一个**从来没被 throw 过**的异常在 C# 里 StackTrace 就是 null——
        // 上游要显式 `delete error.stack` 才拿得到的状态，这里天生就有。
        var deepest = new Exception("stackless deep failure");

        var thrown = await Assert.ThrowsAsync<Exception>(() => Boot.RunAsync(
            BootFixtures.Options(prepare: _ => throw new Exception("wrapped setup failure", deepest))));

        // 字面量而不是拼出来的期望：这句话是用户唯一会读到的东西，
        // 用 `$"{...}{deepest.Message}"` 去比等于拿实现自己比自己。
        Assert.Equal(
            "dsh: host preparation failed: wrapped setup failure\nstackless deep failure",
            thrown.Message);
    }

    [Fact]
    public async Task ExpandsAStacklessAggregateAtTheDeepestCause()
    {
        var aggregate = new AggregateException(
            "aggregate activation failure",
            new Exception("first aggregate member"),
            new Exception("second aggregate member"));

        // ⚠️ `AggregateException.Message` 会把每个成员消息**括号追加**进来
        //（BCL 行为，`C202` 为此专门写过 `ActivationAggregateException`）。
        // 所以这里不判"成员只出现一次"——那在本仓对**用户自己抛的**聚合异常不成立。
        // 判的是"每个成员都被展开、一个没漏"，这正是上游那条用例的意思。
        var thrown = await Assert.ThrowsAsync<Exception>(() => Boot.RunAsync(
            BootFixtures.Options(prepare: _ => throw new Exception("wrapped aggregate failure", aggregate))));

        Assert.StartsWith(
            "dsh: host preparation failed: wrapped aggregate failure\n",
            thrown.Message,
            StringComparison.Ordinal);
        Assert.Contains("aggregate activation failure", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("first aggregate member", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("second aggregate member", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpandsEveryAggregateMemberEvenWhenANestedAggregateHidesOne()
    {
        // 嵌套聚合：外层只列了两个成员，其中一个自己又是聚合。
        // 少展开一层的话，用户看到的会是一句"inner boom"，而不知道最里面那个。
        var nested = new AggregateException(new Exception("innermost boom"));
        var outer = new AggregateException(nested, new Exception("second sibling"));

        var thrown = await Assert.ThrowsAsync<Exception>(() => Boot.RunAsync(
            BootFixtures.Options(prepare: _ => throw outer)));

        Assert.Contains("innermost boom", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("second sibling", thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "config file not found")]
    [InlineData("invalid: [unclosed\n", "did not find expected ',' or ']'")]
    [InlineData("entries: []\n", "config file must be a top-level array of entries")]
    public async Task RejectsARootConfigurationThatCannotBeRead(string? content, string fragment)
    {
        // 上游这三条的数据源是 missing / malformed / non-array，期望片段来自 js-yaml
        //（`unexpected end`）。本仓的 YAML 解析器是另一份实现，第二条的真实消息是
        // `did not find expected ',' or ']'`——**读出来的，不是照抄上游的**。
        var files = content is null
            ? new Dsh.Infra.Fakes.InMemoryFileSystem()
            : await BootFixtures.FilesWith(content);

        var thrown = await Assert.ThrowsAsync<StartupError>(() => Boot.RunAsync(
            BootFixtures.Options(files: files)));

        Assert.Contains(fragment, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LabelsAHostPreparationFailureInsteadOfReportingItAsAStartupAudit()
    {
        // `prepare` 抛在配置树任何条目挂载之前 ⇒ 标签是"宿主准备"，**不是** `StartupError`。
        // 反过来若把它算成审计失败，用户会以为自己的配置写错了。
        var thrown = await Assert.ThrowsAsync<Exception>(() => Boot.RunAsync(
            BootFixtures.Options(prepare: _ => throw new InvalidOperationException("host refused"))));

        Assert.IsNotAssignableFrom<StartupError>(thrown);
        Assert.Equal("dsh: host preparation failed: host refused", thrown.Message);
    }

    [Fact]
    public async Task KeepsTheDeepestCauseStackWhenItStillHasOne()
    {
        // 上一条判"栈没了退回消息"，这一条判"栈在的时候真的带上了"。
        // 两条缺一条，`Render` 都可以退化成恒返回 Message 而没人发现。
        Exception deepest;
        try
        {
            throw new InvalidOperationException("deep with stack");
        }
        catch (Exception caught)
        {
            deepest = caught;
        }

        var thrown = await Assert.ThrowsAsync<Exception>(() => Boot.RunAsync(
            BootFixtures.Options(prepare: _ => throw new Exception("wrapped setup failure", deepest))));

        // 栈帧的前导是 `\n` ＋ 三个空格：只有 `Render` 真把 StackTrace 拼上去才会有。
        Assert.Contains("\n   at ", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("deep with stack", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsTheOriginalCauseOnTheWrapper()
    {
        // 包装层把原异常放在 cause 上，调用方才能继续往下判（否则只剩一句话）。
        var original = new InvalidOperationException("host refused");

        var thrown = await Assert.ThrowsAsync<Exception>(() => Boot.RunAsync(
            BootFixtures.Options(prepare: _ => throw original)));

        Assert.Same(original, thrown.InnerException);
    }
}
