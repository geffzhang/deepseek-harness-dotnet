namespace Dsh.SystemPrompt.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>刷新已接受装配：只重新求值运行时上下文，其余三条通道原样沿用。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>tests/system-prompt.spec.ts</c> 里用到 <c>refreshContext</c> 的 3 个 `it`
/// （其中一个是两行的 `it.each`，共 **4 次执行**）。B3.4b 已经吃掉同一个文件里
/// "装配时按抑制过滤"的那条（`RetainsRequiredUserContextWhenOptionalContextIsSuppressed`），
/// 这里收的是**刷新**这一侧。
/// </para>
/// <para>
/// <b>这一组判据的难点全在"没变"上。</b> 刷新要保证分区、工具、变量与瀑布追加的东西
/// 都不动，而"没变"最容易写成一条永远成立的断言——于是这里每一条否定断言都配了一个
/// **能变化的对照**：入参被改过（`before`）、提供者被调用次数（`1`）、列表实例是不是同一个。
/// </para>
/// </remarks>
public sealed class SystemPromptRefreshTests
{
    /// <summary>刷新只重算上下文：分区、工具声明、变量与瀑布追加的条目都保持已接受的样子。</summary>
    /// <remarks>
    /// <para>
    /// 这条一口气判六件事，四个计数器（<c>assemblies</c> / <c>tools</c> / <c>variables</c> 各 1 次）
    /// 是它的牙齿：把刷新写成"再装配一次再覆盖上下文"的实现，文本能对、实例同一性对不上、
    /// 计数器会变成 2。
    /// </para>
    /// <para>
    /// <b>工具描述停在 <c>before</c> 是关键一格。</b> 刷新重新求值了上下文（<c>after</c>），
    /// 但工具声明还是装配那一刻的正文——只判"工具还在"看不出来，得判它的**内容**。
    /// </para>
    /// </remarks>
    [Fact]
    public void RefreshesContextWithoutReassemblingSectionsToolsVariablesOrWaterfallAdditions()
    {
        var (ctx, service) = Mount();
        var current = "before";
        var assemblies = 0;
        var tools = 0;
        var variables = 0;

        service.Context(new PromptContext
        {
            Name = "live",
            Order = 0,
            Interpolate = false,
            Text = PromptText.Dynamic(_ => current),
        });
        service.Variable("fixed", _ =>
        {
            variables++;
            return current;
        });
        service.Tools(_ =>
        {
            tools++;
            return new ToolProviderResult([
                new ToolSchema(
                    "accepted_tool",
                    current,
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "object",
                        ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal),
                    },
                    true),
            ]);
        });
        OnAssemble(ctx, (assembly, _, next) =>
        {
            assemblies++;
            var accepted = (PromptAssembly)next()!;
            accepted.Contexts.Add(new AssembledContext { Name = "expert", Text = "accepted only" });
            return accepted;
        });

        var accepted = service.Assemble();
        current = "after";

        var refreshed = service.RefreshContext(accepted);

        Assert.Equal(
            new[] { ("live", "after"), ("expert", "accepted only") },
            refreshed.Contexts.Select(context => (context.Name, context.Text)).ToList());

        // 刷新**不**回写入参。
        Assert.Equal("before", accepted.Contexts[0].Text);

        // 三条通道是同一个实例（不是"内容相等的副本"）——这是"没有重装配"最硬的证据。
        Assert.Same(accepted.Sections, refreshed.Sections);
        Assert.Same(accepted.Tools, refreshed.Tools);
        Assert.Same(accepted.Variables, refreshed.Variables);
        Assert.Equal("before", refreshed.Tools[0].Description);

        // 插值开关跟着搬：`interpolate: false` 的那条刷新之后仍然是 `false`。
        Assert.False(refreshed.Contexts[0].Interpolate);

        Assert.Equal((1, 1, 1), (assemblies, tools, variables));
    }

    /// <summary>缺席的必需上下文按位置插回去：插在第一个"位置更大"的条目之前，不是追加到末尾。</summary>
    /// <remarks>
    /// <para>
    /// 两行数据分别走两条路：<c>later=false</c> 时接受清单是空的（必需条目直接追加），
    /// <c>later=true</c> 时清单里只剩一条位置更大的 <c>later</c>（必需条目必须插到它**前面**）。
    /// 只判前者的话，"一律追加到末尾"的实现同样通过——而那条错法在真实场景里会让
    /// 一条 <c>order: 0</c> 的必需事实排到 <c>order: 10</c> 的可选事实后面。
    /// </para>
    /// <para>
    /// 同一张清单里还放了一条**没有提供者**的 <c>expert</c>：它必须原样留下，
    /// 而且**不能**当插入点（上游是用"当前提供者"判顺序的，未注册的条目没有位置）。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoresMissingRequiredContextsBeforeALaterRegisteredContext(bool later)
    {
        var (_, service) = Mount();
        service.Context(new PromptContext { Name = "required", Order = 0, Text = "fresh", Required = true });
        service.Context(new PromptContext { Name = "later", Order = 10, Text = "last" });

        var accepted = service.Assemble();
        var laterEntry = accepted.Contexts.Single(context => context.Name == "later");
        accepted.Contexts.Clear();
        if (later)
        {
            accepted.Contexts.Add(new AssembledContext { Name = "expert", Text = "extra" });
            accepted.Contexts.Add(laterEntry);
        }

        var refreshed = service.RefreshContext(accepted);

        Assert.Equal(
            later
                ? new[] { ("expert", "extra"), ("required", "fresh"), ("later", "last") }
                : new[] { ("required", "fresh") },
            refreshed.Contexts.Select(context => (context.Name, context.Text)).ToList());
    }

    /// <summary>当前抑制只摘可选条目，且可选提供者**根本不求值**；瀑布追加的条目也不留。</summary>
    /// <remarks>
    /// 可选提供者在抑制期抛错——于是"先求值再过滤"的实现会红在异常上，而不仅仅是结果不对。
    /// 这一格与 <c>retains required user context…</c> 那条（装配侧的同一件事）是两回事：
    /// 那边判的是装配时的过滤，这边判的是**刷新时的**过滤，两条路径各写一遍。
    /// </remarks>
    [Fact]
    public void AppliesCurrentSuppressionWithoutEvaluatingOptionalProvidersOrKeepingAdditions()
    {
        var (_, service) = Mount();
        var suppressed = false;

        service.Context(new PromptContext
        {
            Name = "required",
            Order = 0,
            Required = true,
            Text = PromptText.Dynamic(_ => "current"),
        });
        service.Context(new PromptContext
        {
            Name = "optional",
            Order = 10,
            Text = PromptText.Dynamic(_ => suppressed
                ? throw new InvalidOperationException("suppressed context was evaluated")
                : "optional"),
        });

        var accepted = service.Assemble();
        accepted.Contexts.Add(new AssembledContext { Name = "expert", Text = "accepted optional" });

        var restore = service.SuppressRuntimeContext();
        suppressed = true;

        var refreshed = service.RefreshContext(accepted);

        Assert.Equal(
            new[] { ("required", "current") },
            refreshed.Contexts.Select(context => (context.Name, context.Text)).ToList());
        restore.Dispose();
    }

    /// <summary>缺席的必需条目按位置插进"已有条目"之间，而不是按注册顺序排。</summary>
    /// <remarks>
    /// <b>这条专打"追加到末尾"。</b> 两条必需条目按 <c>20</c>、<c>5</c> 的顺序注册、接受清单为空：
    /// 先插 <c>a</c>（无插入点 ⇒ 末尾），再插 <c>b</c>（第一个位置更大的条目是 <c>a</c> ⇒ 插到它**前面**），
    /// 结果是 <c>[b, a]</c>。一个"按注册顺序追加"的实现在这里给出 <c>[a, b]</c>。
    /// </remarks>
    [Fact]
    public void InsertsMissingRequiredContextsBetweenExistingEntriesByOrder()
    {
        var (_, service) = Mount();
        service.Context(new PromptContext { Name = "a", Order = 20, Text = "A", Required = true });
        service.Context(new PromptContext { Name = "b", Order = 5, Text = "B", Required = true });

        var accepted = service.Assemble();
        accepted.Contexts.Clear();

        var refreshed = service.RefreshContext(accepted);

        Assert.Equal(
            new[] { ("b", "B"), ("a", "A") },
            refreshed.Contexts.Select(context => (context.Name, context.Text)).ToList());
    }

    /// <summary>位置**相同**时插在它后面（上游用的是严格大于，不是大于等于）。</summary>
    /// <remarks>
    /// <b>这条只判一个字符。</b> 把 `next.Order &gt; provider.Order` 写成 `&gt;=` 时，
    /// 上面两条用例全绿（它们的插入点位置都严格更大），因为"同位置"在真实部署里少见到
    /// 没人写用例——于是这一条就是那个 `=` 的唯一判据。断言的顺序 <c>[accepted, req]</c>
    /// 与"插到前面"给出的 <c>[req, accepted]</c> 不同形。
    /// </remarks>
    [Fact]
    public void InsertsAMissingRequiredContextAfterAnEntryWithTheSameOrder()
    {
        var (_, service) = Mount();
        service.Context(new PromptContext { Name = "accepted", Order = 5, Text = "kept" });
        service.Context(new PromptContext { Name = "req", Order = 5, Text = "restored", Required = true });

        var accepted = service.Assemble();
        var kept = accepted.Contexts.Single(context => context.Name == "accepted");
        accepted.Contexts.Clear();
        accepted.Contexts.Add(kept);

        var refreshed = service.RefreshContext(accepted);

        Assert.Equal(
            new[] { ("accepted", "kept"), ("req", "restored") },
            refreshed.Contexts.Select(context => (context.Name, context.Text)).ToList());
    }

    /// <summary>刷新不改入参的清单本身，也不复用它的实例。</summary>
    /// <remarks>
    /// 前一条判的是"入参里某一条的正文没被改"，这一条判的是**清单**：实现如果就地
    /// <c>Insert</c> 进 <c>assembly.Contexts</c> 再返回一份拷贝，前一条照样绿——
    /// 因为要被插进去的那条本来就不在入参里，正文没变。这里两侧都判：入参仍然为空，
    /// 而且返回的清单**不是**入参那个实例。
    /// </remarks>
    [Fact]
    public void DoesNotMutateTheAcceptedContextListInPlace()
    {
        var (_, service) = Mount();
        service.Context(new PromptContext { Name = "required", Order = 0, Text = "fresh", Required = true });

        var accepted = service.Assemble();
        accepted.Contexts.Clear();

        var refreshed = service.RefreshContext(accepted);

        Assert.Single(refreshed.Contexts);
        Assert.Empty(accepted.Contexts);
        Assert.NotSame(accepted.Contexts, refreshed.Contexts);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static (Context Ctx, SystemPrompt Service) Mount()
    {
        var ctx = new Context();
        return (ctx, new SystemPrompt(ctx, new SystemPromptConfig()));
    }

    private static IEffectHandle OnAssemble(
        Context ctx,
        Func<PromptAssembly, AssembleContext, Func<object?>, object?> listener) =>
        ctx.On(
            SystemPrompt.AssembleEvent,
            args => listener((PromptAssembly)args[0]!, (AssembleContext)args[1]!, (Func<object?>)args[^1]!));
}
