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
        Assert.Equal("svc", Assert.Single(row.Inject!).Key);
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
                Inject = Map(("svc", null)),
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
        var map = Assert.IsType<Dictionary<string, object?>>(Assert.Single(
            Assert.IsType<List<object?>>(EntryDocument.Format(new List<EntryOptions>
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
        var map = Assert.IsType<Dictionary<string, object?>>(Assert.Single(
            Assert.IsType<List<object?>>(EntryDocument.Format(new List<EntryOptions>
            {
                new() { Id = "a" },
            }))));

        Assert.False(map.ContainsKey("name"));
    }
}
