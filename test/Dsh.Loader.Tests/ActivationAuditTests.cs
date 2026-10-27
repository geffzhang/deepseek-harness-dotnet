namespace Dsh.Loader.Tests;

using Dsh.Cordis;

/// <summary>
/// <see cref="EntryAudit"/> 与 <see cref="TreeAuditSource"/>：真树 → 审计那一面的一行一句转发。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组判据的存在理由是"别让审计只在假条目上绿"。</b> 审计自己有 20 条判据，但输入是
/// 手写的假条目；如果转发这一层把 <c>State</c> 读错（比如把 <c>Pending</c> 当 <c>Active</c>），
/// 那 20 条一条都不会红。所以这里用**真树**（真 <see cref="Loader"/>、真 fiber）问一遍。
/// </para>
/// <para>
/// 判据只钉"审计读到的东西对不对"，不重复审计的策略：这一层的输出就是那几个值。
/// </para>
/// </remarks>
public sealed class ActivationAuditTests
{
    private static PluginTable Table() => new();

    [Fact]
    public async Task ProjectsAnActiveEntryOntoTheAuditShape()
    {
        var table = Table().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), table);

        var id = await tree.CreateAsync(new EntryOptions { Id = "a", Name = "alpha" });
        await tree.AwaitAsync();

        var row = Assert.Single(tree.AsAuditSource().AuditEntries());
        Assert.Equal(id, row.Id);
        Assert.Equal("alpha", row.Module);
        Assert.False(row.Disabled);
        Assert.True(row.HasFiber);

        // 2 = FiberState.Active（数值与上游逐位一致，见 FiberState 的注释）。
        Assert.Equal((int)FiberState.Active, row.FiberState);
    }

    [Fact]
    public async Task ReportsTheServicesAPendingEntryIsWaitingFor()
    {
        // 声明依赖 `missing`，而这个上下文里没有这个服务 ⇒ fiber 停在 Pending。
        var table = Table().Register(
            "waiter",
            static (_, _) => Effect.None.Instance,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["missing"] = null });
        var tree = TestSetup.Tree(TestSetup.Root(), table);

        await tree.CreateAsync(new EntryOptions { Id = "w", Name = "waiter" });

        var row = Assert.Single(tree.AsAuditSource().AuditEntries());
        Assert.True(row.HasFiber);
        Assert.Equal((int)FiberState.Pending, row.FiberState);

        // 审计按 Inject 的键逐个问服务；问不到的那一个就是"缺的服务"。
        Assert.Contains("missing", row.Inject.Keys);
        Assert.Null(row.GetService("missing"));
    }

    [Fact]
    public async Task ReportsADisabledEntryAsDisabledAndStaysInTheSource()
    {
        // 禁用的行**仍在**枚举里：审计要自己跳过它（上游的 `if (entry.disabled) continue`）。
        // 若转发这一层把禁用行滤掉，"必需的条目被禁用"就再也没人判得到。
        var table = Table().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), table);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "alpha", Disabled = true });

        var row = Assert.Single(tree.AsAuditSource().AuditEntries());
        Assert.True(row.Disabled);
    }

    [Fact]
    public async Task ReportsANameTheTableCannotResolve()
    {
        // 解析不到的模块名：审计在这一支要拿"再解析一次会报的错"，所以 ImportAsync 必须抛。
        var tree = TestSetup.Tree(TestSetup.Root(), Table());
        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "nowhere" });

        var row = Assert.Single(tree.AsAuditSource().AuditEntries());

        // 从来没有起来的行没有 fiber：审计靠这一位区分"根本没导入"与"导入了但状态不对"。
        Assert.False(row.HasFiber);
        await Assert.ThrowsAsync<PluginNotFoundException>(row.ImportAsync);
    }

    [Fact]
    public async Task GivesTheSameProjectionForTheSameEntryEveryTime()
    {
        // **这是"承载根配置的那一行必须起来"那条判据的前提。**
        // 审计认那一行靠**引用相等**（id 会撞，不能拿来判）。若这个投影器每次枚举都现造一个
        // 包装，调用方手里的那个与被枚举出来的那个必然不是同一个对象，那条判据就**恒为假**——
        // 于是根配置读不出来会被静静地降级成"一个可选插件没起来"，启动**假装成功**。
        //
        // 假条目上测不出这件事：假源是把同一个对象既放进源又当参数传的。只有真树能暴露。
        var table = Table().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), table);

        var id = await tree.CreateAsync(new EntryOptions { Id = "a", Name = "alpha" });
        var source = tree.AsAuditSource();

        var fromEnumeration = Assert.Single(source.AuditEntries());
        var fromEnumerationAgain = Assert.Single(source.AuditEntries());

        // 条目本身（不是它的投影）也要拿得到同一个投影——`boot` 手里只有 `Entry`。
        var entry = Assert.Single(tree.Entries());
        var byEntry = source.For(entry);

        Assert.Same(fromEnumeration, fromEnumerationAgain);
        Assert.Same(fromEnumeration, byEntry);
        Assert.Equal(id, byEntry.Id);
    }
}
