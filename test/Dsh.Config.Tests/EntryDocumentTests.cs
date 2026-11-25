namespace Dsh.Config.Tests;

using Dsh.Loader;

/// <summary>
/// <see cref="EntryDocument"/>：配置文件数据与 <see cref="EntryOptions"/> 之间的映射。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层的每条分支都关系到"用户的数据还在不在"。</b> 上游是结构化类型，配置文件里那段数组
/// 直接就是配置行，没有转换这回事；本仓必须显式映射，于是每个键都要有一个明确的处置：
/// 认、还是当场报错。
/// </para>
/// <para>
/// 上游 <c>vendor/include</c> 零测试，对照物是 <c>EntryOptions</c> 的字段与
/// <c>Entry.update</c> 的 <c>sortKeys</c> 行为。
/// </para>
/// </remarks>
public sealed class EntryDocumentTests
{
    private static IReadOnlyDictionary<string, object?> Map(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    [Fact]
    public void Parse_WhenTheRowIsWellFormed_ShouldFillEveryField()
    {
        var rows = EntryDocument.Parse(new List<object?>
        {
            Map(
                ("id", "a"),
                ("name", "alpha"),
                ("config", Map(("k", "v"))),
                ("group", false),
                ("disabled", true),
                ("inject", Map(("svc", null))),
                ("isolate", Map(("svc", true))),
                ("intercept", Map(("svc", Map(("k", 1L)))))),
        });

        var row = Assert.Single(rows);
        Assert.Equal("a", row.Id);
        Assert.Equal("alpha", row.Name);
        Assert.Equal(false, row.Group);
        Assert.Equal(true, row.Disabled);
        Assert.Equal("svc", Assert.Single(row.Inject.Resolve()).Key);
        Assert.Equal(true, Assert.Single(row.Isolate!).Value);
        Assert.NotNull(row.Intercept);
    }

    [Fact]
    public void Parse_WhenARowHasAnUnknownKey_ShouldSayWhichOne()
    {
        // **不许静默丢。** 静默丢的表现是"配置看起来生效了"（其它键都对了），
        // 而用户写的那一项既没读进来也没写回去，只有他下次去文件里找时才发现。
        var error = Assert.Throws<FormatException>(() => EntryDocument.Parse(new List<object?>
        {
            Map(("id", "a"), ("name", "alpha"), ("enabld", true)),
        }));

        Assert.Contains("entry 1", error.Message, StringComparison.Ordinal);
        Assert.Contains("enabld", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_WhenTheTopLevelIsNotAnArray_ShouldFail()
    {
        // 空文件与写一半的文件都会走到这里，消息要与上游同义（"must be a top-level array"）：
        // 调用方拿它区分"文件空了"与"解析失败"。
        Assert.Throws<FormatException>(() => EntryDocument.Parse(null));
        Assert.Throws<FormatException>(() => EntryDocument.Parse(Map(("id", "a"))));
    }

    [Fact]
    public void Parse_WhenARowIsNotAMapping_ShouldReportItsPosition()
    {
        // 元素不是映射时，等到加载阶段只会得到"插件名是空的"这类间接错误，
        // 那种错误最难反推到"文件里第 2 项写错了"。
        var error = Assert.Throws<FormatException>(() => EntryDocument.Parse(new List<object?>
        {
            Map(("id", "a")),
            "not-a-row",
        }));

        Assert.Contains("entry 2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_WhenDisabledIsAnExpression_ShouldKeepItAsAnExpression()
    {
        // 上游把 `{__jsExpr}` 塞在 disabled 键里，靠类型松弛藏着；本仓拆成两个字段，
        // 于是"这是表达式"在类型上可见。**不能把它当成布尔**：那会把"按环境决定"
        // 压成"永远启用"或"永远禁用"。
        var row = Assert.Single(EntryDocument.Parse(new List<object?>
        {
            Map(("id", "a"), ("name", "alpha"), ("disabled", new JsExpression("flag"))),
        }));

        Assert.Equal("flag", row.DisabledExpression);
        Assert.Null(row.Disabled);
    }

    [Fact]
    public void Parse_WhenDisabledIsNeitherBooleanNorExpression_ShouldFail()
    {
        // `disabled: "yes"` 在 JS 里 truthy，在 TS 里类型不符但运行时能过。
        // 本仓不猜：要么布尔、要么表达式。
        Assert.Throws<FormatException>(() => EntryDocument.Parse(new List<object?>
        {
            Map(("id", "a"), ("name", "alpha"), ("disabled", "yes")),
        }));
    }

    [Fact]
    public void Format_ThenParse_ShouldRoundTrip()
    {
        // 写回再读回来必须还是同一份配置。少了这条，一次"保存"就会让配置悄悄变形。
        var original = new List<EntryOptions>
        {
            new()
            {
                Id = "a",
                Name = "alpha",
                Config = Map(("k", "v")),
                Disabled = true,
                Inject = InjectDecl.OfMap(Map(("svc", null))),
            },
            new()
            {
                Id = "g",
                Name = "cordis:group",
                Group = true,
                Config = new List<EntryOptions> { new() { Id = "b", Name = "beta" } },
            },
        };

        var reloaded = EntryDocument.Parse(EntryDocument.Format(original));

        Assert.Equal(2, reloaded.Count);
        Assert.Equal("a", reloaded[0].Id);
        Assert.Equal("v", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(reloaded[0].Config!)["k"]);
        Assert.Equal(true, reloaded[0].Disabled);
        Assert.True(reloaded[1].IsGroup);
        Assert.Equal("b", Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(reloaded[1].Config!)).Id);
    }

    [Fact]
    public void Format_ShouldWriteKeysInTheUpstreamOrder()
    {
        // 键序是配置文件可读性契约（C046）：id、name、其余字母序、config 最后。
        // 顺序随机重排会让版本控制里每次保存都是一整片改动。
        //
        // ⚠️ `OrderedDictionary`（§633）：旧实现返回普通 `Dictionary` 并依赖它的枚举顺序，
        // 而 **.NET 不保证那个顺序**。现在用保序容器，键序是容器本身的属性。
        var map = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.Single(Assert.IsType<List<object?>>(EntryDocument.Format(new List<EntryOptions>
            {
                new() { Id = "a", Name = "alpha", Group = false, Disabled = true, Config = "x" },
            }))));

        Assert.Equal(["id", "name", "disabled", "group", "config"], map.Keys);
    }

    [Fact]
    public void Format_WhenThereIsNoName_ShouldOmitItRatherThanWriteEmpty()
    {
        // 空 name 与"没有 name"在加载阶段是两种结果（前者是找不到的空插件名，
        // 后者会被当成"未命名"）。少写一个空串就不必让读的一侧去猜。
        var map = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.Single(Assert.IsType<List<object?>>(EntryDocument.Format(new List<EntryOptions>
            {
                new() { Id = "a" },
            }))));

        Assert.False(map.ContainsKey("name"));
    }
    /// <summary>§365 / <c>C228</c>：组行不写 <c>group: true</c> 时，子行照样读得成行。</summary>
    /// <remarks>
    /// <para>
    /// <b>真入口是 YAML 文本</b>，不是手搓的 <c>EntryOptions</c>：只有从文件读进来的那一段
    /// 才会经过 <see cref="EntryDocument.ParseRow"/> 的那个条件。旧版只在 <c>group == true</c>
    /// 时把 <c>config</c> 读成子行，于是这一行拿到的是"字典的列表"——启动期
    /// <c>Group.ParseConfig</c> 直接抛 <c>ArgumentException</c>、收集层报
    /// "expected a literal entry list"。上游 <c>app-boot/src/index.ts:469</c> 判的是名字，
    /// 不写标记也能跑。
    /// </para>
    /// <para>
    /// <b>两种写法各自都要走完</b>：只让"不写标记"通过而把老路径废掉，也是绿的错；
    /// 所以这里配一条写了标记的正对照，两批子行逐字段对。
    /// </para>
    /// </remarks>
    [Fact]
    public void Parse_WhenAGroupRowOmitsTheGroupMarker_ShouldStillReadItsChildrenAsRows()
    {
        var rows = RowsFromYaml("""
            - name: cordis:group
              config:
                - id: child
                  name: noop
            """);

        var row = Assert.Single(rows);
        // 情形真的造出来了：这一行没写标记，不是靠 `group: true` 混过去的。
        Assert.Null(row.Group);

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(row.Config!);
        var child = Assert.Single(children);
        Assert.Equal("child", child.Id);
        Assert.Equal("noop", child.Name);

        // 启动期入口：同一份 config 交给 Group 时不再抛"不是一批 EntryOptions"。
        Assert.Equal("child", Assert.Single(Group.ParseConfig(row.Config)).Id);

        // 正对照：写了标记的老路径不能被废掉。
        var marked = Assert.Single(RowsFromYaml("""
            - name: cordis:group
              group: true
              config:
                - id: child
                  name: noop
            """));
        Assert.True(marked.IsGroup);
        var markedChild = Assert.Single(
            Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(marked.Config!));
        Assert.Equal("child", markedChild.Id);
        Assert.Equal("noop", markedChild.Name);
    }

    /// <summary>§365：普通插件的 config 对象数组仍是不透明数据，不按形状猜成子行。</summary>
    /// <remarks>
    /// <b>这条挡的是最容易写错的那个修法</b>：「config 是一段映射数组就当成行」。
    /// 那会让每个普通插件的对象数组被读成 <c>EntryOptions</c>、把用户写的键悄悄丢掉，
    /// 而且写回时按 <c>ToOrderedPairs</c> 重排——一次静默的数据改写。
    /// 元素故意长得就像配置行（<c>id</c>／<c>name</c> 都有），只靠形状分不出来，
    /// 于是这条判据只可能靠"看名字"绿。
    /// </remarks>
    [Fact]
    public void Parse_WhenAnOrdinaryPluginHasAnArrayOfMappings_ShouldKeepItOpaque()
    {
        var rows = RowsFromYaml("""
            - name: noop
              config:
                - id: not-a-row
                  name: stays-a-string
                  extra: kept
            """);

        var row = Assert.Single(rows);
        Assert.Equal("noop", row.Name);
        Assert.Null(row.Group);

        // 不是"一批行"：仍然是配置数据里的字典列表。
        Assert.False(row.Config is IReadOnlyList<EntryOptions>);
        var items = Assert.IsAssignableFrom<IReadOnlyList<object?>>(row.Config!);
        var item = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Assert.Single(items));
        Assert.Equal("not-a-row", Assert.IsType<string>(item["id"]));
        Assert.Equal("stays-a-string", Assert.IsType<string>(item["name"]));
        Assert.Equal("kept", Assert.IsType<string>(item["extra"]));

        // 正对照：同一段数据换到组插件名下就真的读成行（按名字判，不按形状判）。
        var grouped = Assert.Single(RowsFromYaml("""
            - name: cordis:group
              config:
                - id: not-a-row
                  name: stays-a-string
            """));
        Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(grouped.Config!);
    }

    /// <summary>§365：不写标记的组行写回之后，子行仍是行，且不凭空造出 <c>group: true</c>。</summary>
    /// <remarks>
    /// <b>「读得出来」≠「写回去还是那个形状」。</b> <see cref="EntryDocument.Format"/> 里
    /// <c>FormatConfig</c> 那一支把 <c>IReadOnlyList&lt;EntryOptions&gt;</c> 递归回字典列表；
    /// 少了它，序列化器会把 record 写成它的 <c>ToString()</c>，下一次读回直接失败。
    /// 只判"写回不报错"会全绿，所以这里再读回一次并逐字段钉子行。
    /// </remarks>
    [Fact]
    public void Format_WhenAGroupRowOmitsTheGroupMarker_ShouldRoundTripItsChildren()
    {
        var rows = RowsFromYaml("""
            - name: cordis:group
              config:
                - id: child
                  name: noop
            """);

        var dumped = YamlConfig.Dump(EntryDocument.Format(rows));

        // 写回不替用户补一个他没写的标记（写盘的键集是 C046 的契约）。
        Assert.DoesNotContain("group: true", dumped, StringComparison.Ordinal);

        var reloaded = Assert.Single(RowsFromYaml(dumped));
        Assert.Null(reloaded.Group);
        var child = Assert.Single(
            Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(reloaded.Config!));
        Assert.Equal("child", child.Id);
        Assert.Equal("noop", child.Name);
    }

    /// <summary>§365：从 YAML 文本一路走到 <see cref="EntryDocument.Parse"/> 的取行夹具。</summary>
    private static IReadOnlyList<EntryOptions> RowsFromYaml(string yaml) =>
        EntryDocument.Parse(YamlConfig.Load(yaml));

    // ── §629：`inject` 的双形态（上游 `Inject = (keyof M)[] | { ... }`）─────────────

    /// <summary><c>inject</c> 写成**数组**时能解析，且写回仍是数组。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条是 `C377` ① 的收口判据。</b> 上游 `vendor/cordis/src/registry.ts:19`：
    /// <c>export type Inject = (keyof M)[] | { [K in keyof M]?: M[K] }</c>。
    /// 本仓原先只认映射 ⇒ 数组形态在**解析期**就抛
    /// <c>config entry key 'inject' must be a mapping</c>，而那个异常在
    /// <c>LoadProfileDirectory</c> 里被收进 <c>skippedBundles</c>
    /// ⇒ **整个 bundle 静默缺席**。上游 `dsh-headless` 正是写的数组形态。
    /// </para>
    /// <para>
    /// <b>写回那半必须一起钉。</b> 上游 `--dump-config` 对
    /// <c>inject: [headlessStartup]</c> 写回的是同样形态的列表，
    /// 而不是归一化后的 <c>headlessStartup: null</c>——
    /// 只在解析点归一化的实现能过"能解析"那半，但 dump 输出会与上游字节不同。
    /// </para>
    /// </remarks>
    [Fact]
    public void Parse_WhenInjectIsAnArray_ShouldAcceptItAndWriteItBackAsAnArray()
    {
        var rows = RowsFromYaml("""
            - id: a
              name: noop
              inject:
                - alpha
                - beta
            """);

        var row = Assert.Single(rows);

        // ① 能解析，且归一化后是两个"值都为 null"的键。
        Assert.Equal(InjectDecl.Form.Names, row.Inject.Kind);
        Assert.Equal(["alpha", "beta"], row.Inject.Resolve().Keys.ToArray());
        Assert.All(row.Inject.Resolve().Values, value => Assert.Null(value));

        // ② 写回是**列表**，不是映射。
        var dumped = YamlConfig.Dump(EntryDocument.Format(rows));
        Assert.Contains("- alpha", dumped, StringComparison.Ordinal);
        Assert.DoesNotContain("alpha: null", dumped, StringComparison.Ordinal);

        // ③ 往返一致：再读一遍还是数组形态。
        Assert.Equal(InjectDecl.Form.Names, Assert.Single(RowsFromYaml(dumped)).Inject.Kind);
    }

    /// <summary><c>inject</c> 写成映射时行为不变（回归护栏）。</summary>
    /// <remarks>
    /// <b>双形态不能"改成只认数组"。</b> 既有配置几乎全用映射写法，
    /// 而且映射形态能带拦截配置（数组形态只能要服务名）。
    /// 这条与上一条成对：只测数组的话，一个"把映射也当数组处理"的实现会漏过去。
    /// </remarks>
    [Fact]
    public void Parse_WhenInjectIsAMapping_ShouldStillAcceptIt()
    {
        var rows = RowsFromYaml("""
            - id: a
              name: noop
              inject:
                alpha: null
                beta:
                  k: 1
            """);

        var row = Assert.Single(rows);
        var resolved = row.Inject.Resolve();

        Assert.Equal(InjectDecl.Form.Map, row.Inject.Kind);
        Assert.Equal(2, resolved.Count);
        Assert.Null(resolved["alpha"]);
        Assert.NotNull(resolved["beta"]);
    }

    /// <summary><c>inject</c> 既不是数组也不是映射时报错，且文案两种形态都说。</summary>
    /// <remarks>
    /// <b>改文案就是改用户可见的输出。</b> 旧文案是
    /// <c>config entry key 'inject' must be a mapping</c>，在支持数组之后它已经不准确了
    /// ——照着它改的人会把数组改成映射，而数组本来就是合法的。
    /// 新文案必须同时说出两种形态。
    /// </remarks>
    [Fact]
    public void Parse_WhenInjectIsNeitherAnArrayNorAMapping_ShouldNameBothAllowedShapes()
    {
        var error = Assert.Throws<FormatException>(() => RowsFromYaml("""
            - id: a
              name: noop
              inject: 42
            """));

        Assert.Contains("'inject'", error.Message, StringComparison.Ordinal);
        Assert.Contains("mapping", error.Message, StringComparison.Ordinal);
        Assert.Contains("array", error.Message, StringComparison.Ordinal);
    }

    /// <summary>数组里的元素不是字符串时报错（上游类型是 <c>(keyof M)[]</c>）。</summary>
    /// <remarks>
    /// <b>不验的话错会推迟很久。</b> 一个写错的 <c>inject: [1, 2]</c> 会变成键为
    /// <c>"1"</c> 的映射——那种错只在"这个服务找不到"时才显形，
    /// 而那时已经离配置文件很远了。
    /// </remarks>
    [Fact]
    public void Parse_WhenAnInjectArrayHoldsANonString_ShouldRefuseIt()
    {
        var error = Assert.Throws<FormatException>(() => RowsFromYaml("""
            - id: a
              name: noop
              inject:
                - 42
            """));

        Assert.Contains("'inject'", error.Message, StringComparison.Ordinal);
        Assert.Contains("service names", error.Message, StringComparison.Ordinal);
    }
}
