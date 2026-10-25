namespace Dsh.Session.Tests;

/// <summary>事件词表：61 个类型名、14 个核心事件全在里面、以及"哪些需要纯解释器"。</summary>
/// <remarks>
/// <para>
/// 上游 <c>known-event-types.ts</c> 是**生成**的（<c>gen-persistence-catalog.ts</c>），
/// 并有 <c>gen-persistence-catalog.spec.ts</c>（306 行）校验它与源码一致。本仓没有生成器，
/// 手写这份集合，所以只能用测试钉住"能钉住的那部分"：数量、核心 14 个、以及几个
/// **载重成员**（删掉任何一个都会让某条已有路径失效）。
/// </para>
/// <para>
/// 钉不住的那部分是"上游新增了一个插件事件"。那种漂移不是测试问题，是同步任务
/// （与 `N009` 的 MAF 基线同性质）。这里用数量断言让它至少在**变少**时立刻红。
/// </para>
/// </remarks>
public sealed class KnownSessionEventTypesTests
{
    /// <summary>14 个核心事件一个都不能漏：漏了本仓就拒绝读自己刚写的日志。</summary>
    [Fact]
    public void ContainsEveryCoreEventType()
    {
        string[] core =
        [
            SessionEventTypes.TurnStart,
            SessionEventTypes.TurnEnd,
            SessionEventTypes.StepStart,
            SessionEventTypes.StepEnd,
            SessionEventTypes.UserMessage,
            SessionEventTypes.DeveloperMessage,
            SessionEventTypes.SystemMessage,
            SessionEventTypes.AssistantMessage,
            SessionEventTypes.AssistantAttempt,
            SessionEventTypes.ToolCall,
            SessionEventTypes.ToolResult,
            SessionEventTypes.RequestHeader,
            SessionEventTypes.RequestContext,
            SessionEventTypes.SessionEndSeed,
        ];

        Assert.Equal(14, core.Length);
        Assert.All(core, type => Assert.Contains(type, KnownSessionEventTypes.All));
    }

    /// <summary>
    /// 数量与上游一致（62）。少于 62 说明漏抄；多于 62 说明本仓自己造了上游没有的类型名。
    /// </summary>
    /// <remarks>
    /// 这个数字是用脚本数上游 <c>new Set([...])</c> 的字面量得到的，不是估的——
    /// 第一版我凭印象写 61，跑出来 62 才发现连"上游有多少个"都得去数。
    /// </remarks>
    [Fact]
    public void MatchesTheUpstreamCatalogSize()
    {
        Assert.Equal(62, KnownSessionEventTypes.All.Count);
    }

    /// <summary>
    /// 几个"载重成员"：它们各自代表一类别的包往 <c>SessionEventMap</c> 里合并进来的事件。
    /// 删掉任何一个，对应的持久化读路径就会开始拒绝合法日志。
    /// </summary>
    /// <remarks>
    /// <c>llm/retry</c> / <c>llm/retry-started</c> 来自 B1.4 的投影（那条投影的状态会随快照落盘）；
    /// <c>compaction/*</c> 是有开闭括号的那一组（种子历史判定要读它）；
    /// <c>image/offload</c> 是唯一需要纯解释器的那个。
    /// </remarks>
    [Theory]
    [InlineData("llm/retry")]
    [InlineData("llm/retry-started")]
    [InlineData("compaction/start")]
    [InlineData("compaction/end")]
    [InlineData("compaction/summary")]
    [InlineData("image/offload")]
    [InlineData("session/title")]
    [InlineData("tool-workflow/run-start")]
    [InlineData("session-log-deepseek/delivery-accepted")]
    public void ContainsLoadBearingPluginTypes(string type)
    {
        Assert.Contains(type, KnownSessionEventTypes.All);
    }

    /// <summary><c>plugin:</c> 前缀的记录**不**在词表里：它们是另一套机制（见 <c>PluginRecord</c>）。</summary>
    [Fact]
    public void DoesNotContainPluginRecordTypes()
    {
        Assert.DoesNotContain("plugin:anything", KnownSessionEventTypes.All);
        Assert.All(KnownSessionEventTypes.All, type => Assert.DoesNotContain("plugin:", type, StringComparison.Ordinal));
    }

    /// <summary>集合里没有重复项（大小写与拼写都按序数比较）。</summary>
    [Fact]
    public void ContainsNoDuplicates()
    {
        Assert.Equal(KnownSessionEventTypes.All.Count, KnownSessionEventTypes.All.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>需要纯解释器的事件类型目前只有 <c>image/offload</c>，且它必须在词表里。</summary>
    [Fact]
    public void MessageProjectionIsExactlyImageOffload()
    {
        Assert.Equal(["image/offload"], KnownSessionEventTypes.MessageProjection);
        Assert.All(KnownSessionEventTypes.MessageProjection, type => Assert.Contains(type, KnownSessionEventTypes.All));
    }

    /// <summary>
    /// 词表不能被调用方改掉：它是一个全局共享的"本仓能读哪些日志"。
    /// </summary>
    /// <remarks>
    /// <b>这条测试曾经抓到过真缺陷。</b> 第一版用 <c>HashSet</c> 声明成
    /// <see cref="IReadOnlySet{T}"/>——类型上好看，但调用方一句
    /// <c>as ICollection&lt;string&gt;</c> 就能 <c>Add</c> 进去。改成
    /// <see cref="FrozenSet{T}"/> 之后写入直接抛。
    /// </remarks>
    [Fact]
    public void TheCatalogRefusesMutation()
    {
        var mutable = KnownSessionEventTypes.All as ICollection<string>;

        Assert.NotNull(mutable);
        Assert.True(mutable.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => mutable.Add("injected/event"));
        Assert.DoesNotContain("injected/event", KnownSessionEventTypes.All);
    }

    /// <summary>解释器集合同样只读。</summary>
    [Fact]
    public void TheProjectionCatalogRefusesMutation()
    {
        var mutable = KnownSessionEventTypes.MessageProjection as ICollection<string>;

        Assert.NotNull(mutable);
        Assert.True(mutable.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => mutable.Add("injected/event"));
    }
}
