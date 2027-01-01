namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;

/// <summary>
/// 预设声明面读取（<c>list</c>／<c>remoteExportList</c>／<c>compositionInventory</c>／<c>resolve</c>）
/// 与默认预设三面（<c>defaultId</c>＝保存覆盖 ?? 部署默认）的判据。上游对应
/// <c>packages/preset/agent-preset-registry/tests/registry.spec.ts</c> 的
/// 「inventories active and disabled child entries and declared display metadata」、
/// 「resolves the saved default over the deployment default, and drops a removed override」、
/// 「reports a failed definition while allowing healthy definitions」等；Loader 行树
/// （组合行 rows）、挂载审计与 YAML 文档面留作边界。
/// </summary>
/// <remarks>
/// 夹具复用 <see cref="PresetSelectFixture"/>：真会话存储＋真投影注册表＋真预设组合服务，
/// 已按登记序注册 standard／minimal 两个无 order 的定义。broken 诊断是惰性的（激活推迟到
/// 第一次组合，形态差记 §1209），所以让一个定义可见失败必须先对它尝试一次组合。
/// </remarks>
public sealed class AgentPresetRosterTests
{
    [Fact]
    public async Task T3313OrdersListByDeclaredOrderThenIdentityAndMarksTheRosterDefault()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        fixture.Presets.Register("alpha", "alpha persona", 2, _ => { }, fixture.Ctx);
        fixture.Presets.Register("beta", "beta persona", 1, _ => { }, fixture.Ctx);
        fixture.Presets.Default = "standard";

        var rows = fixture.Presets.List();
        Assert.Equal(["beta", "alpha", "minimal", "standard"], rows.Select(row => row.Id).ToArray());
        Assert.Equal(1, rows[0].Order);
        Assert.Equal(2, rows[1].Order);
        Assert.Null(rows[2].Order);
        Assert.Equal("beta persona", rows[0].Description);
        Assert.All(rows, row => Assert.Null(row.Broken));

        var roster = fixture.Presets.Roster();
        Assert.Equal(rows.Count, roster.Count);
        Assert.True(roster.Single(row => row.Id == "standard").IsDefault);
        Assert.False(roster.Single(row => row.Id == "minimal").IsDefault);

        // 清单保持登记序（上游 compositionInventory 不排序、不含 order）。
        var inventory = fixture.Presets.CompositionInventory();
        Assert.Equal(["standard", "minimal", "alpha", "beta"], inventory.Select(row => row.Id).ToArray());
        Assert.True(inventory.Single(row => row.Id == "standard").IsDefault);
        Assert.False(inventory.Single(row => row.Id == "alpha").IsDefault);
    }

    [Fact]
    public async Task T3314ResolvesTheSavedDefaultOverTheDeploymentDefaultAndDropsARemovedOverride()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();

        fixture.Presets.Default = "standard";
        Assert.Equal("standard", fixture.Presets.DefaultId);

        fixture.Presets.SelectedDefault = "minimal";
        Assert.Equal("minimal", fixture.Presets.DefaultId);
        Assert.Equal("minimal", fixture.Presets.Resolve(null).Id);

        // 撤销保存的覆盖（上游 replace 丢弃 selectedDefault）后回落部署默认。
        fixture.Presets.SelectedDefault = null;
        Assert.Equal("standard", fixture.Presets.DefaultId);
        Assert.Equal("standard", fixture.Presets.Resolve(null).Id);
    }

    [Fact]
    public async Task T3315ResolveReportsActivationDiagnosticsAndRejectsUnknownIdentities()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        fixture.Presets.Register("broken", "broken persona", _ =>
            throw new InvalidOperationException("boom"), fixture.Ctx);

        // 惰性激活：broken 只有在第一次组合尝试之后才进诊断。
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Presets.ComposeAsync(fixture.Agent.Ctx, "broken"));
        Assert.Contains("agent preset \"broken\": boom", failure.Message, StringComparison.Ordinal);

        var resolved = fixture.Presets.Resolve("broken");
        Assert.Equal("broken", resolved.Id);
        Assert.Equal("boom", resolved.Broken);

        var rows = fixture.Presets.List();
        Assert.Equal("boom", rows.Single(row => row.Id == "broken").Broken);
        Assert.All(rows.Where(row => row.Id != "broken"), row => Assert.Null(row.Broken));

        Assert.Equal("boom", fixture.Presets.CompositionInventory().Single(row => row.Id == "broken").Broken);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Task.FromResult(fixture.Presets.Resolve("absent")));
        Assert.Equal("Unknown agent preset: absent", missing.Message);
    }

    [Fact]
    public async Task T3316RosterFollowsTheSavedDefaultOverTheDeploymentDefault()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        fixture.Presets.Default = "minimal";

        Assert.True(fixture.Presets.Roster().Single(row => row.Id == "minimal").IsDefault);
        Assert.DoesNotContain(fixture.Presets.Roster(), row => row.IsDefault && row.Id != "minimal");

        fixture.Presets.SelectedDefault = "standard";
        Assert.True(fixture.Presets.Roster().Single(row => row.Id == "standard").IsDefault);
        Assert.False(fixture.Presets.Roster().Single(row => row.Id == "minimal").IsDefault);

        fixture.Presets.SelectedDefault = null;
        Assert.True(fixture.Presets.Roster().Single(row => row.Id == "minimal").IsDefault);
        Assert.False(fixture.Presets.Roster().Single(row => row.Id == "standard").IsDefault);
    }

    [Fact]
    public async Task T3317InventoryKeepsInsertionOrderAndCarriesDescriptions()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        // order 与登记序相反：清单不该被它重排（排序是 list/roster 的语义）。
        fixture.Presets.Register("beta", "beta persona", 1, _ => { }, fixture.Ctx);
        fixture.Presets.Register("alpha", "alpha persona", 2, _ => { }, fixture.Ctx);

        var inventory = fixture.Presets.CompositionInventory();
        Assert.Equal(["standard", "minimal", "beta", "alpha"], inventory.Select(row => row.Id).ToArray());
        Assert.Equal("minimal persona", inventory.Single(row => row.Id == "minimal").Description);
        Assert.Equal("alpha persona", inventory.Single(row => row.Id == "alpha").Description);
        Assert.All(inventory, row => Assert.Null(row.Broken));
    }

    [Fact]
    public async Task T3318ResolveWithoutAnyDefaultRejectsAndExplicitIdentitiesStillWork()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        Assert.Null(fixture.Presets.Default);
        Assert.Null(fixture.Presets.SelectedDefault);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Task.FromResult(fixture.Presets.Resolve(null)));
        Assert.Equal("no agent preset default is configured", missing.Message);

        Assert.Equal("minimal", fixture.Presets.Resolve("minimal").Id);
        Assert.Null(fixture.Presets.Resolve("minimal").Broken);
    }
}
