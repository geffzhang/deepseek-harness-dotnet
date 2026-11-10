namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Ptc.Runtime;

using static Dsh.Tools.Tests.RunCodeHarness;

/// <summary>
/// 渲染面：程序返回的那个值怎么变成模型读到的那段字（§222 的渲染两条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两条来自上游那两条 <c>it</c>（1884 的八支 ＋ 1907 的深嵌套）。</b> 第一条判"非字符串根走
/// 两空格 pretty JSON、字符串根原样"；第二条判"深到 5,000 层也不递归、也不二次方缩进"。
/// 两条都不是"格式好看"——模型读到的是**这段字**，缩进量与遍历方式决定了它能不能读到结尾。
/// </para>
/// <para>
/// <b>这一片没改渲染器本身。</b> 渲染器早在 §211 就写完了（`RenderValue` ＋ 显式栈 ＋ 缩进上界
/// 10 字符），缺的只是判据——与 §219／§220 同性质，与 §221 相反。改的是它**够不着的那一层**：
/// 值从 <c>JsonNode</c> 换成本仓形状要过 <see cref="JsonNodes"/>，快照要过 <see cref="JsonValues"/>，
/// 这两处原先都是递归的，5,000 层直接栈溢出（进程死掉、连汇总行都没有）⇒ 三处改成显式栈（`C330`）。
/// </para>
/// </remarks>
public sealed class RunCodeRenderTests
{
    /// <summary>上游 1884：非字符串根走 pretty JSON，字符串根**原样**。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>八支的期望值逐字抄上游</b>（其中嵌套那一支上游写的是 <c>JSON.stringify(nested, null, 2)</c>，
    /// 这里展开成同一段字）。四支边界各自挡掉一种实现：空对象／空数组挡"先换行再判空"、
    /// <c>null</c> 挡"缺席与空值混为一谈"、字符串根挡"照 <c>JSON.stringify</c> 一律加引号"
    /// （模型会把 <c>"done"</c> 读成"返回值里带引号"）。
    /// </para>
    /// <para>
    /// <b>最后一支是"没有返回值"，不是"返回了 null"。</b> 上游用同一句话把两者分开：
    /// 有 <c>value</c> 但为 <c>null</c> ⇒ 渲染成 <c>null</c>；<b>没有</b> <c>value</c> ⇒
    /// <c>(run_code completed with no output)</c>。本仓的两侧形状不同（<c>null</c> 引用 vs 缺席那一格），
    /// 落点是同一句。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RendersEveryNonStringJsonRootAsPrettyJsonWhilePreservingStringsRaw()
    {
        var setup = await MountedAsync();

        Assert.Equal(
            "{\n  \"n\": 42,\n  \"ok\": true\n}",
            await Render(setup, new JsonObject { ["n"] = 42, ["ok"] = true }));
        Assert.Equal("{}", await Render(setup, new JsonObject()));
        Assert.Equal(
            "{\n  \"outer\": [\n    {\n      \"inner\": true\n    }\n  ]\n}",
            await Render(setup, new JsonObject
            {
                ["outer"] = new JsonArray { new JsonObject { ["inner"] = true } },
            }));
        Assert.Equal("[\n  \"x\",\n  2\n]", await Render(setup, new JsonArray { "x", 2 }));
        Assert.Equal("[]", await Render(setup, new JsonArray()));
        Assert.Equal("raw", await Render(setup, JsonValue.Create("raw")));

        // ⚠️ 上游那一支"返回了 null"在这里**写不出来**（`C332`）：本仓的
        // `PtcRunResult.Value` 是 `JsonNode?`，"缺席"与"JSON null"是同一个值。
        // 上游那两句靠 `value !== undefined` 分开（`null` ⇒ 渲染 `null`、缺席 ⇒ 那句占位），
        // 本仓要分开得把这一格改成 `Optional<JsonNode?>`——那是运行时契约的改动（Python／JS
        // 适配器都要跟着改），排在缺口表里，不在这一片。下面这支判的是**缺席**那一半。
        // ⚠️ §361 按实测更正：`C332` 已结账 —— `PtcRunResult.ValuePresent` 的显式三态
        // 落地后，「返回了 null」那一支由本文件下面三条新判据收口。上面旧措辞保留作历史，
        // 不再作为余账依据。

        // 上游最后那一支：**没有**返回值。`Value` 一格缺席，而不是装着 null。
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult([]));
        var absent = await RunAsync(setup, "undefined");
        Assert.Equal("(run_code completed with no output)", TextOf(absent));

        // 上游同一句还判了 `absent.value toEqual({ logs: [] })`：成功值照样交出去，只是**空的**——
        // 连 `result` 这个键都不能出现（写个 `result: null` 上游那条 toEqual 也会红，见 `C332`）。
        var success = Assert.IsType<ToolExecutionResult.Success>(absent.Value);
        var carried = Assert.IsType<Dictionary<string, object?>>(success.Value);
        Assert.Equal(["logs"], carried.Keys);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(carried["logs"]));
    }

    /// <summary>上游 1907：5,000 层深也不递归、也不二次方缩进。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>三条断言各挡一种坏法。</b> 前缀 <c>[\n  [\n    [</c> 挡"根本不缩进"；<c>Contains("leaf")</c>
    /// 挡"中途放弃"；<c>Length &lt; 11,000</c> 挡"缩进随深度线性增长"——后者在 5,000 层下会产出
    /// 两千万字，而那正是照抄 <c>JSON.stringify</c> 的 <c>space</c> 语义的结果
    /// （ECMAScript 把它截到十个字符，上游照这个上界把更深的子树整棵压平）。
    /// </para>
    /// <para>
    /// <b>递归版在这里的失败形态是宿主消失（栈溢出），不是变红。</b> 与 §194 那两条 Θ(depth²)
    /// 同一个性质：跑不完／跑挂了要当红看。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RendersDeeplyNestedJsonWithoutRecursionOrQuadraticIndentation()
    {
        var setup = await MountedAsync();
        JsonNode value = new JsonObject
        {
            ["emptyArray"] = new JsonArray(),
            ["emptyObject"] = new JsonObject(),
            ["pair"] = new JsonArray { "leaf", 2 },
            ["record"] = new JsonObject { ["first"] = true, ["second"] = null },
        };
        for (var depth = 0; depth < 5_000; depth += 1)
        {
            value = new JsonArray { value };
        }

        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult([], value));

        var result = await RunAsync(setup, "deep result");

        _ = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        var text = TextOf(result);
        Assert.StartsWith("[\n  [\n    [", text, StringComparison.Ordinal);
        Assert.Contains("\"leaf\"", text, StringComparison.Ordinal);
        Assert.EndsWith("]", text, StringComparison.Ordinal);
        Assert.True(text.Length < 11_000, $"rendered {text.Length} chars");
    }

    /// <summary>跑一段程序，返回模型读到的那段字。</summary>
    /// <param name="setup">这次装配（同一份里连着跑八支，与上游同形）。</param>
    /// <param name="value">程序的返回值；<see langword="null"/> 表示"没有返回值"。</param>
    /// <returns>结论里第一块文本。</returns>
    private static async Task<string> Render(Setup setup, JsonNode? value)
    {
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult([], value));
        return TextOf(await RunAsync(setup, "program"));
    }

    /// <summary>§361 / <c>C332</c>：显式 <c>return null</c> ⇒ 模型读到字面量 <c>null</c>。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>只钉渲染文本这一格。</b> 正对照是「真返回一个字符串」仍按原形状原样输出，
    /// 于是「把任何 result 一律写成 null」也会红；键集那一半留给下一支判据。
    /// </remarks>
    [Fact]
    public async Task AnExplicitNullReturnIsRenderedAsTheWordNull()
    {
        var setup = await MountedAsync();

        Assert.Equal("null", await RenderNull(setup));

        // 正对照：真的返回一个值时仍走 pretty/原样渲染，不是一律写 "null"。
        Assert.Equal("raw", await Render(setup, JsonValue.Create("raw")));
    }

    /// <summary>§361 / <c>C332</c>：显式 null 的规范输出里 <c>result</c> 键**在**，值是 CLR null。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>只钉交出去的那棵 JSON 树。</b> 上游 <c>ptc.ts:745</c> 是
    /// <c>value !== undefined ? { result: value } : {}</c>：有 null 要写键、没值不写键。
    /// 正对照换成一个真值，钉住键里装的是值本身而不是恒 null。
    /// </remarks>
    [Fact]
    public async Task AnExplicitNullReturnKeepsAResultKeyWithANullValue()
    {
        var setup = await MountedAsync();

        setup.Runtime.Behavior = _ => Task.FromResult(NullResult());
        var returned = Carried(await RunAsync(setup, "return null"));
        Assert.Equal(["logs", "result"], returned.Keys);
        Assert.Null(returned["result"]);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(returned["logs"]));

        // 正对照：真值那一支的 result 键装着值本身，键集相同但值不是 null。
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult([], JsonValue.Create("raw")));
        var withValue = Carried(await RunAsync(setup, "return raw"));
        Assert.Equal(["logs", "result"], withValue.Keys);
        Assert.Equal("raw", withValue["result"]);
    }

    /// <summary>§361 / <c>C332</c>：上游一句话里的两支必须落成两种不同形状。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>成对正对照</b>：同一次装配里先跑 <c>return null</c> 再跑没有返回值，
    /// 文本与键集都要不同。只判「有 null 会渲染」时，"一律当作有返回值"也全绿；
    /// 这一支专门挡住那个方向的退化，也钉住 <c>ValuePresent</c> 必须压过
    /// 「<c>Value</c> 非空就推断有值」的旧口径。
    /// </remarks>
    [Fact]
    public async Task AnExplicitNullReturnAndNoReturnStayTwoDistinctShapes()
    {
        var setup = await MountedAsync();

        setup.Runtime.Behavior = _ => Task.FromResult(NullResult());
        var returned = await RunAsync(setup, "return null");
        var returnedCarried = Carried(returned);

        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult([]));
        var absent = await RunAsync(setup, "undefined");
        var absentCarried = Carried(absent);

        Assert.Equal("(run_code completed with no output)", TextOf(absent));
        Assert.NotEqual(TextOf(returned), TextOf(absent));
        Assert.Equal(["logs", "result"], returnedCarried.Keys);
        Assert.Equal(["logs"], absentCarried.Keys);
        Assert.Null(returnedCarried["result"]);
    }

    /// <summary>显式「返回了 null」的运行时结论（<c>ValuePresent: true</c> + 空值）。</summary>
    /// <param name="logs">捕获到的输出行。</param>
    /// <returns>可编程运行时交回的结论。</returns>
    private static PtcRunResult NullResult(IReadOnlyList<string>? logs = null) =>
        new(logs ?? [], ValuePresent: true);

    /// <summary>跑一次显式 null 的程序，返回模型读到的那段字。</summary>
    /// <param name="setup">这次装配。</param>
    /// <param name="logs">捕获到的输出行。</param>
    /// <returns>结论里第一块文本。</returns>
    private static async Task<string> RenderNull(Setup setup, IReadOnlyList<string>? logs = null)
    {
        setup.Runtime.Behavior = _ => Task.FromResult(NullResult(logs));
        return TextOf(await RunAsync(setup, "return null"));
    }

    /// <summary>成功结论里交出去的那棵 JSON 树。</summary>
    /// <param name="result">注册表的结论。</param>
    /// <returns>规范输出字典。</returns>
    private static Dictionary<string, object?> Carried(ToolExecutionResult result)
    {
        var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        return Assert.IsType<Dictionary<string, object?>>(success.Value);
    }
}
