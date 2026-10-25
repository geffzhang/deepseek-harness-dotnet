namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>已发布的 <c>code</c> 预设引用只改"精确的那个词"（上游 <c>preset-migration.spec.ts</c>）。</summary>
/// <remarks>
/// <b>这条用例守的是"改名不许做字符串替换"。</b> <c>code</c> 是个太短的词：
/// 内容里、工具参数里、别的预设名（<c>code-custom</c>、<c>Code</c>）里都可能有它。
/// 判据是"整个值恰好等于 <c>code</c>"，不是"包含 code"。
/// </remarks>
public sealed class PresetMigrationTests
{
    public static IEnumerable<object?[]> HeaderPresets =>
        new string?[] { null, "code", "ptc", "standard", "minimal", "custom-agent", "code-custom", "Code" }
            .Select(preset => new object?[] { preset });

    public static TheoryData<string> EventPresets => new() { "code", "ptc", "standard", "minimal", "custom-agent", "code-custom", "Code" };

    public static TheoryData<SessionJsonValue> MalformedSelections => new()
    {
        SessionJsonNull.Instance,
        SessionJson.Array(),
        SessionJson.Object(),
        V3.Obj(("agentPreset", V3.Num(1))),
    };

    [Theory]
    [MemberData(nameof(HeaderPresets))]
    public void MigratesOnlyTheExactLegacyHeaderPreset(string? agentPreset)
    {
        var source = V3.SourceHeader(id: "code", agentPreset: agentPreset);
        var target = SessionFormatV2ToV3Migration.Instance.MigrateHeader(source);

        var expected = V3.SourceHeader(id: "code", agentPreset: agentPreset == "code" ? "ptc" : agentPreset)
            .WithVersion(3);
        Assert.Equal(expected, target);
        // 源不动：头是值，改的是副本。
        Assert.Equal(V3.SourceHeader(id: "code", agentPreset: agentPreset), source);
    }

    [Theory]
    [MemberData(nameof(EventPresets))]
    public void PreservesAdmittedSelectionMetadata(string agentPreset)
    {
        var source = V3.Event(
            "agent-preset/selected",
            0,
            1,
            V3.Obj(("agentPreset", V3.Str(agentPreset))),
            ("ignorable", V3.Bool(true)));
        var (stage, collector, _) = V3.Start(V3.SourceHeader(id: "code"));
        stage.TransformEvent(source, collector);
        Assert.Equal(0, stage.Finish(collector));

        var expected = V3.Event(
            "agent-preset/selected",
            0,
            1,
            V3.Obj(("agentPreset", V3.Str(agentPreset == "code" ? "ptc" : agentPreset))),
            ("ignorable", V3.Bool(true)));
        Assert.Equal(expected, Assert.Single(collector.Values));
        // 源事件的载荷没被改。
        Assert.Equal(V3.Str(agentPreset), ((SessionJsonObject)source.Data).Get("agentPreset"));
    }

    [Theory]
    [MemberData(nameof(MalformedSelections))]
    public void RefusesMalformedDurableSelection(SessionJsonValue data)
    {
        Assert.ThrowsAny<SessionFormatException>(() => V3.Migrate([V3.Event("agent-preset/selected", 0, 1, data)]));
    }

    [Fact]
    public void RefusesUnauditedSelectionFields()
    {
        var topLevel = V3.Event(
            "agent-preset/selected",
            0,
            1,
            V3.Obj(("agentPreset", V3.Str("code"))),
            ("extension", V3.Str("code")));
        Assert.Throws<SessionFormatException>(() => V3.Migrate([topLevel]));

        var nested = V3.Event(
            "agent-preset/selected",
            0,
            1,
            V3.Obj(("agentPreset", V3.Str("code")), ("extension", V3.Obj(("agentPreset", V3.Str("code"))))));
        var failure = Assert.Throws<SessionFormatException>(() => V3.Migrate([nested]));
        Assert.Contains("unexpected field extension", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesSparseSourceSequences()
    {
        var sparse = V3.Event("agent-preset/selected", 19, 1, V3.Obj(("agentPreset", V3.Str("code"))));
        var failure = Assert.Throws<SessionFormatException>(() => V3.Migrate([sparse]));
        Assert.Contains("source events must be dense", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesUnclassifiedPresetLookingEventsEvenWhenIgnorable()
    {
        var source = V3.Event(
            "external/selected",
            0,
            1,
            V3.Obj(("agentPreset", V3.Str("code")), ("code", V3.Str("code"))),
            ("ignorable", V3.Bool(true)));
        Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V3.Migrate([source]));
    }
}
