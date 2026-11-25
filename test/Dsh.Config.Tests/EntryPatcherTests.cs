namespace Dsh.Config.Tests;

using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary><see cref="EntryPatcher"/>：补丁语义的每一条分支。</summary>
/// <remarks>
/// <para>
/// <b>这组测试守的是"配置分层不出错"，而分层出错从来不报错。</b> 补丁打歪了的表现是：
/// 某一行没被禁用、某个值还是默认的、某个覆盖层在这棵树上静默失效。全都不是异常，
/// 所以只能靠"每条分支都有一个断言"来守。
/// </para>
/// <para>
/// 上游 <c>vendor/include</c> 零测试，这里每条断言都对着 <c>src/index.ts</c> 的
/// <c>applyEntryPatches</c> 逐行读出来的行为。
/// </para>
/// </remarks>
public sealed class EntryPatcherTests
{
    private static EntryOptions Row(string id, string name = "p", object? config = null) =>
        new() { Id = id, Name = name, Config = config };

    private static EntryOptions GroupRow(string id, params EntryOptions[] children) =>
        new() { Id = id, Name = "cordis:group", Group = true, Config = children };

    private static EntryOptionsPatch Overrides(
        Optional<object?> config = default,
        Optional<bool?> disabled = default,
        Optional<bool?> group = default) => new()
        {
            Config = config,
            Disabled = disabled,
            Group = group,
        };

    private static List<PatchWarning> Collect(
        IReadOnlyList<EntryOptions> data,
        IReadOnlyList<PatchOptions> patches,
        out IReadOnlyList<EntryOptions> result)
    {
        var warnings = new List<PatchWarning>();
        result = EntryPatcher.Apply(data, patches, warnings.Add);
        return warnings;
    }

    [Fact]
    public void Apply_WhenThereAreNoPatches_ShouldReturnACopy()
    {
        // 上游 `return [...data]`：空补丁也要给一份新的列表。
        // 否则调用方"改返回值"就会改到缓存的那份解析结果上。
        var data = new List<EntryOptions> { Row("a") };

        var result = EntryPatcher.Apply(data, null);

        Assert.NotSame(data, result);
        Assert.Equal("a", Assert.Single(result).Id);
    }

    [Fact]
    public void Apply_WhenAPatchInsertsAtTheRoot_ShouldAppendToTheList()
    {
        var data = new List<EntryOptions> { Row("a") };

        var result = EntryPatcher.Apply(data, [new PatchOptions { Insert = [Row("b")] }]);

        Assert.Equal(["a", "b"], result.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenAPatchInsertsIntoAGroup_ShouldAppendToThatGroupsConfig()
    {
        var data = new List<EntryOptions> { GroupRow("g", Row("a")) };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "g", Insert = [Row("b")] },
        ]);

        var group = Assert.Single(result);
        var children = Assert.IsType<List<EntryOptions>>(group.Config);
        Assert.Equal(["a", "b"], children.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenTheInsertTargetIsMissing_ShouldWarnAndSkip()
    {
        var warnings = Collect(
            [GroupRow("g")],
            [new PatchOptions { Id = "nope", Insert = [Row("b")] }],
            out var result);

        Assert.Equal(PatchWarningKind.InsertTargetMissing, Assert.Single(warnings).Kind);
        Assert.Equal("nope", warnings[0].Id);

        // 关键：没有插进任何地方，也没有插到根冒充"没找到就放根"。
        Assert.Equal(["g"], result.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenTheInsertTargetIsNotAGroup_ShouldWarnAndSkip()
    {
        var warnings = Collect(
            [Row("a")],
            [new PatchOptions { Id = "a", Insert = [Row("b")] }],
            out var result);

        Assert.Equal(PatchWarningKind.InsertTargetNotGroup, Assert.Single(warnings).Kind);
        Assert.Equal(["a"], result.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenAGroupConfigIsNotAList_ShouldReplaceItWithTheInsertedRows()
    {
        // 上游 `if (!Array.isArray(target.config)) target.config = []`：
        // 原值被丢掉，不报错。一个声明成组却把 config 写成字符串的行，
        // 本来也没有"往它里面插行"的合理语义。
        var data = new List<EntryOptions> { GroupRow("g") with { Config = "not-a-list" } };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "g", Insert = [Row("b")] },
        ]);

        var children = Assert.IsType<List<EntryOptions>>(Assert.Single(result).Config);
        Assert.Equal("b", Assert.Single(children).Id);
    }

    [Fact]
    public void Apply_WhenAPatchOverridesFields_ShouldMergeThem()
    {
        var data = new List<EntryOptions> { Row("a") with { Disabled = null } };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions
            {
                Id = "a",
                Overrides = Overrides(
                    config: Optional<object?>.Of("patched"),
                    disabled: Optional<bool?>.Of(true)),
            },
        ]);

        var row = Assert.Single(result);
        Assert.Equal("patched", row.Config);
        Assert.True(row.Disabled);
    }

    [Fact]
    public void Apply_WhenAnOverrideOmitsAField_ShouldLeaveItAlone()
    {
        // 三态的核心：只说 config 的时候，disabled 不能被顺手清成 null。
        // 用两态的 EntryOptions 当补丁就会出这个错，而且没有任何提示。
        var data = new List<EntryOptions> { Row("a") with { Disabled = true, Group = null } };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "a", Overrides = Overrides(config: Optional<object?>.Of("x")) },
        ]);

        var row = Assert.Single(result);
        Assert.True(row.Disabled);
        Assert.Equal("x", row.Config);
    }

    [Fact]
    public void Apply_WhenAnOverrideHasNoId_ShouldWarn()
    {
        var warnings = Collect([Row("a")], [new PatchOptions { Overrides = Overrides() }], out _);

        Assert.Equal(PatchWarningKind.MissingId, Assert.Single(warnings).Kind);
    }

    [Fact]
    public void Apply_WhenTheOverrideTargetIsMissing_ShouldWarn()
    {
        var warnings = Collect(
            [Row("a")],
            [new PatchOptions { Id = "b", Overrides = Overrides() }],
            out _);

        Assert.Equal(PatchWarningKind.OverrideTargetMissing, Assert.Single(warnings).Kind);
    }

    [Fact]
    public void Apply_WhenTheNameMatches_ShouldApplyTheOverride()
    {
        var data = new List<EntryOptions> { Row("a", "alpha") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions
            {
                Id = "a",
                Name = "alpha",
                Overrides = Overrides(disabled: Optional<bool?>.Of(true)),
            },
        ]);

        Assert.True(Assert.Single(result).Disabled);
    }

    [Fact]
    public void Apply_WhenTheNameDoesNotMatch_ShouldSkipThatPatch()
    {
        // 一份跨产品线共用的补丁文件里，同一个 id 在另一棵树里可能指的是别的插件。
        // 静默覆盖会把那行的配置改坏，所以名字对不上就整条跳过。
        var warnings = Collect(
            [Row("a", "alpha") with { Disabled = null }],
            [
                new PatchOptions
                {
                    Id = "a",
                    Name = "beta",
                    Overrides = Overrides(disabled: Optional<bool?>.Of(true)),
                },
            ],
            out var result);

        var warning = Assert.Single(warnings);
        Assert.Equal(PatchWarningKind.NameMismatch, warning.Kind);
        Assert.Equal("beta", warning.ExpectedName);
        Assert.Equal("alpha", warning.ActualName);
        Assert.NotEqual(true, Assert.Single(result).Disabled);
    }

    [Fact]
    public void Apply_ShouldNotMutateTheInputRows()
    {
        // 上游为此 structuredClone。本仓的 record 挡住了改行，但**挡不住往组列表里塞一行**，
        // 所以列表本身还得复制。少了这一步，热重载会看到上一轮的插入结果叠上来。
        //
        // 用 `List<EntryOptions>` 当组的 config：**可变的那一份**才是要防的对象，
        // 数组本来就改不了，拿它测等于什么都没测。
        var children = new List<EntryOptions> { Row("a") };
        var data = new List<EntryOptions>
        {
            new() { Id = "g", Name = "cordis:group", Group = true, Config = children },
        };
        var before = children.Count;

        EntryPatcher.Apply(data, [new PatchOptions { Id = "g", Insert = [Row("b")] }]);

        // 调用方那份列表没被追加，入参那一行也还指着原来那份。
        Assert.Equal(before, children.Count);
        Assert.Same(children, data[0].Config);
    }

    [Fact]
    public void Apply_WhenALaterPatchTargetsAnInsertedRow_ShouldFindIt()
    {
        // 分层顺序：bundle 层插入的行，用户层要能配置它。
        // 少了"插入即索引"，被插入的行就是补丁不到的死角，而且不报错。
        var data = new List<EntryOptions> { GroupRow("g") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "g", Insert = [Row("new") with { Disabled = null }] },
            new PatchOptions { Id = "new", Overrides = Overrides(disabled: Optional<bool?>.Of(true)) },
        ]);

        var children = Assert.IsType<List<EntryOptions>>(Assert.Single(result).Config);
        Assert.True(Assert.Single(children).Disabled);
    }

    [Fact]
    public void Apply_WhenALaterPatchTargetsARowInsertedAtTheRoot_ShouldFindIt()
    {
        var result = EntryPatcher.Apply(
            [Row("a")],
            [
                new PatchOptions { Insert = [Row("b") with { Disabled = null }] },
                new PatchOptions { Id = "b", Overrides = Overrides(disabled: Optional<bool?>.Of(true)) },
            ]);

        Assert.True(result.Single(row => row.Id == "b").Disabled);
    }

    [Fact]
    public void Apply_ShouldIndexRowsInsideNestedGroups()
    {
        // 组里还有组。上游的 buildMap 是递归的，漏了递归则深层行永远打不上补丁。
        var data = new List<EntryOptions> { GroupRow("outer", GroupRow("inner", Row("deep"))) };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "deep", Overrides = Overrides(disabled: Optional<bool?>.Of(true)) },
        ]);

        var outer = Assert.Single(result);
        var inner = Assert.Single(Assert.IsType<List<EntryOptions>>(outer.Config));
        var deep = Assert.Single(Assert.IsType<List<EntryOptions>>(inner.Config));
        Assert.True(deep.Disabled);
    }

    [Fact]
    public void Apply_WhenANonGroupRowHoldsAnObjectArray_ShouldNotIndexIt()
    {
        // 普通插件的 config 里也可能恰好是对象数组，那些不是配置行。
        // 把它们当行索引会让补丁打到插件自己的数据上——而且能"成功"，最难查。
        var nested = new List<EntryOptions> { Row("decoy") };
        var data = new List<EntryOptions> { Row("a") with { Config = nested } };

        var warnings = Collect(
            data,
            [new PatchOptions { Id = "decoy", Overrides = Overrides() }],
            out _);

        Assert.Equal(PatchWarningKind.OverrideTargetMissing, Assert.Single(warnings).Kind);
    }

    /// <summary>补丁文件里那段 <c>config</c> 读进来是什么样：一串字典。</summary>
    private static List<object?> RawRows(params string[] ids)
    {
        var rows = new List<object?>(ids.Length);
        foreach (var id in ids)
        {
            rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = id,
                ["name"] = "./" + id + ".mjs",
            });
        }

        return rows;
    }

    [Fact]
    public void Apply_WhenAPatchReplacesAGroupConfigWithRows_ShouldReadThemAsRows()
    {
        // 上游 `target.config = value`：JS 里那串字典本来就是行（结构化类型）。
        // 本仓不转换的话它只是"一堆字典"——不报错，但下游没有任何一处认它（`C179`）。
        var data = new List<EntryOptions> { GroupRow("g") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "g", Overrides = Overrides(config: Optional<object?>.Of(RawRows("a", "b"))) },
        ]);

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(result).Config);
        Assert.Equal(["a", "b"], children.Select(row => row.Id));
        Assert.Equal("./a.mjs", children[0].Name);
    }

    [Fact]
    public void Apply_WhenALaterInsertTargetsAGroupWhoseConfigAPatchReplaced_ShouldKeepTheReplacedRows()
    {
        // **这条就是 `C179` 的症状。** `ApplyInsert` 里那句
        // `target.Config as IReadOnlyList<EntryOptions> ?? []` 在"config 是字典"时把**已有的行当空的**，
        // 于是补丁刚换上去的子行被静默丢掉，只留下插入的那一条——
        // 结局是一棵少了几行的树，而全程没有一条告警。
        //
        // 上游：`if (!Array.isArray(target.config)) target.config = []` 之后 push，
        // 而补丁换上去的 config **是**数组，于是 a、b 都在。
        var data = new List<EntryOptions> { GroupRow("g") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "g", Overrides = Overrides(config: Optional<object?>.Of(RawRows("a", "b"))) },
            new PatchOptions { Id = "g", Insert = [Row("c")] },
        ]);

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(result).Config);
        Assert.Equal(["a", "b", "c"], children.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenAPatchReplacesAGroupConfigWithRows_ShouldNotIndexThem()
    {
        // **替换进来的子行不进 id 索引。** 上游的 `buildMap` 只在开头和 `insert` 之后跑，
        // 被"覆盖"换进来的行从来不在 `entryMap` 里，于是后一层补丁按 id 打它们得到 "not found"。
        // 上游 `renderConfigDump` 的注释把这句写明了（"which the single-pass id index never sees"）。
        // 看起来像缺陷，但它是上游的行为，本仓照抄——否则 dump 的层级 diff 会与真正启动时不同。
        var data = new List<EntryOptions> { GroupRow("g") };

        var warnings = Collect(
            data,
            [
                new PatchOptions { Id = "g", Overrides = Overrides(config: Optional<object?>.Of(RawRows("a"))) },
                new PatchOptions { Id = "a", Overrides = Overrides(disabled: Optional<bool?>.Of(true)) },
            ],
            out var result);

        Assert.Equal(PatchWarningKind.OverrideTargetMissing, Assert.Single(warnings).Kind);
        Assert.Equal("a", warnings[0].Id);

        // 行还在，只是没被打上。
        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(result).Config);
        Assert.NotEqual(true, Assert.Single(children).Disabled);
    }

    [Fact]
    public void Apply_WhenAPatchReplacesANonGroupConfigWithRowShapedData_ShouldKeepItOpaque()
    {
        // **转换的闸门是"目标是不是组"，不是"数据长得像不像行"。**
        // 普通插件的 config 里也常有对象数组（`patches:` 之类），转成行就等于让
        // "改插件自己的数据"变成"改配置树"——而且能"成功"，最难查。
        var data = new List<EntryOptions> { Row("p") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "p", Overrides = Overrides(config: Optional<object?>.Of(RawRows("a"))) },
        ]);

        Assert.IsNotAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(result).Config);
        Assert.IsAssignableFrom<IReadOnlyList<object?>>(Assert.Single(result).Config);
    }

    [Fact]
    public void Apply_WhenAPatchPromotesARowToAGroup_ShouldReadItsConfigAsRows()
    {
        // 同一批里前一条把行改成组、后一条往这个组插行：转换必须看**改完之后**的 group，
        // 只看 `target.IsGroup`（改之前）就漏了这一支。
        var data = new List<EntryOptions> { Row("g") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions
            {
                Id = "g",
                Overrides = Overrides(
                    config: Optional<object?>.Of(RawRows("a")),
                    group: Optional<bool?>.Of(true)),
            },
            new PatchOptions { Id = "g", Insert = [Row("b")] },
        ]);

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(result).Config);
        Assert.Equal(["a", "b"], children.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenAPatchReplacesAGroupConfigWithNonRowData_ShouldKeepItVerbatim()
    {
        // 组配置被写成 `[1, 2]`：没有任何"配置行"的语义。上游当不透明数据留着，
        // 本仓照做（`TryRows` 返回 null，原值不动）——**不抛**，因为 `EntryPatcher`
        // 的契约是"从不因数据抛异常"。
        //
        // ⚠️ 这里有一条**已知**残留差（`C179`）：上游随后往这个组插入时，
        // `Array.isArray` 为真，于是 push 成 `[1, 2, 行]`（一个谁也读不了的大杂烩）；
        // 本仓只留插入的那条。两边都没有可用的结局，差别只在"碎成什么样"。
        var opaque = new List<object?> { 1, 2 };
        var data = new List<EntryOptions> { GroupRow("g") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "g", Overrides = Overrides(config: Optional<object?>.Of(opaque)) },
            new PatchOptions { Id = "g", Insert = [Row("b")] },
        ]);

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(result).Config);
        Assert.Equal(["b"], children.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenAPatchedGroupChildHasAnUnknownKey_ShouldStillReadItAsARow()
    {
        // 补丁行与配置文件行的"认不出的键"规则相反：配置行**报错**（`C061`），
        // 补丁行**丢掉那个键**。理由是本仓 `EntryOptions` 字段固定，而
        // "丢一个键"比"丢整段子行"损失小得多；上游两边都留着（`[key: string]: any`）。
        var data = new List<EntryOptions> { GroupRow("g") };
        var rows = RawRows("a");
        ((Dictionary<string, object?>)rows[0]!)["future"] = "whatever";

        var result = EntryPatcher.Apply(data, [
            new PatchOptions { Id = "g", Overrides = Overrides(config: Optional<object?>.Of(rows)) },
            new PatchOptions { Id = "g", Insert = [Row("b")] },
        ]);

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(result).Config);
        Assert.Equal(["a", "b"], children.Select(row => row.Id));
    }

    [Fact]
    public void Apply_WhenTheOverrideAlsoCarriesAnId_ShouldIgnoreIt()
    {
        // id 决定"打在哪"，不是"改成什么"。允许改 id 会让后续补丁找不到目标，
        // 上游也显式跳过了这个键。
        var data = new List<EntryOptions> { Row("a") };

        var result = EntryPatcher.Apply(data, [
            new PatchOptions
            {
                Id = "a",
                Overrides = new EntryOptionsPatch { Id = Optional<string?>.Of("renamed") },
            },
        ]);

        Assert.Equal("a", Assert.Single(result).Id);
    }

    [Fact]
    public void Apply_Twice_ShouldProduceTheSameResult()
    {
        // 重复应用（热重载）必须稳定：第一次的插入结果若被烤进输入，第二次会插两遍。
        var data = new List<EntryOptions> { GroupRow("g") };

        var patches = new[]
        {
            new PatchOptions { Id = "g", Insert = [Row("b")] },
            new PatchOptions { Id = "b", Overrides = Overrides(disabled: Optional<bool?>.Of(true)) },
        };

        var first = EntryPatcher.Apply(data, patches);
        foreach (var row in first)
        {
            Assert.NotNull(row);
        }

        var second = EntryPatcher.Apply(data, patches);

        var firstChildren = Assert.IsType<List<EntryOptions>>(first[0].Config);
        var secondChildren = Assert.IsType<List<EntryOptions>>(second[0].Config);
        Assert.Equal(["b"], firstChildren.Select(row => row.Id));
        Assert.Equal(["b"], secondChildren.Select(row => row.Id));
    }

    [Fact]
    public void Apply_ShouldNotShareInsertObjectsBetweenCalls()
    {
        // 上游直接 push insert 的元素，于是第二次应用时那些对象已经被第一次改过。
        // 本仓插入也复制：两次应用互相看不见对方。
        var inserted = new EntryOptions[] { Row("b") with { Disabled = null } };
        var patches = new[]
        {
            new PatchOptions { Insert = inserted },
            new PatchOptions { Id = "b", Overrides = Overrides(disabled: Optional<bool?>.Of(true)) },
        };

        var first = EntryPatcher.Apply([], patches);
        var second = EntryPatcher.Apply([], patches);

        Assert.True(first.Single(row => row.Id == "b").Disabled);
        Assert.True(second.Single(row => row.Id == "b").Disabled);

        // 补丁文件里那份不能被改。
        Assert.NotEqual(true, inserted[0].Disabled);
    }

    [Fact]
    public void PatchWarning_ShouldRenderLikeUpstream()
    {
        // 诊断文本是可观测输出（T004）：去掉着色占位符之后要和上游那句一模一样，
        // 否则日志对不上、grep 不到。
        //
        // ⚠️ **这条判据在 §138 被改过一次，原来钉的是错的。** 上游的模板是 cordis 的
        // printf 风格（`patch: entry %C not found`），`%C` 的渲染是 `JSON.stringify`，
        // 所以真跑起来参数是**带引号**的。反证在 `app-boot/tests/config-dump.spec.ts:142`：
        // `expect(warnings).toEqual([`${NAME}: [b.yml] patch: entry "child" not found`])`。
        // 原来那条断言写成不带引号，还注释着"和上游一模一样"——两句话，一句错。
        Assert.Equal(
            "patch insert: entry \"g\" not found",
            new PatchWarning(PatchWarningKind.InsertTargetMissing, "g").ToString());
        Assert.Equal(
            "patch: name mismatch for \"a\" (expected \"b\", got \"c\"), skipping",
            new PatchWarning(PatchWarningKind.NameMismatch, "a", "b", "c").ToString());
        Assert.Equal(
            "patch: id is required for non-insert patches",
            new PatchWarning(PatchWarningKind.MissingId, null).ToString());

        // JSON.stringify 不做的那几件事，这里也不做：非 ASCII、`<`、U+2028 原样输出；
        // 只转义引号、反斜杠与控制字符（短形式优先，其余 `\u00xx` 小写）。
        //
        // ⚠️ **两个控制字符不是凑数。** 只放 `\u0001` 时，`x4` 与 `X4` 的输出**一模一样**
        // （`0001` 全是数字），这条断言对"十六进制大小写"没有牙齿——§138 的变异 M13 就是
        // 这样绿过去的。`\u001f` 带一个字母，才真的判得住。
        Assert.Equal(
            "patch: entry \"中文 <ké>\" not found",
            new PatchWarning(PatchWarningKind.OverrideTargetMissing, "中文 <ké>").ToString());
        Assert.Equal(
            "patch: entry \"a\\\"b\\\\c\\td\\u0001\\u001f\" not found",
            new PatchWarning(PatchWarningKind.OverrideTargetMissing, "a\"b\\c\td\u0001\u001f").ToString());
    }

    // ── `disabled` 的两半互斥（§630，`C379`）─────────────────────────────────

    /// <summary>用一个布尔覆盖掉原有的表达式时，表达式必须被清空。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是上游 `dsh-headless` 打 `dsh-base` 的真实形状。</b> base 层把
    /// <c>hmr</c> 的行写成 <c>disabled: !!js "!ctx.get('profileContext')"</c>，
    /// headless 层用 <c>- id: hmr / disabled: true</c> 覆盖它。
    /// </para>
    /// <para>
    /// <b>本仓把 `disabled` 拆成两个字段，覆盖时就必须同时处理两半。</b>
    /// 只按字段逐个合并会留下「<c>Disabled = true</c> 而 <c>DisabledExpression</c> 还是旧表达式」
    /// 这种两个字段同时为真的状态——而 <c>DisabledExpression</c> 非空表示它优先
    /// ⇒ 打上去的 <c>true</c> 被静默压掉，补丁**看起来命中却毫无效果**。
    /// 修前实测：`hmr disabled=True expr=!ctx.get('profileContext')`，dump 里那一行
    /// 仍然是表达式，而上游显示的是 `disabled: true`。
    /// </para>
    /// <para>
    /// <b>判据必须同时断言两半。</b> 只断言 <c>Disabled == true</c> 在修前也成立
    /// （旧表达式不会阻止布尔被写上）——那正是这个 bug 能躲过既有 113 条判据的原因。
    /// </para>
    /// </remarks>
    [Fact]
    public void Apply_WhenABooleanOverridesAnExpression_ShouldClearTheExpression()
    {
        var data = new List<EntryOptions>
        {
            Row("hmr") with { DisabledExpression = "!ctx.get('profileContext')" },
        };

        Collect(
            data,
            [new PatchOptions { Id = "hmr", Overrides = Overrides(disabled: Optional<bool?>.Of(true)) }],
            out var result);

        var row = Assert.Single(result);
        Assert.True(row.Disabled);
        Assert.Null(row.DisabledExpression);
    }

    /// <summary>用一个表达式覆盖掉原有的布尔时，布尔必须被清空。</summary>
    /// <remarks>
    /// <b>与上一条成对，缺了它上一条就没有分辨力。</b> 若实现只是"写谁就清另一半"的单向逻辑，
    /// 反方向会留下两个字段同时为真（这次是布尔残留）。上游只有一个字段，
    /// 写表达式就是把布尔整个换掉——两个方向都得清。
    /// </remarks>
    [Fact]
    public void Apply_WhenAnExpressionOverridesABoolean_ShouldClearTheBoolean()
    {
        var data = new List<EntryOptions>
        {
            Row("a") with { Disabled = true },
        };

        Collect(
            data,
            [new PatchOptions
            {
                Id = "a",
                Overrides = Overrides(disabled: default) with
                {
                    DisabledExpression = Optional<string?>.Of("!ctx.get('x')"),
                },
            }],
            out var result);

        var row = Assert.Single(result);
        Assert.Null(row.Disabled);
        Assert.Equal("!ctx.get('x')", row.DisabledExpression);
    }

    /// <summary>补丁没提到 <c>disabled</c> 时，两半都保持原样。</summary>
    /// <remarks>
    /// <b>这条守的是"别过度清理"。</b> 前两条会诱使实现写成"每次覆盖都把两半重置"，
    /// 那样一个只改 <c>config</c> 的补丁会把 <c>disabled</c> 悄悄清掉——
    /// 而上游的规则是"没提到的键不动"。
    /// </remarks>
    [Fact]
    public void Apply_WhenThePatchDoesNotMentionDisabled_ShouldKeepBothHalves()
    {
        var data = new List<EntryOptions>
        {
            Row("a") with { DisabledExpression = "!ctx.get('y')" },
        };

        Collect(
            data,
            [new PatchOptions { Id = "a", Overrides = Overrides(config: Optional<object?>.Of("v")) }],
            out var result);

        var row = Assert.Single(result);
        Assert.Null(row.Disabled);
        Assert.Equal("!ctx.get('y')", row.DisabledExpression);
        Assert.Equal("v", row.Config);
    }
}
