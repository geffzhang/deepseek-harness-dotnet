namespace Dsh.Session.Format.Catalog.Tests;

using System.Globalization;
using Dsh.Session.Format;
using static CatalogFixture;

/// <summary>预备选集在历史条目里的迁移（上游 <c>preset-migration.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这个文件是"上游有多少个用例也要数"的第三次提醒。</b> `session-format-catalog/tests/`
/// 下有五个 spec，我一直只对着 <c>catalog</c>/<c>children</c>/<c>current</c> 三个在写，
/// 另两个（本文件与 <c>developer-history</c>）是逐目录数 `wc -l` 时才露出来的。
/// </para>
/// <para>
/// <b>它验的是"改名只发生一次、且只对历史格式发生"。</b> <c>agentPreset: 'code'</c> 在
/// v0–v2 是旧的预备选集名，迁到当前格式后必须变成 <c>ptc</c>；而 v3 里同名的
/// <c>'code'</c> 是**用户自定义**的预备选集，必须原样保留。两条断言方向相反，
/// 合起来才排除了"见到 code 就换"这种粗暴实现。
/// </para>
/// </remarks>
public sealed class PresetMigrationTests
{
    /// <summary>历史格式的播种头连同每一条继承的与本地的事件都要被迁移。</summary>
    /// <param name="version">源版本。</param>
    /// <remarks>
    /// <b>三条断言各自钉一个不变量。</b> ①头里的 <c>agentPreset</c> 变了；
    /// ②事件里的 <c>agentPreset</c> 全变了（含继承段与本地段）；
    /// ③序号连续且 <c>session/end-seed</c> 落在切点上——这条才是"迁移不是就地改值，
    /// 而是重排过序号"的证据。
    /// </remarks>
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(2L)]
    public void MigratesASeededHeaderAndEveryInheritedAndLocalSelection(long version)
    {
        // v0/v1 用 seedLength，v2 起用 isSeeded。上游这里是解构展开，本仓用占位符塞一段碎片。
        var seed = version == 2 ? "\"isSeeded\":true" : "\"seedLength\":2";
        var header = H(Text(
            """{"type":"session","version":@version@,"id":"code","createdAt":1,"parentSession":"parent","delegationDepth":0,"agentPreset":"code",@seed@}""",
            ("version", version.ToString(CultureInfo.InvariantCulture)),
            ("seed", seed)));

        var selections = new[] { "code", "standard", "code", "minimal", "code" };
        var rows = selections
            .Select((preset, index) => E(Text(
                """{"type":"agent-preset/selected","seq":@seq@,"time":@time@,"data":{"agentPreset":"@preset@"}}""",
                ("seq", (index + (version == 2 && index >= 2 ? 1 : 0)).ToString(CultureInfo.InvariantCulture)),
                ("time", (index + 1).ToString(CultureInfo.InvariantCulture)),
                ("preset", preset))))
            .ToList();

        if (version == 2)
        {
            // v2 的切点要显式写进源日志；v0/v1 的切点由 seedLength 在迁移边里补出来。
            rows.Insert(2, E("""{"type":"session/end-seed","seq":2,"time":2,"data":{"inherited":true}}"""));
        }

        var artifact = Restore(ChildrenCatalog.Create([]), header, rows);

        Assert.Equal(4, artifact.Header.Version);
        Assert.Equal("code", artifact.Header.Id);
        Assert.Equal("ptc", artifact.Header.AgentPreset.Value);
        Assert.True(artifact.Header.IsSeeded);
        Assert.Equal(2, artifact.InheritedEventCount);
        Assert.Equal([0L, 1L, 2L, 3L, 4L, 5L], artifact.Events.Select(@event => @event.Seq).ToArray());
        Assert.Equal("session/end-seed", artifact.Events[2].Type);

        var projected = artifact.Events
            .Where(@event => @event.Type == "agent-preset/selected")
            .Select(@event =>
                (@event.Data as SessionJsonObject)?.Get("agentPreset") is SessionJsonString preset
                    ? preset.Value
                    : string.Empty)
            .ToArray();
        Assert.Equal(["ptc", "standard", "ptc", "minimal", "ptc"], projected);
    }

    /// <summary>v3 里叫 <c>code</c> 的自定义预备选集不被当成旧名字改写。</summary>
    /// <remarks>
    /// <b>这条与上一条方向相反，必须同存。</b> 上一条证明"旧名字要换"，这一条证明
    /// "新格式里的同名不要动"。少了任何一条，"见到 code 就换"与"永远不换"都能全绿。
    /// </remarks>
    [Fact]
    public void DoesNotReinterpretAV3CustomPresetNamedCode()
    {
        var header = H(
            """{"type":"session","version":3,"id":"native","createdAt":1,"isSeeded":false,"delegationDepth":0,"agentPreset":"code"}""");
        var row = E("""{"type":"agent-preset/selected","seq":0,"time":1,"data":{"agentPreset":"code"}}""");

        var artifact = Restore(ChildrenCatalog.Create([]), header, [row]);

        Assert.Equal(4, artifact.Header.Version);
        Assert.Equal("code", artifact.Header.AgentPreset.Value);
        Assert.Equal(
            "code",
            (artifact.Events[0].Data as SessionJsonObject)?.Get("agentPreset") is SessionJsonString preset ? preset.Value : null);
    }
}
