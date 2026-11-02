namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Session;

using static Dsh.Tools.Tests.RunCodeHarness;

/// <summary>
/// 呈现面：这次调用"长什么样"，以及结论里那几块内容（§221 的呈现六条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>六条来自上游那六个 <c>it</c>，写出来是九次执行</b>（上游 1648／1661／1668 的四支／1687／1703／1721）。
/// 它们判的是同一件事的两面：**待执行**那一面（卡片标题是模型自己写的 <c>description</c>、
/// 程序本体走 <c>rawInput</c>），以及**完成**那一面（结论内容里到底是什么字）。
/// </para>
/// <para>
/// <b>上游这三条反复判 <c>'presentResult' in tool === false</c>，这不是顺手写的。</b>
/// 有 presenter 时宿主帧会把原始结果再带一遍；<c>run_code</c> 的结果可能是一大段日志，
/// 于是同一份内容在协议上出现两次。"故意不给结果 presenter"是一条**要被钉住的实现决定**，
/// 不是"还没做"——它删掉不该红的行为、加上就该红，所以下面每条结论判据都带这一格。
/// </para>
/// <para>
/// <b>标题这一格是本片唯一动 <c>src</c> 的地方。</b> 上游的 <c>presentCall</c> 在本仓连一格都没有
/// （`RunCodeDefinition.Create` 只给了 <c>Output</c> 与 <c>Execute</c>）——和 §218 的
/// <c>ToolExecutionInput.Schema</c> 同型：**判据写不出来的地方就是缺口**。
/// </para>
/// </remarks>
public sealed class RunCodePresentationTests
{
    /// <summary>上游 1648：模型写的 <c>description</c> 是执行卡片的标题，程序本体走 <c>rawInput</c>。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>四格逐字抄上游：</b> <c>{card:'generic', title:'Return the constant one', kind:'execute',
    /// rawInput:'return 1'}</c>。<c>card</c> 那一格在本仓**不是一个字段**：调用视图的联合里
    /// 一个事例对应一张卡，判别字段写出来只是把同一件事说两遍（`C287` 的那条规矩），
    /// 于是 <c>Assert.IsType&lt;GenericCard&gt;</c> 就是那句 <c>card:'generic'</c>。
    /// </para>
    /// <para>
    /// <b><c>rawInput</c> 是**字符串**，不是整张参数表。</b> 上游那句注释写着
    /// "the program itself rides rawInput"；一个把 <c>args</c> 整个塞进去的实现，在 UI 上
    /// 会把 <c>description</c> 也当成程序的一部分显示两遍。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task PresentsTheModelAuthoredDescriptionAsTheExecuteCardTitle()
    {
        var setup = await MountedAsync();
        var tool = Assert.IsType<ToolDefinition>(setup.Runtime_.Get(RunCode));

        var view = Assert.IsType<ToolCallView.GenericCard>(
            Assert.NotNull(tool.PresentCall!(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "return 1",
                ["description"] = "Return the constant one",
            })).Value);

        Assert.Equal("Return the constant one", view.Title);
        Assert.Equal(ToolCallKind.Execute, view.Kind);
        Assert.Equal("return 1", view.RawInput);
    }

    /// <summary>上游 1661：只有空白的 <c>description</c> 是一次结构化拒绝，不是崩。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>上游只判 <c>toContain('invalid description')</c>，本仓判整句。</b> 那条消息在本仓由
    /// <c>ToolRuntime.RunCodeExecuteAsync</c> 的第一句抛出、再被管线包成 <c>Error: </c> 信封，
    /// 于是整句是 <c>Error: invalid description: expected a non-empty string</c>。判整句比判子串硬：
    /// 把"空字符串"与"只有空白"两种输入的文案合成一句，子串仍然绿。
    /// </remarks>
    [Fact]
    public async Task RejectsAWhitespaceOnlyDescription()
    {
        var setup = await MountedAsync();

        var result = await setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-1"),
            RunCode,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "return 1",
                ["description"] = "   ",
            },
            new AbortController().Signal));

        _ = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(
            "Error: invalid description: expected a non-empty string",
            TextOf(result));
    }

    /// <summary>上游 1668 的四支：没有结果 presenter 时，结论内容就是那三段拼出来的字。</summary>
    /// <param name="logs">这次运行打了几行日志（打就打 <c>printed</c>）。</param>
    /// <param name="value">这次运行有没有返回值（有就是 <c>returned</c>）。</param>
    /// <param name="text">上游期望的那段字。</param>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>四支的期望值逐字抄上游：</b> <c>printed</c> / <c>returned</c> / <c>printed\nreturned</c> /
    /// <c>(run_code completed with no output)</c>。最后那一支是重点——上游用一句话把
    /// "程序什么都没做"与"渲染坏了"分开，删掉它两件事就长得一模一样。
    /// </para>
    /// <para>
    /// <b><c>Assert.Null(tool.PresentResult)</c> 是本组判据的第二半。</b> 上游三条用例都判
    /// <c>'presentResult' in tool === false</c>；本仓的可空委托就是那个"在不在"（`C286` 的备注里
    /// 写过：可空委托**就是** <c>Object.hasOwn</c> 的那个差别）。给它挂一个空转的 presenter，
    /// 这一格立刻红——而那正是"宿主帧里同一份原始内容出现两次"的开端。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(true, false, "printed")]
    [InlineData(false, true, "returned")]
    [InlineData(true, true, "printed\nreturned")]
    [InlineData(false, false, "(run_code completed with no output)")]
    public async Task KeepsTheDurableContentWithoutAResultPresenter(bool logs, bool value, string text)
    {
        var setup = await MountedAsync();
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult(
            logs ? ["printed"] : [],
            value ? JsonValue.Create("returned") : null));

        var result = await RunAsync(setup, "return 1");

        Assert.Equal(text, TextOf(result));
        Assert.Null(Assert.IsType<ToolDefinition>(setup.Runtime_.Get(RunCode)).PresentResult);
    }

    /// <summary>上游 1687：<c>post-execute</c> 换上的溢出预览就是模型读到的那段字。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>这条判的是"策略之后"那一层，不是渲染器。</b> 预览里那句
    /// <c>(Omitted 100 bytes. Full formatted result stored at: /tmp/run-code.txt.)</c>
    /// 是宿主自己拼的；本仓要证明的是它**原样**成为结论内容，而不是被渲染器再加工一遍
    /// （`Render` 会按日志行重新拼，真走那条路这段字就没了）。
    /// </remarks>
    [Fact]
    public async Task KeepsAPostPolicySpillPreviewInTheDurableContent()
    {
        var setup = await MountedAsync();
        const string Preview =
            "HEAD\n\n(Omitted 100 bytes. Full formatted result stored at: /tmp/run-code.txt.)\n\nTAIL";
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult(
            ["printed"],
            JsonValue.Create("returned")));
        _ = setup.Context.On(ToolEvents.PostExecute, args =>
            args[0] is ToolExecution execution && execution.Name == RunCode
                ? PostToolDecisions.Replace([new TextBlock(Preview)])
                : PostToolDecisions.Accept());

        var result = await RunAsync(setup, "return 1");

        Assert.Equal(Preview, TextOf(result));
        Assert.Null(Assert.IsType<ToolDefinition>(setup.Runtime_.Get(RunCode)).PresentResult);
    }

    /// <summary>上游 1703：失败结论的三段（分类 ＋ 消息、捕获输出）逐字，且同样没有 presenter。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>三段的分隔符都是给模型看的契约。</b> 分类在括号里、<c>Captured output:</c> 单独一行、
    /// 捕获的行原样跟在后面——用 <c>Contains</c> 分开判会放过"顺序换了"的实现，
    /// 而顺序决定模型把哪一行读成结论、哪一行读成证据。
    /// </remarks>
    [Fact]
    public async Task KeepsCanonicalFailureContentDurable()
    {
        var setup = await MountedAsync();
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult(
            ["captured before failure"],
            Error: new PtcRunFailure(PtcFailureKind.OutputLimit, "outer output exceeded 8 bytes")));

        var result = await RunAsync(setup, "return 1");

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(CodeRunFailedError.ErrorCode, failure.Error.Info?.Code);
        Assert.Equal(
            "Error: code run failed (output-limit): outer output exceeded 8 bytes\n"
            + "Captured output:\ncaptured before failure",
            TextOf(result));
        Assert.Null(Assert.IsType<ToolDefinition>(setup.Runtime_.Get(RunCode)).PresentResult);
    }

    /// <summary>上游 1721：子结果的内容**逐字**落进派发日志，非文本块与长文本都在。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>两件事同时判，因为它们会分岔。</b> 外层结论里是 <c>mixed-value</c>（工具**返回的值**），
    /// 派发日志里是那次调用的**渲染内容**（一个 300 字的长文本块 ＋ 一个推理块）。
    /// 一个"日志只记文本块"的实现，外层结论照样对——模型只在事后审计里少看见一段。
    /// </para>
    /// <para>
    /// <b>300 字与推理块是上游挑的。</b> 前者越过任何"预览截断"的直觉门槛（截了就红），
    /// 后者是"非文本块也要落盘"的那一格：推理块对模型不可见，但它属于这次调用的证据。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task LogsTheCompleteSubResultContentVerbatim()
    {
        var setup = await MountedAsync();
        var longText = new string('x', 300);
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "mixed",
            Description = "Returns mixed content.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, _) => [new TextBlock(longText), new ReasoningBlock("hidden")]),
            Execute = (_, _) => Task.FromResult<object?>("mixed-value"),
        }));
        setup.Runtime.Behavior = async request =>
        {
            var value = await request.Bindings[0].Functions["mixed"](
                JsonNode.Parse("{}")).ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.Equal("mixed-value", TextOf(result));

        var content = Assert.IsAssignableFrom<IEnumerable<object?>>(
            Data(Assert.Single(Events(setup, "tool/ptc-dispatch")))["content"]).ToList();
        Assert.Equal(2, content.Count);
        Assert.Equal("text", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(content[0])["type"]);
        Assert.Equal(longText, Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(content[0])["text"]);
        Assert.Equal("reasoning", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(content[1])["type"]);
        Assert.Equal("hidden", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(content[1])["text"]);
    }
}
