namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary><see cref="EntryComposition"/>：把补丁层合成到空树。</summary>
/// <remarks>
/// 上游 <c>describe('composeEntries')</c> 一条 <c>it</c>，四个观察点：合成结果、告警里带引号的 id、
/// 默认告警汇静默、以及"没有 layer 时是空树"。
/// </remarks>
public sealed class EntryCompositionTests
{
    private static Dictionary<string, object?> Config(long value) =>
        new(StringComparer.Ordinal) { ["a"] = value };

    [Fact]
    public void AppliesLayersOverAnEmptyRootAndReportsSkippedPatches()
    {
        var warnings = new List<string>();

        var entries = EntryComposition.Compose(
            [
                [new PatchOptions { Insert = [new EntryOptions { Id = "x", Name = "pkg-x", Config = Config(1) }] }],
                [
                    new PatchOptions { Id = "x", Overrides = new EntryOptionsPatch { Config = Optional<object?>.Of(Config(2)) } },
                    new PatchOptions { Id = "missing", Overrides = new EntryOptionsPatch() },
                ],
            ],
            warnings.Add);

        var row = Assert.Single(entries);
        Assert.Equal("x", row.Id);
        Assert.Equal("pkg-x", row.Name);

        // 后一层把前一层插入的行改掉了：`{ id: 'x', name: 'pkg-x', config: { a: 2 } }`。
        var config = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(row.Config);
        Assert.Equal(2L, config["a"]);

        // 打不到的那条只报一次，且 id 是**带引号的**（`%C` 的渲染是 `JSON.stringify`）。
        Assert.Contains("\"missing\"", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void StaysSilentByDefaultBecauseBootRepeatsTheWarnings()
    {
        // 默认告警汇是空操作：派生阶段重复打印会让同一条告警出现两次。
        var entries = EntryComposition.Compose(
            [[new PatchOptions { Id = "missing", Overrides = new EntryOptionsPatch() }]]);

        Assert.Empty(entries);
    }

    [Fact]
    public void ComposesToAnEmptyTreeWithNoLayers()
    {
        // 上游 `applyEntryPatches([], [], …)` → `[]`。这条防的是"没有层就返回 null"这类改动：
        // 下游一律按列表用，null 会在第一个 `.Count` 处炸，而那是别的层的错。
        Assert.Empty(EntryComposition.Compose([]));
        Assert.Empty(EntryComposition.Compose([[], []]));
    }
}
