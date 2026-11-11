namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

/// <summary>
/// §364 / <c>C333</c> 结账：出站请求不再停在 64 层，但环与不透明类型仍分两个码拒。
/// </summary>
/// <remarks>
/// <para>
/// <b>旧判断被证伪。</b> §318 的三条判据逐字钉住「64 层恰好进请求、65 层起一律
/// <c>TooDeep</c>」，<c>C333.decision</c> 据此把 64 层上限当成「有独立失败语义、要保留」。
/// 实测把两件事混了：<c>ContainerJsonFailureKind.TooDeep</c> 同时承担「深度超限」与
/// 「循环引用」，而环完全可以由显式栈 + 祖先集合独立检测。§224（写侧）、§362（比较器）、
/// §363（读侧）都改成了显式栈，出站这最后一处没有理由继续把合法深树判成坏数据。
/// 上游这一格是 <c>JSON.stringify</c>，深度只受内存限制。
/// </para>
/// <para>
/// <b>⚠️ 两道门。</b> 探针实测：只拆掉本仓的 64 上限还不够，
/// <c>Utf8JsonWriter</c> 默认在第 1001 层抛
/// <c>CurrentDepth (1000) is equal to or larger than the maximum allowed depth</c>；
/// 只有 <c>JsonWriterOptions.MaxDepth = int.MaxValue</c> 能写满 5,000 层
/// （<c>SkipValidation</c> 一样被拦）。所以本文件的 5,000 层判据同时守住两道门。
/// </para>
/// <para>
/// <b>⌗ 三条按观察面拆开，各配正对照。</b> T1 只钉对象支 5,000 层进请求、
/// T2 只钉数组支（两条容器支各判一次）、T3 只钉环与不透明类型仍是两个相反方向的码。
/// 期望值用逐字字面量，不拿 <c>ContainerJsonFailureKind</c>／
/// <c>DshChatClientErrorCodes.*</c> 当 oracle。
/// </para>
/// </remarks>
public sealed class OutboundToolResultDepthTests
{
    private const string Provider = "deepseek";

    /// <summary>环的逐字文案（§364 后 <c>TooDeep</c> 只剩这一种成因）。</summary>
    private const string CycleText = "contains a cycle";

    /// <summary>拒绝而不是栈溢出的那一句。</summary>
    private const string RefusalText = "refusing rather than overflowing the stack";

    /// <summary><c>TooDeep</c> 在本层的机器码字面量。</summary>
    private const string UnsupportedRequest = "DSH_CHAT_CLIENT_UNSUPPORTED_REQUEST";

    /// <summary><c>OpaqueType</c> 在本层的机器码字面量。</summary>
    private const string UnsupportedContent = "DSH_CHAT_CLIENT_UNSUPPORTED_CONTENT";

    /// <summary>造一棵指定深度的字典树，叶子是给定值。</summary>
    private static Dictionary<string, object?> NestedObject(int depth, object? leaf)
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal);
        var cursor = root;
        for (var level = 0; level < depth - 1; level++)
        {
            var next = new Dictionary<string, object?>(StringComparer.Ordinal);
            cursor["n"] = next;
            cursor = next;
        }

        cursor["n"] = leaf;
        return root;
    }

    /// <summary>造一棵指定深度的数组树，叶子是给定值。</summary>
    private static List<object?> NestedArray(int depth, object? leaf)
    {
        var root = new List<object?>();
        var cursor = root;
        for (var level = 0; level < depth - 1; level++)
        {
            var next = new List<object?>();
            cursor.Add(next);
            cursor = next;
        }

        cursor.Add(leaf);
        return root;
    }

    /// <summary>把一份工具结果送过请求投影真入口。</summary>
    private static GenerateOptions Project(object? result) =>
        ChatRequestProjection.Project(
            [new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call-1", result)])],
            new ChatOptions { ModelId = "deepseek-chat" },
            new DshChatClientOptions(),
            Provider,
            CancellationToken.None);

    /// <summary>请求里那条工具结果消息的文本（它真的写进 provider 请求才算数）。</summary>
    private static string ToolText(GenerateOptions request) =>
        Assert.IsType<TextBlock>(
            Assert.Single(
                Assert.IsType<ToolResultMessage>(Assert.Single(request.Messages)).Content)).Text;

    /// <summary>§364 / T1：5,000 层对象树工具结果真的写进 provider 请求。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 旧版这条断言 <c>TryEncode</c> 返回 false、<c>failure.Depth == 65</c>、
    /// 真入口抛 <c>UNSUPPORTED_REQUEST</c>。现在逐字钉住整棵树落进请求：
    /// 开头、叶子、5,000 个右花括号，一个都不能少（挡「静默截断」）。
    /// </remarks>
    [Fact]
    public void AFiveThousandLevelObjectToolResultNowReachesTheProviderRequest()
    {
        var deep = NestedObject(5_000, "leaf");

        Assert.True(ContainerJson.TryEncode(deep, out var json, out var failure), failure?.Describe());
        Assert.Contains("\"leaf\"", json, StringComparison.Ordinal);

        var accepted = ToolText(Project(deep));
        Assert.StartsWith("{\"n\":", accepted, StringComparison.Ordinal);
        Assert.Contains("\"leaf\"", accepted, StringComparison.Ordinal);
        Assert.EndsWith(new string('}', 5_000), accepted, StringComparison.Ordinal);
        Assert.DoesNotContain(CycleText, accepted, StringComparison.Ordinal);

        // 正对照：浅的非字符串结果按 JSON 落文本，逐字可读。
        var plain = new Dictionary<string, object?>(StringComparer.Ordinal) { ["ok"] = true };
        Assert.Equal("{\"ok\":true}", ToolText(Project(plain)));
    }

    /// <summary>§364 / T2：数组支同样 5,000 层进请求（两条容器支各判一次）。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public void AFiveThousandLevelArrayToolResultNowReachesTheProviderRequest()
    {
        var deep = NestedArray(5_000, "leaf");

        Assert.True(ContainerJson.TryEncode(deep, out _, out _));

        var accepted = ToolText(Project(deep));
        Assert.StartsWith("[[[[", accepted, StringComparison.Ordinal);
        Assert.Contains("\"leaf\"", accepted, StringComparison.Ordinal);
        Assert.EndsWith(new string(']', 5_000), accepted, StringComparison.Ordinal);

        // 正对照：浅数组逐字可读。
        Assert.Equal("[1,2]", ToolText(Project(new List<object?> { 1, 2 })));
    }

    /// <summary>§364：环埋在 5,000 层深处仍要被抓出来，不是只在浅层有效。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 显式栈的祖先集合必须一路跟着路径走；若只在浅层判环、或把「深」当成拒绝理由，
    /// 这条会绿得有理。正对照用同一深度、叶子是标量的树。
    /// </remarks>
    [Fact]
    public void ACycleBuriedFiveThousandLevelsDeepIsStillRejected()
    {
        var cycle = new List<object?>();
        cycle.Add(cycle);

        var deep = NestedArray(5_000, cycle);
        var error = Assert.Throws<DshChatClientException>(() => Project(deep));
        Assert.Equal(UnsupportedRequest, error.Code);
        Assert.Contains(CycleText, error.Message, StringComparison.Ordinal);
        Assert.StartsWith("tool result ", error.Message, StringComparison.Ordinal);

        // 正对照：同样 5,000 层、叶子换成标量就放行。
        Assert.True(ContainerJson.TryEncode(NestedArray(5_000, "leaf"), out _, out _));
        Assert.Contains("\"leaf\"", ToolText(Project(NestedArray(5_000, "leaf"))), StringComparison.Ordinal);
    }

    /// <summary>§364 / T3：环与不透明类型仍是两个相反方向的码、两句不同文案。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 取消深度上限**不许**顺手把环检测也取消：环若递归下去就是不可捕获的
    /// <c>StackOverflowException</c>。这一支专挡「一律返回真」。
    /// </remarks>
    [Fact]
    public void CyclesAndOpaqueToolResultsStillKeepOppositeOutboundCodes()
    {
        var cycle = new List<object?>();
        cycle.Add(cycle);
        var cycleError = Assert.Throws<DshChatClientException>(() => Project(cycle));
        Assert.Equal(UnsupportedRequest, cycleError.Code);
        Assert.Contains(CycleText, cycleError.Message, StringComparison.Ordinal);
        Assert.Contains(RefusalText, cycleError.Message, StringComparison.Ordinal);
        Assert.StartsWith("tool result ", cycleError.Message, StringComparison.Ordinal);

        var opaque = new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = new object() };
        var opaqueError = Assert.Throws<DshChatClientException>(() => Project(opaque));
        Assert.Equal(UnsupportedContent, opaqueError.Code);
        Assert.Contains("System.Object", opaqueError.Message, StringComparison.Ordinal);
        Assert.Contains("convert it to a string", opaqueError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(CycleText, opaqueError.Message, StringComparison.Ordinal);
        Assert.StartsWith("tool result ", opaqueError.Message, StringComparison.Ordinal);

        Assert.NotEqual(cycleError.Code, opaqueError.Code);
        Assert.False(cycleError.Message.Contains("tool-call arguments", StringComparison.Ordinal));
        Assert.False(opaqueError.Message.Contains("tool-call arguments", StringComparison.Ordinal));

        // 成功路径正对照：同一个投影入口仍然能把字符串结果交给模型。
        Assert.Equal("done", ToolText(Project("done")));
    }
}
